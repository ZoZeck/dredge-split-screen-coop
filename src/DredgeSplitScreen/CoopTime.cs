using System;
using HarmonyLib;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Время для двоих: «или» вместо «и», максимум вместо суммы.
    ///
    /// TimeController ничей и спрашивает у GameManager.Player, движется ли лодка
    /// (IsTimePassingViaMovement -> Controller.IsMoving, GetTimePassageModifier ->
    /// Controller.InputMagnitude, IsTimePassingViaFishing). Без разводки время
    /// шло только по лодке P1: P1 у причала, P2 плавает — время стоит (тестер:
    /// time=0,675 весь прогон).
    ///
    /// Суммировать нельзя — время улетало бы вдвое быстрее. Поэтому
    /// TimeController.Update выполняется ОТ ИМЕНИ того игрока, чья лодка сейчас
    /// «тратит» время сильнее: рыбачит — 1, плывёт — величина ввода, стоит — 0.
    /// При равенстве — P1, как в ванили. Подменяются поля (CoopFields), поэтому
    /// встроенные Mono геттеры внутри TimeController не мешают.
    ///
    /// Правило утверждено пользователем 2026-12-06: время идёт, если хотя бы
    /// один игрок плывёт или рыбачит, и не суммируется — скорость как в оригинале.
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
