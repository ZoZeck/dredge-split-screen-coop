using System.Collections.Generic;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Tests only: forces a harvest minigame type ("minigame FISHING_DIAMOND", "minigame off"),
    /// so a scenario can open any minigame at any fishing spot without the matching equipment.
    /// </summary>
    internal static class CoopTestMinigame
    {
        public static HarvestMinigameType? Forced;

        // Equipment is not checked while a minigame is forced.
        [HarmonyLib.HarmonyPatch(typeof(PlayerStats), "GetHasEquipmentForHarvestType")]
        private static class AnyEquipment
        {
            private static void Postfix(ref bool __result) { if (CoopTest.Active && Forced != null) __result = true; }
        }

        [HarmonyLib.HarmonyPatch(typeof(HarvestMinigameView), "HasUndamagedEquipment")]
        private static class AnyUndamaged
        {
            private static void Postfix(ref bool __result) { if (CoopTest.Active && Forced != null) __result = true; }
        }

        [HarmonyLib.HarmonyPatch(typeof(HarvestMinigameView), "RefreshHarvestTarget")]
        private static class ForceMinigame
        {
            private static void Postfix(HarvestMinigameView __instance)
            {
                if (!CoopTest.Active || Forced == null) return;
                var t = HarmonyLib.Traverse.Create(__instance);
                var list = t.Field("minigames").GetValue<List<HarvestMinigame>>();
                if (list == null) return;
                HarvestMinigame chosen = null;
                foreach (var m in list)
                {
                    bool on = HarmonyLib.Traverse.Create(m).Field("harvestMinigameType").GetValue<HarvestMinigameType>() == Forced.Value;
                    m.gameObject.SetActive(on);
                    if (on && chosen == null) chosen = m;
                }
                if (chosen == null) { WinchCore.Log.Warn($"[SplitScreen] TEST minigame {Forced} not found"); return; }
                t.Field("activeMinigameType").SetValue(Forced.Value);
                t.Field("activeMinigame").SetValue(chosen);
                chosen.PrepareGame(t.Field("difficultyConfig").GetValue<HarvestDifficultyConfigData>());
                WinchCore.Log.Info($"[SplitScreen] TEST minigame forced {Forced} -> {chosen.GetType().Name}");
            }
        }
    }
}
