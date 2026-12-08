using System;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// The game builds the dock screen (DockUI) once, on docking: destinations,
    /// speakers with "!", the debt bar. The data is shared, and the partner can change it
    /// while the player stays at the dock (e.g. talking to the mayor unlocks the
    /// "Dry Dock", paying off debt changes the debt bar).
    /// When one player's conversation ends, the partner's dock screen is rebuilt,
    /// if the partner is just standing at the dock (no windows or conversation). After
    /// a debt payment, the debt bar is updated for both.
    /// </summary>
    [HarmonyPatch]
    internal static class CoopDockRefresh
    {
        private static readonly bool[] WasTalking = new bool[2];
        private static readonly System.Reflection.MethodInfo ShowUIWithDelay = AccessTools.Method(typeof(DockUI), "ShowUIWithDelay");
        private static readonly AccessTools.FieldRef<DockUI, Dock> DockRef = AccessTools.FieldRefAccess<DockUI, Dock>("dock");
        private static readonly AccessTools.FieldRef<DockUI, bool> ShowPending = AccessTools.FieldRefAccess<DockUI, bool>("isShowPending");
        private static readonly AccessTools.FieldRef<DockUI, DredgePlayerActionHold> LeaveAction = AccessTools.FieldRefAccess<DockUI, DredgePlayerActionHold>("leaveAction");
        private static readonly AccessTools.FieldRef<DockUI, DockProgressUI> Progress = AccessTools.FieldRefAccess<DockUI, DockProgressUI>("dockProgressUI");

        /// <summary>How many times the dock screen was rebuilt (test diagnostics), per seat.</summary>
        public static readonly int[] Rebuilt = new int[2];

        public static void Tick()
        {
            if (!CoopBoat.IsActive) { WasTalking[0] = WasTalking[1] = false; return; }
            for (int i = 0; i < 2; i++)
            {
                bool talking = Talking((Seat)i);
                if (WasTalking[i] && !talking) Rebuild(i == 0 ? Seat.P2 : Seat.P1, "partner dialogue over");
                WasTalking[i] = talking;
            }
        }

        private static bool Talking(Seat seat)
        {
            using (CoopContext.As(seat))
            {
                var r = GameManager.Instance == null ? null : GameManager.Instance.DialogueRunner;
                return r != null && r.IsDialogueRunning;
            }
        }

        private static DockUI DockUiOf(Seat seat) =>
            Object.FindObjectsOfType<DockUI>().FirstOrDefault(d => CoopContext.OwnerOf(d) == seat);

        /// <summary>Rebuild a player's dock screen if they are just standing at the dock.</summary>
        public static bool Rebuild(Seat seat, string why)
        {
            try
            {
                var ui = DockUiOf(seat);
                var boat = seat == Seat.P2 ? CoopBoat.Secondary : CoopBoat.Primary;
                if (ui == null || boat == null) return false;
                var dock = DockRef(ui);
                using (CoopContext.As(seat))
                {
                    var windows = GameManager.Instance.UI.ShowingWindowTypes;
                    bool onlyDock = windows.Count == 1 && windows[0] == UIWindowType.DOCK;
                    if (!CoopRules.DockRebuildAllowed(boat.IsDocked, dock != null, onlyDock, Talking(seat), ShowPending(ui)))
                        return false;
                    // as on casting off: remove "Cast off", otherwise showing again adds it a second time
                    GameManager.Instance.Input.RemoveActionListener(new DredgePlayerActionBase[] { LeaveAction(ui) }, ActionLayer.DOCKED);
                    ui.HideUI();
                    ui.StartCoroutine((System.Collections.IEnumerator)ShowUIWithDelay.Invoke(ui, new object[] { dock, 0f }));
                }
                Rebuilt[(int)seat]++;
                WinchCore.Log.Info($"[SplitScreen] dock refresh: {seat} dock UI rebuilt ({why})");
                return true;
            }
            catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] dock refresh {seat} failed: {e.Message}"); return false; }
        }

        /// <summary>The debt bar, for everyone currently docked.</summary>
        private static void RefreshProgress()
        {
            if (!CoopBoat.IsActive) return;
            foreach (var seat in new[] { Seat.P1, Seat.P2 })
                try
                {
                    var ui = DockUiOf(seat);
                    var dock = ui == null ? null : DockRef(ui);
                    var boat = seat == Seat.P2 ? CoopBoat.Secondary : CoopBoat.Primary;
                    if (dock == null || boat == null || !boat.IsDocked || Progress(ui) == null) continue;
                    using (CoopContext.As(seat)) Progress(ui).Init(dock.Data);
                }
                catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] debt progress {seat}: {e.Message}"); }
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(SellModeActionHandler), "ProcessDebtRepayment")]
        [HarmonyPatch(typeof(ItemManager), "RepayDebt")]
        [HarmonyPatch(typeof(DredgeDialogueRunner), "RepayDebt")]
        private static void AfterRepay() => RefreshProgress();
    }
}
