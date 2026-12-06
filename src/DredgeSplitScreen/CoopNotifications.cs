using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Маленькие уведомления сбоку — только у того игрока, с кем это случилось
    /// (решение владельца 2026-12-06): урон, улов, продажа, починка и т.п.
    ///
    /// Путь в игре: UIController.ShowNotification* → строка из локализации →
    /// GameEvents.TriggerNotification → NotificationsUI. Событие
    /// OnNotificationTriggered — событие игрока (CoopEvents.LocalEvents):
    /// поднятое от имени игрока, оно доходит только до его NotificationsUI.
    /// Здесь вызов ShowNotification* выполняется от имени владельца
    /// интерфейса (GameManager.UI у каждого свой), так что уведомление
    /// попадает в половину того, чей код его показал. Уведомления, поднятые
    /// ничьим кодом мира, по-прежнему видят оба.
    /// </summary>
    internal static class CoopNotifications
    {
        private static bool _installed;

        public static void Install()
        {
            if (_installed) return;
            _installed = true;
            var prefix = new HarmonyMethod(typeof(CoopNotifications), nameof(Prefix));
            var finalizer = new HarmonyMethod(typeof(CoopNotifications), nameof(Finalizer));
            var showFinalizer = new HarmonyMethod(typeof(CoopNotifications), nameof(ShowFinalizer));
            int n = 0;
            foreach (var m in typeof(UIController).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (!m.Name.StartsWith("ShowNotification", StringComparison.Ordinal) || m.IsAbstract) continue;
                try { Loader.HarmonyInstance.Patch(m, prefix: prefix, finalizer: showFinalizer); n++; }
                catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] notifications: {m.Name}: {e.Message}"); }
            }
            // Строка уведомления грузится асинхронно: обработчик завершения — метод
            // класса-замыкания, который создаётся внутри ShowNotification*. Запоминаем
            // игрока при создании замыкания и выполняем обработчик от его имени.
            int lambdas = 0;
            foreach (var nt in typeof(UIController).GetNestedTypes(BindingFlags.NonPublic))
            {
                var bodies = Array.FindAll(nt.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly),
                    x => x.Name.Contains("ShowNotification"));
                if (bodies.Length == 0) continue;
                foreach (var b in bodies)
                {
                    Loader.HarmonyInstance.Patch(b, prefix: new HarmonyMethod(typeof(CoopNotifications), nameof(ClosurePrefix)), finalizer: finalizer);
                    lambdas++;
                }
            }
            WinchCore.Log.Info($"[SplitScreen] notifications: {n} UIController.ShowNotification* and {lambdas} completion handlers patched");
        }

        public static Seat? SeatOf(UIController ui)
        {
            if (!CoopBoat.IsActive || ui == null) return null;
            if (ui == CoopUi.P2Ui) return Seat.P2;
            if (ui == CoopSingletons.RawUiP1) return Seat.P1;
            return null;
        }

        private static void Prefix(UIController __instance, MethodBase __originalMethod)
        {
            var seat = SeatOf(__instance);
            // Перегрузки зовут друг друга — в очередь только внешний вызов.
            if (CoopBoat.IsActive && _depth++ == 0) Pending.Enqueue((seat, UnityEngine.Time.unscaledTime));
            CoopContext.Enter(seat);
        }

        private static int _depth;

        private static Exception ShowFinalizer(Exception __exception)
        {
            if (_depth > 0) _depth--;
            CoopContext.Exit();
            return __exception;
        }

        // Очередь игроков в порядке запросов: строки локализации завершаются в
        // том же порядке, в котором их запросили. Записи старше 10 с — сбой
        // загрузки строки, их выбрасываем, чтобы очередь не съехала.
        private static readonly System.Collections.Generic.Queue<(Seat? seat, float at)> Pending =
            new System.Collections.Generic.Queue<(Seat?, float)>();

        private static void ClosurePrefix()
        {
            Seat? seat = null;
            if (CoopBoat.IsActive)
            {
                float now = UnityEngine.Time.unscaledTime;
                while (Pending.Count > 0 && now - Pending.Peek().at > 10f) Pending.Dequeue();
                if (Pending.Count > 0) seat = Pending.Dequeue().seat;
            }
            CoopContext.Enter(seat);
        }

        private static Exception Finalizer(Exception __exception)
        {
            CoopContext.Exit();
            return __exception;
        }
    }
}
