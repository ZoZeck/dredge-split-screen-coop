using System;
using System.Linq;
using System.Diagnostics;
using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>Диагностика: кто и когда меняет сопротивление воды у лодок.</summary>
    [HarmonyPatch(typeof(PlayerController), "ToggleDrag")]
    internal static class DiagToggleDrag
    {
        private static void Prefix(PlayerController __instance, bool __0)
        {
            if (!CoopTest.Active) return;
            string who = CoopBoat.IsActive && CoopBoat.Secondary != null && __instance.gameObject == CoopBoat.Secondary.gameObject ? "P2" : "P1";
            var st = new StackTrace(2, false);
            string caller = "";
            for (int i = 0; i < st.FrameCount && i < 4; i++) { var m = st.GetFrame(i).GetMethod(); caller += (m == null ? "?" : m.DeclaringType?.Name + "." + m.Name) + " < "; }
            WinchCore.Log.Info($"[SplitScreen] DIAG ToggleDrag boat={who} allowed={__0} ctx={CoopContext.Current} explicit={CoopContext.IsExplicit} t={Time.unscaledTime:F1} via {caller}");
        }
    }
}

namespace DredgeSplitScreen
{
    [HarmonyPatch(typeof(UIController), "OnUIWindowToggled")]
    internal static class DiagUiWindowToggled
    {
        private static void Prefix(UIController __instance)
        {
            if (!CoopTest.Active) return;
            string who = ReferenceEquals(__instance, CoopUi.P2Ui) ? "P2ui" : "P1ui";
            WinchCore.Log.Info($"[SplitScreen] DIAG OnUIWindowToggled {who} windows={string.Join(",", __instance.ShowingWindowTypes)} ctx={CoopContext.Current} explicit={CoopContext.IsExplicit} t={UnityEngine.Time.unscaledTime:F1}");
        }
    }

    [HarmonyPatch(typeof(PlayerController), "OnGameWindowToggled")]
    internal static class DiagCtrlWindowToggled
    {
        private static void Prefix(PlayerController __instance)
        {
            if (!CoopTest.Active) return;
            string who = CoopBoat.IsActive && CoopBoat.Secondary != null && __instance.gameObject == CoopBoat.Secondary.gameObject ? "P2" : "P1";
            WinchCore.Log.Info($"[SplitScreen] DIAG ctrl.OnGameWindowToggled boat={who} ctx={CoopContext.Current} explicit={CoopContext.IsExplicit} t={UnityEngine.Time.unscaledTime:F1}");
        }
    }
}

namespace DredgeSplitScreen
{
    [HarmonyPatch(typeof(Yarn.Unity.DialogueRunner), "StartDialogue")]
    internal static class DiagStartDialogue
    {
        private static void Prefix(Yarn.Unity.DialogueRunner __instance, string __0)
        {
            if (!CoopTest.Active) return;
            string who = ReferenceEquals(__instance, CoopDialogue.P2Runner) ? "P2" : ReferenceEquals(__instance, CoopDialogue.P1Runner) ? "P1" : "?";
            var views = AccessTools.Field(typeof(Yarn.Unity.DialogueRunner), "dialogueViews")?.GetValue(__instance) as Yarn.Unity.DialogueViewBase[];
            WinchCore.Log.Info($"[SplitScreen] DIAG StartDialogue runner={who} node={__0} ctx={CoopContext.Current} explicit={CoopContext.IsExplicit} views={(views == null ? "null" : string.Join(",", System.Linq.Enumerable.Select(views, v => v == null ? "null" : (CoopContext.OwnerOf(v)?.ToString() ?? "none") + ":" + v.gameObject.activeInHierarchy)))}");
        }
    }

    [HarmonyPatch(typeof(DredgeDialogueView), "RunLine")]
    internal static class DiagRunLine
    {
        private static void Prefix(DredgeDialogueView __instance)
        {
            if (!CoopTest.Active) return;
            WinchCore.Log.Info($"[SplitScreen] DIAG RunLine view={CoopContext.OwnerOf(__instance)?.ToString() ?? "none"} active={__instance.gameObject.activeInHierarchy} ctx={CoopContext.Current}");
        }
    }
}

namespace DredgeSplitScreen
{
    [HarmonyPatch(typeof(Ability), "Start")]
    internal static class DiagAbilityStart
    {
        private static System.Exception Finalizer(System.Exception __exception, Ability __instance)
        {
            if (__exception != null && CoopTest.Active)
                WinchCore.Log.Info($"[SplitScreen] DIAG Ability.Start failed: {__instance?.GetType().Name} on \"{__instance?.name}\" owner={(__instance == null ? "?" : CoopContext.OwnerOf(__instance)?.ToString() ?? "none")} ctx={CoopContext.Current}: {__exception.GetType().Name} {__exception.StackTrace?.Split('\n')[0]}");
            return __exception;
        }
    }

    [HarmonyPatch(typeof(PopupWindow), "Show")]
    internal static class DiagPopupShow
    {
        private static void Prefix(PopupWindow __instance)
        {
            if (!CoopTest.Active) return;
            WinchCore.Log.Info($"[SplitScreen] DIAG PopupWindow.Show {__instance.name} owner={CoopContext.OwnerOf(__instance)?.ToString() ?? "none"} ctx={CoopContext.Current} explicit={CoopContext.IsExplicit} via {Environment.StackTrace.Split((char)10).Skip(2).Take(6).Select(l => l.Trim()).Aggregate((x, y) => x + " < " + y)}");
        }
    }

    [HarmonyPatch(typeof(CabinPanel), "OnMapButtonClicked")]
    internal static class DiagMapButton
    {
        private static void Prefix(CabinPanel __instance)
        {
            if (!CoopTest.Active) return;
            WinchCore.Log.Info($"[SplitScreen] DIAG CabinPanel.OnMapButtonClicked owner={CoopContext.OwnerOf(__instance)?.ToString() ?? "none"} ctx={CoopContext.Current} explicit={CoopContext.IsExplicit}");
        }
    }
}
