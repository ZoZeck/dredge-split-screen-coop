using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Small side notifications — only for the player they happened to
    /// (project owner's decision, 2026-12-06): damage, catch, sale, repair etc.
    ///
    /// The game's path: UIController.ShowNotification* → localized string →
    /// GameEvents.TriggerNotification → NotificationsUI. The
    /// OnNotificationTriggered event is a player event (CoopEvents.LocalEvents):
    /// raised on behalf of a player, it reaches only that player's NotificationsUI.
    /// Here the ShowNotification* call runs on behalf of the owner of the
    /// UI (each has their own GameManager.UI), so the notification
    /// lands in the half of whoever's code showed it. Notifications raised
    /// by ownerless world code are still seen by both.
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
            // The notification string loads asynchronously: the completion handler is a method
            // of a closure class created inside ShowNotification*. We remember
            // the player when the closure is created and run the handler on their behalf.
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
            // Overloads call each other — only the outer call is queued.
            if (CoopBoat.IsActive && _depth++ == 0) Pending.Enqueue(seat, UnityEngine.Time.unscaledTime);
            CoopContext.Enter(seat);
        }

        private static int _depth;

        private static Exception ShowFinalizer(Exception __exception)
        {
            if (_depth > 0) _depth--;
            CoopContext.Exit();
            return __exception;
        }

        // Queue of players in request order: localized strings complete in
        // the same order they were requested. Entries older than 10 s mean a string
        // load failure; they are dropped so the queue does not drift.
        private static readonly ExpiringQueue<Seat?> Pending = new ExpiringQueue<Seat?>(10f);

        private static void ClosurePrefix()
        {
            Seat? seat = null;
            if (CoopBoat.IsActive && Pending.TryDequeue(UnityEngine.Time.unscaledTime, out var s)) seat = s;
            CoopContext.Enter(seat);
        }

        private static Exception Finalizer(Exception __exception)
        {
            CoopContext.Exit();
            return __exception;
        }
    }
}
