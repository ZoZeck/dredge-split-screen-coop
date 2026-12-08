using System;
using HarmonyLib;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Time for two: "or" instead of "and", maximum instead of sum.
    ///
    /// TimeController belongs to nobody and asks GameManager.Player whether the boat is moving
    /// (IsTimePassingViaMovement -> Controller.IsMoving, GetTimePassageModifier ->
    /// Controller.InputMagnitude, IsTimePassingViaFishing). Without routing, time
    /// would pass only by P1's boat: P1 docked, P2 sailing — time stands still.
    ///
    /// Summing is not allowed — time would fly twice as fast. So
    /// TimeController.Update runs ON BEHALF of the player whose boat currently
    /// "spends" time more: fishing — 1, sailing — input magnitude, idle — 0.
    /// On a tie — P1, as in vanilla. Fields are swapped (CoopFields), so
    /// getters that Mono inlined inside TimeController don't get in the way.
    ///
    /// Rule approved by the project owner (2026-12-06): time passes if at least
    /// one player is sailing or fishing, and is not summed — the speed is as in the original.
    /// </summary>
    [HarmonyPatch(typeof(TimeController), "Update")]
    internal static class CoopTime
    {
        public static Seat LastDriver { get; private set; } = Seat.P1;

        private static void Prefix()
        {
            Seat? seat = null;
            if (CoopBoat.IsActive)
            {
                float s1 = Score(CoopBoat.Primary, CoopSingletons.RawUiP1);
                float s2 = Score(CoopBoat.Secondary, CoopUi.P2Ui);
                seat = s2 > s1 ? Seat.P2 : Seat.P1;
                LastDriver = seat.Value;
            }
            CoopContext.Enter(seat);
        }

        private static Exception Finalizer(Exception __exception)
        {
            CoopContext.Exit();
            return __exception;
        }

        private static readonly AccessTools.FieldRef<UIController, bool> Harvesting =
            AccessTools.FieldRefAccess<UIController, bool>("<IsHarvesting>k__BackingField");

        private static float Score(Player p, UIController ui)
        {
            if (p == null) return 0f;
            if (ui != null && Harvesting(ui)) return 1f;
            var c = p.Controller;
            if (c == null || !c.IsMoving) return 0f;
            return c.InputMagnitude;
        }
    }
}
