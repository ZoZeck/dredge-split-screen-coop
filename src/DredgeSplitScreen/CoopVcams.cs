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
    /// Камеры мест — причалов (Dock.dockVCam), собеседников на причале
    /// (Dock.speakerVCams) и заведений (BaseDestination.vCam: торговец, верфь…).
    ///
    /// Они лежат в сцене на общем слое и включаются, когда игрок причаливает
    /// или заходит в заведение. Их видели оба мозга Cinemachine: P1 у причала —
    /// у P2 вид причала; P2 у торговца — интерьер торговца у обоих.
    ///
    /// У каждой такой камеры есть копия для P2 на его слое; оригиналы — на
    /// слое P1. Методы игры, которые включают и выключают эти камеры (список
    /// ниже), при вызове от имени P2 работают с состоянием камер P2: перед
    /// вызовом оригиналам временно выставляется состояние копий, после —
    /// результат уходит в копии, а оригиналам возвращается состояние P1. Так
    /// оба игрока могут одновременно стоять у одного причала и у одного
    /// торговца, и уход одного не выключает камеру другому.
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

        // ------------------------------------------------------------ патчи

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
                if (m.Orig.enabled != m.Clone.enabled) m.Orig.enabled = m.Clone.enabled;   // вид P2
            }
        }

        private static Exception Finalizer(Exception __exception, bool[] __state)
        {
            if (__state == null) return __exception;
            for (int i = 0; i < All.Count && i < __state.Length; i++)
            {
                var m = All[i];
                if (m.Orig == null || m.Clone == null) continue;
                if (m.Clone.enabled != m.Orig.enabled) m.Clone.enabled = m.Orig.enabled;   // результат — P2
                if (m.Orig.enabled != __state[i]) m.Orig.enabled = __state[i];             // P1 — как было
            }
            return __exception;
        }
    }
}
