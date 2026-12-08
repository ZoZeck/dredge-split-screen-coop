using System;
using System.Collections.Generic;
using System.Reflection;
using Cinemachine;
using HarmonyLib;
using UnityEngine;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Place cameras — docks (Dock.dockVCam), speakers at a dock
    /// (Dock.speakerVCams) and destinations (BaseDestination.vCam: merchant, shipyard…).
    ///
    /// They sit in the scene on a shared layer and turn on when a player docks
    /// or enters a destination. Both Cinemachine brains saw them: P1 at a dock —
    /// P2 got the dock view; P2 at a merchant — both saw the merchant's interior.
    ///
    /// Each such camera has a copy for P2 on P2's layer; the originals are on
    /// P1's layer. Game methods that turn these cameras on and off (list
    /// below), when called as P2, work with P2's camera state: before the
    /// call the originals temporarily take the copies' state, after it the
    /// result goes to the copies and the originals get P1's state back. So
    /// both players can stand at the same dock and the same merchant at once,
    /// and one leaving doesn't turn off the other's camera.
    /// </summary>
    [HarmonyPatch]
    internal static class CoopVcams
    {
        private sealed class Managed
        {
            public CinemachineVirtualCamera Orig, Clone;
            public int OrigLayer;
        }

        private static readonly List<Managed> All = new List<Managed>();

        private static readonly AccessTools.FieldRef<Dock, CinemachineVirtualCamera> DockVCam =
            AccessTools.FieldRefAccess<Dock, CinemachineVirtualCamera>("dockVCam");
        private static readonly AccessTools.FieldRef<Dock, Dictionary<string, CinemachineVirtualCamera>> SpeakerVCams =
            AccessTools.FieldRefAccess<Dock, Dictionary<string, CinemachineVirtualCamera>>("speakerVCams");
        private static readonly AccessTools.FieldRef<BaseDestination, CinemachineVirtualCamera> DestVCam =
            AccessTools.FieldRefAccess<BaseDestination, CinemachineVirtualCamera>("vCam");

        public static void Setup()
        {
            Teardown();
            var seen = new HashSet<CinemachineVirtualCamera>();
            var found = new List<CinemachineVirtualCamera>();
            void Add(CinemachineVirtualCamera vc) { if (vc != null && seen.Add(vc)) found.Add(vc); }

            foreach (var d in Object.FindObjectsOfType<Dock>(true))
            {
                if (d == null) continue;
                Add(DockVCam(d));
                var sp = SpeakerVCams(d);
                if (sp != null) foreach (var vc in sp.Values) Add(vc);
            }
            foreach (var bd in Object.FindObjectsOfType<BaseDestination>(true))
                if (bd != null) Add(DestVCam(bd));

            int l1 = CoopBoat.VcamLayer(Seat.P1), l2 = CoopBoat.VcamLayer(Seat.P2);
            var holder = new GameObject("CoopVcamHolder");
            holder.SetActive(false);
            foreach (var vc in found)
            {
                var m = new Managed { Orig = vc, OrigLayer = vc.gameObject.layer };
                var go = Object.Instantiate(vc.gameObject, holder.transform, false);
                go.name = vc.gameObject.name + "_P2";
                m.Clone = go.GetComponent<CinemachineVirtualCamera>();
                m.Clone.enabled = false;
                go.layer = l2;
                go.transform.SetParent(vc.transform.parent, false);
                go.transform.localPosition = vc.transform.localPosition;
                go.transform.localRotation = vc.transform.localRotation;
                vc.gameObject.layer = l1;
                All.Add(m);
            }
            Object.Destroy(holder);
            WinchCore.Log.Info($"[SplitScreen] vcams: {All.Count} place cameras (docks, speakers, destinations) split per player");
        }

        public static void Teardown()
        {
            foreach (var m in All)
            {
                if (m.Orig != null) m.Orig.gameObject.layer = m.OrigLayer;
                if (m.Clone != null) Object.Destroy(m.Clone.gameObject);
            }
            All.Clear();
        }

        // ------------------------------------------------------------ patches

        private static IEnumerable<MethodBase> TargetMethods()
        {
            var list = new (Type, string)[]
            {
                (typeof(DockUI), "OnPlayerDockedToggled"),
                (typeof(DockUI), "Leave"),
                (typeof(DockUI), "OnSpeakerButtonSubmitted"),
                (typeof(DockUI), "OnDockDialogueComplete"),
                (typeof(Dock), "RefreshVCams"),
                (typeof(BaseDestinationUI), "Show"),
                (typeof(BaseDestinationUI), "OnLeavePressComplete"),
            };
            foreach (var (t, n) in list)
            {
                var m = AccessTools.Method(t, n);
                if (m == null) WinchCore.Log.Warn($"[SplitScreen] vcams: {t.Name}.{n} not found");
                else yield return m;
            }
        }

        private static void Prefix(object __instance, out bool[] __state)
        {
            __state = null;
            if (!CoopBoat.IsActive || All.Count == 0) return;
            var seat = (__instance is Component c ? CoopContext.OwnerOf(c) : null) ?? CoopContext.Current;
            if (seat != Seat.P2) return;
            __state = new bool[All.Count];
            for (int i = 0; i < All.Count; i++)
            {
                var m = All[i];
                if (m.Orig == null || m.Clone == null) continue;
                __state[i] = m.Orig.enabled;
                if (m.Orig.enabled != m.Clone.enabled) m.Orig.enabled = m.Clone.enabled;   // P2's view
            }
        }

        private static Exception Finalizer(Exception __exception, bool[] __state)
        {
            if (__state == null) return __exception;
            for (int i = 0; i < All.Count && i < __state.Length; i++)
            {
                var m = All[i];
                if (m.Orig == null || m.Clone == null) continue;
                if (m.Clone.enabled != m.Orig.enabled) m.Clone.enabled = m.Orig.enabled;   // result goes to P2
                if (m.Orig.enabled != __state[i]) m.Orig.enabled = __state[i];             // P1 as before
            }
            return __exception;
        }
    }
}
