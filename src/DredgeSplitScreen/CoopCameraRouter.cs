using System;
using System.Collections.Generic;
using System.Reflection;
using Cinemachine;
using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Routes cameras to players via axis NAMES, not via providers.
    ///
    /// Why not providers. DREDGE's CinemachineFreeLookInputProvider is not an
    /// AxisState.IInputAxisProvider but a plain MonoBehaviour that in its
    /// Start assigns the STATIC field CinemachineCore.GetInputAxis. One
    /// delegate for the whole library: whichever Start ran last feeds
    /// all rigs at once.
    ///
    /// Giving the clone its own AxisState.IInputAxisProvider via
    /// SetInputAxisProvider does not work: on any reinitialization (OnValidate,
    /// rig changes) CinemachineFreeLook calls UpdateInputAxisProvider, which
    /// resets the axis providers to null and re-fetches them via GetComponent.
    /// Our provider disappears, the clone's rig falls back to the global
    /// delegate — i.e. the FIRST player's stick — and the cameras fight.
    ///
    /// Instead:
    ///   * every axis of the clone's virtual cameras gets the "CoopP2:" name prefix;
    ///   * CinemachineCore.GetInputAxis is set once to a dispatcher that
    ///     decides by the prefix whose rig it is and calls GetAxisCustom of the right
    ///     provider with the original axis name.
    ///
    /// Axis names are plain serialized strings, UpdateInputAxisProvider doesn't
    /// touch them, so the routing survives any reinitialization. Both providers
    /// stay enabled, so both players get the stock locks
    /// (pause, radial menu, recentering) without rewriting them.
    ///
    /// Known trade-off: GetAxisCustom reads
    /// GameManager.Input.Controls.<button>.IsPressed directly, bypassing the wrapper,
    /// so the second player's free-look modifier listens to the first player's
    /// button. CoopRebind cannot reach direct Controls access.
    /// </summary>
    internal static class CoopCameraRouter
    {
        private const string Prefix = "CoopP2:";

        private static Func<string, float> _p1Axis;
        private static Func<string, float> _p2Axis;
        private static CinemachineCore.AxisInputDelegate _vanillaDelegate;
        private static readonly List<Action> Restore = new List<Action>();
        private static bool _installed;

        public static bool IsInstalled => _installed;

        /// <summary>Number of renamed axes, for the log.</summary>
        public static int RenamedAxes { get; private set; }

        public static void Install(CinemachineFreeLookInputProvider p1,
                                   CinemachineFreeLookInputProvider p2,
                                   GameObject cloneRoot)
        {
            Uninstall();

            var getAxisCustom = AccessTools.Method(typeof(CinemachineFreeLookInputProvider), "GetAxisCustom");
            if (getAxisCustom == null) throw new Exception("GetAxisCustom not found");

            if (p1 != null)
                _p1Axis = (Func<string, float>)Delegate.CreateDelegate(typeof(Func<string, float>), p1, getAxisCustom);
            if (p2 != null)
                _p2Axis = (Func<string, float>)Delegate.CreateDelegate(typeof(Func<string, float>), p2, getAxisCustom);

            RenamedAxes = PrefixAxisNames(cloneRoot);

            _vanillaDelegate = CinemachineCore.GetInputAxis;
            CinemachineCore.GetInputAxis = Dispatch;
            _installed = true;

            WinchCore.Log.Info(
                $"[SplitScreen] camera router installed: renamedAxes={RenamedAxes} " +
                $"p1Provider={(p1 != null)} p2Provider={(p2 != null)}");
        }

        public static void Uninstall()
        {
            for (int i = Restore.Count - 1; i >= 0; i--)
            {
                try { Restore[i](); } catch { /* the scene may already be gone */ }
            }
            Restore.Clear();

            if (_installed && _vanillaDelegate != null)
                CinemachineCore.GetInputAxis = _vanillaDelegate;

            _vanillaDelegate = null;
            _p1Axis = null;
            _p2Axis = null;
            RenamedAxes = 0;
            _installed = false;
        }

        private static float Dispatch(string axisName)
        {
            try
            {
                // GetAxisCustom reads GameManager.Input.Controls directly;
                // in its own context it gets its own gamepad's set.
                if (!string.IsNullOrEmpty(axisName) && axisName.StartsWith(Prefix, StringComparison.Ordinal))
                {
                    if (_p2Axis == null) return 0f;
                    using (CoopContext.As(Seat.P2)) return _p2Axis(axisName.Substring(Prefix.Length));
                }

                if (_p1Axis == null) return 0f;
                using (CoopContext.As(Seat.P1)) return _p1Axis(axisName);
            }
            catch
            {
                return 0f;
            }
        }

        /// <summary>
        /// Prefixes every non-empty AxisState.m_InputAxisName in the clone's
        /// whole hierarchy. AxisState is a struct, so the value is taken,
        /// modified boxed and put back.
        ///
        /// All AxisState fields of all MonoBehaviours are scanned: this covers
        /// CinemachineFreeLook.m_XAxis/m_YAxis, the m_XAxis of the three rigs' orbital
        /// transposers and CinemachinePOV axes, if any.
        /// </summary>
        private static int PrefixAxisNames(GameObject root)
        {
            if (root == null) return 0;

            var nameField = AccessTools.Field(typeof(AxisState), "m_InputAxisName");
            if (nameField == null) { WinchCore.Log.Warn("[SplitScreen] AxisState.m_InputAxisName not found"); return 0; }

            int n = 0;
            var seen = new List<string>();

            foreach (var comp in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (comp == null) continue;
                foreach (var f in comp.GetType().GetFields(
                             BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (f.FieldType != typeof(AxisState)) continue;

                    object boxed;
                    try { boxed = f.GetValue(comp); }
                    catch { continue; }
                    if (boxed == null) continue;

                    var current = nameField.GetValue(boxed) as string;
                    if (string.IsNullOrEmpty(current)) continue;
                    if (current.StartsWith(Prefix, StringComparison.Ordinal)) continue;

                    nameField.SetValue(boxed, Prefix + current);
                    f.SetValue(comp, boxed);
                    n++;
                    if (seen.Count < 8) seen.Add($"{comp.GetType().Name}.{f.Name}=\"{current}\"");

                    var capturedComp = comp;
                    var capturedField = f;
                    var capturedName = current;
                    Restore.Add(() =>
                    {
                        if (capturedComp == null) return;
                        var b = capturedField.GetValue(capturedComp);
                        nameField.SetValue(b, capturedName);
                        capturedField.SetValue(capturedComp, b);
                    });
                }
            }

            if (seen.Count > 0)
                WinchCore.Log.Info("[SplitScreen] P2 axes renamed:\n    " + string.Join("\n    ", seen.ToArray()));
            return n;
        }

        /// <summary>Diagnostics: what both players' rigs currently see.</summary>
        public static string Describe(CinemachineFreeLook p1Rig, CinemachineFreeLook p2Rig)
        {
            return $"P1 rig[{DescribeRig(p1Rig)}] P2 rig[{DescribeRig(p2Rig)}]";
        }

        private static string DescribeRig(CinemachineFreeLook rig)
        {
            if (rig == null) return "null";
            return $"x=\"{rig.m_XAxis.m_InputAxisName}\":{rig.m_XAxis.Value:F1} " +
                   $"y=\"{rig.m_YAxis.m_InputAxisName}\":{rig.m_YAxis.Value:F2} " +
                   $"provider={rig.m_XAxis.HasInputProvider}";
        }
    }
}
