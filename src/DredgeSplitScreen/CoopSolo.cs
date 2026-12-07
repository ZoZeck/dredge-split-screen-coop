using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Игра одному в кооп-сохранении (решение владельца 2026-12-07): после
    /// «Загрузить» — «Один: лодка 1» или «Один: лодка 2».
    ///
    ///   • Экран целый, кооп не включается.
    ///   • Лодка 2: после загрузки её данные (трюм, трал, снаряжение, корпус,
    ///     цвета, причал) ставятся в SaveData вместо лодки 1, лодка 1
    ///     откладывается; при записи файла — наоборот (в основной файл лодка 1,
    ///     в файл лодки 2 — её текущие данные), затем снова лодка 2.
    ///   • Лодка напарника стоит у своего причала пришвартованной: неподвижная
    ///     копия модели корпуса её уровня, в её цветах.
    ///   • Сохранение — как в обычной игре: своя лодка у причала (CoopSaveRules).
    /// </summary>
    [HarmonyPatch]
    internal static class CoopSolo
    {
        public static bool IsSolo => CoopSaves.IsCoop &&
            (CoopSession.Current == CoopSession.Players.SoloP1 || CoopSession.Current == CoopSession.Players.SoloP2);
        public static bool IsSoloP2 => CoopSaves.IsCoop && CoopSession.Current == CoopSession.Players.SoloP2;

        private static bool _swapped;
        private static GameObject _parked;
        public static GameObject Parked => _parked;

        [HarmonyPostfix, HarmonyPatch(typeof(SaveManager), nameof(SaveManager.Load))]
        private static void AfterLoad(SaveManager __instance, bool __result, int __0)
        {
            _swapped = false;
            CoopBoatData.ResetSolo();
            if (!__result || !IsSoloP2) return;
            try
            {
                CoopBoatData.SwapInBoat2(__instance.ActiveSaveData, __0);
                _swapped = true;
            }
            catch (Exception e) { WinchCore.Log.Error($"[SplitScreen] solo: boat 2 swap failed: {e}"); }
        }

        [HarmonyPrefix, HarmonyPriority(Priority.First), HarmonyPatch(typeof(SaveManager), "SaveGameFile")]
        private static void BeforeWrite(SaveManager __instance, out bool __state)
        {
            __state = false;
            if (!_swapped || !IsSoloP2) return;
            CoopBoatData.SwapOutForWrite(__instance.ActiveSaveData);
            __state = true;
        }

        [HarmonyFinalizer, HarmonyPriority(Priority.Last), HarmonyPatch(typeof(SaveManager), "SaveGameFile")]
        private static Exception AfterWrite(SaveManager __instance, Exception __exception, bool __state)
        {
            if (__state) CoopBoatData.SwapBackAfterWrite(__instance.ActiveSaveData, CoopSaves.ActiveSlot());
            return __exception;
        }

        // ------------------------------------------------------------ пришвартованная лодка

        private static bool _parkTried;

        public static void Tick()
        {
            if (!IsSolo) { _parkTried = false; return; }
            var gm = GameManager.Instance;
            if (_parkTried || gm == null || gm.Player == null || !gm.IsPlaying) return;
            _parkTried = true;
            try { Park(gm.Player); }
            catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] solo: parked boat failed: {e.Message}"); }
        }

        private static void Park(Player me)
        {
            CoopBoatData.Boat other = IsSoloP2 ? CoopBoatData.Parked1 : CoopBoatData.PeekBoat2(CoopSaves.ActiveSlot());
            if (other == null || other.DockId == null) { WinchCore.Log.Info("[SplitScreen] solo: no partner boat to park (never played together)"); return; }
            DockPOI poi = Object.FindObjectsOfType<DockPOI>(true).FirstOrDefault(d => d.dock != null && d.dock.Data != null && d.dock.Data.Id == other.DockId);   // и выключенные: дальний причал выключен отсечением (как в замечании 41)
            if (poi == null || poi.dockSlots == null || poi.dockSlots.Length == 0) { WinchCore.Log.Warn($"[SplitScreen] solo: partner dock {other.DockId} not found"); return; }
            var slotT = poi.dockSlots[Mathf.Clamp(other.DockSlot, 0, poi.dockSlots.Length - 1)];

            int tier = other.HullTier(1);
            var model = me.transform.Find("Boat" + tier) ?? me.GetComponentInChildren<BoatModelProxy>(true)?.transform;
            if (model == null) return;

            _parked = new GameObject("CoopParkedBoat");
            _parked.transform.SetPositionAndRotation(new Vector3(slotT.position.x, me.transform.position.y, slotT.position.z), Quaternion.LookRotation(slotT.forward));
            var copy = Object.Instantiate(model.gameObject, _parked.transform, false);
            copy.transform.localPosition = model.localPosition;
            copy.transform.localRotation = model.localRotation;
            copy.SetActive(true);
            // Только модель: без скриптов, коллайдеров и света.
            foreach (var c in copy.GetComponentsInChildren<Component>(true).Reverse())
            {
                if (c == null || c is Transform || c is MeshFilter || c is MeshRenderer || c is SkinnedMeshRenderer) continue;
                if (c is Behaviour b) b.enabled = false;
                Object.Destroy(c);
            }
            foreach (var l in copy.GetComponentsInChildren<Light>(true)) l.enabled = false;
            Colour(me, model, copy.transform, other);
            WinchCore.Log.Info($"[SplitScreen] solo: partner boat parked at {other.DockId} slot {other.DockSlot} (tier {tier})");
        }

        /// <summary>Цвета пришвартованной лодки — её собственные (палитра игры, «_Hull_Color» и «_Roof_Color»).</summary>
        private static void Colour(Player me, Transform srcModel, Transform copy, CoopBoatData.Boat other)
        {
            var cust = me.GetComponentInChildren<PlayerColorCustomizer>(true);
            if (cust == null) return;
            var hulls = AccessTools.Field(typeof(PlayerColorCustomizer), "hullColors").GetValue(cust) as List<Color>;
            var roofs = AccessTools.Field(typeof(PlayerColorCustomizer), "roofColors").GetValue(cust) as List<Color>;
            var defHull = AccessTools.Field(typeof(PlayerColorCustomizer), "defaultHullColorIndices").GetValue(cust) as Dictionary<int, int>;
            var defRoof = AccessTools.Field(typeof(PlayerColorCustomizer), "defaultRoofColorIndices").GetValue(cust) as Dictionary<int, int>;
            var renderers = AccessTools.Field(typeof(PlayerColorCustomizer), "meshRenderers").GetValue(cust) as List<MeshRenderer>;
            if (hulls == null || roofs == null || renderers == null) return;
            int tier = other.HullTier(1);
            bool changed = other.Bool("VAR_HAS_CHANGED_BOAT_COLORS");
            int hull = changed ? other.Int("VAR_HULL_COLOR_INDEX", 0) : defHull != null && defHull.TryGetValue(tier, out var h) ? h : 0;
            int roof = changed ? other.Int("VAR_ROOF_COLOR_INDEX", 0) : defRoof != null && defRoof.TryGetValue(tier, out var r) ? r : 0;
            foreach (var src in renderers)
            {
                if (src == null || !src.transform.IsChildOf(srcModel)) continue;
                var rel = RelPath(srcModel, src.transform);
                var dst = rel.Length == 0 ? copy : copy.Find(rel);
                var mr = dst != null ? dst.GetComponent<MeshRenderer>() : null;
                if (mr == null) continue;
                var mat = mr.materials[0];
                if (roof >= 0 && roof < roofs.Count) mat.SetColor("_Roof_Color", roofs[roof]);
                if (hull >= 0 && hull < hulls.Count) mat.SetColor("_Hull_Color", hulls[hull]);
            }
        }

        private static string RelPath(Transform root, Transform t)
        {
            var parts = new List<string>();
            for (var x = t; x != null && x != root; x = x.parent) parts.Insert(0, x.name);
            return string.Join("/", parts);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(TitleController), "Awake")]
        private static void BackToTitle()
        {
            if (_parked != null) Object.Destroy(_parked);
            _parked = null; _parkTried = false; _swapped = false;
            CoopBoatData.ResetSolo();
        }
    }
}
