using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Event bus: who hears an event and on whose behalf.
    ///
    /// GameEvents (86 events) and ApplicationEvents (23) are global. They are heard
    /// by the boats, the UI and the world. Without routing, every event of one player
    /// reached the components of both: P1 turns on the light — the icon lights up in P2's bar,
    /// P1's spyglass darkens both halves, P1 opens the inventory — P2's
    /// UI reacts.
    ///
    /// The rule:
    ///   1. A PLAYER EVENT (the LocalEvents list — dock, abilities, windows, input
    ///      layer, boat appearance…) raised EXPLICITLY on behalf of player X
    ///      is not heard by the other player's components.
    ///   2. Everything else is heard by everyone, but a handler on a player's component
    ///      runs on behalf of ITS OWNER. Example: the day change is raised by the
    ///      unowned TimeController — P2's bar handles it as P2 and reads
    ///      its own data.
    ///   Unowned subscribers (world, monsters, shared UI) always hear everyone, as in
    ///   vanilla: a monster must react to any boat's foghorn.
    ///
    /// "Explicitly" means a scope is open in CoopContext: a player component's
    /// lifecycle or its input action. A player event raised implicitly (by unowned
    /// code) is delivered to everyone: whose it is is unknown.
    ///
    /// Why not the other way round (filter everything): story abilities are shared, and
    /// OnPlayerAbilitiesChanged is raised by the action of the player who handed in the relic.
    /// With a filter, the second player's boat would never learn about the unlocked ability.
    ///
    /// Mechanics: prefixes on the add_/remove_ accessors of every event.
    /// A handler whose target is a component is replaced by a wrapper built via
    /// Expression for the exact delegate type. Accessors of field-like events
    /// contain a CompareExchange loop, Mono doesn't inline them — interception
    /// is reliable. Unlike trigger methods like OnX?.Invoke(): those are tiny
    /// and get inlined.
    /// </summary>
    internal static class CoopEvents
    {
        /// <summary>
        /// Tooltips: an unowned request (shared menu with no owner — settings, pause) is shown
        /// only by the panel of whoever drives the shared menu (playtest 2026-12-07: two
        /// "Game mode" tooltips).
        /// </summary>
        private static readonly HashSet<string> SharedUiEvents = new HashSet<string> { "OnUITooltipRequested", "OnUITooltipClearRequested" };

        /// <summary>Events that belong to the player who raised them.</summary>
        private static readonly HashSet<string> LocalEvents = new HashSet<string>
        {
            // windows and modes — per player
            "OnGameWindowToggled", "OnPopupWindowToggled", "OnTopUIToggleRequested",
            "OnMaintenanceModeToggled", "OnQuestGridViewChange", "OnDetailPopupShowChange",
            "OnUIWindowToggled", "OnDialogToggled", "OnUITooltipRequested", "OnUITooltipClearRequested",
            "OnInputActionLayerChanged",
            // item grid — each player has their own cursor and inventory
            "OnItemPickedUp", "OnItemPlaceComplete", "OnItemQuickMoved", "OnItemHoveredChanged",
            "OnItemRotated", "OnFocusedGridCellChanged", "OnItemRemovedFromCursor",
            "OnCanInstallHoveredItemChanged",
            // the boat and its state
            "OnPlayerDockedToggled", "OnHarvestModeToggled", "OnActivelyHarvestingChanged",
            "OnHarvestZoneBecomeActive", "OnPlayerInteractedWithPOI", "OnTeleportBegin", "OnTeleportComplete",
            "OnPlayerHitByMonster", "OnMonsterAttachedToPlayer", "OnPlayerEnteredOoze",
            "OnPlayerStatsChanged", "OnEquipmentDamageChanged", "OnPlayerDamageChanged",
            "OnUpgradesChanged", "OnBoatModelChanged", "OnIcebreakerEquipChanged",
            "OnFoghornStyleChanged", "OnBoatColorsChanged", "OnBoatBuntingChanged", "OnBoatFlagChanged",
            // abilities
            "OnPlayerAbilitySelected", "OnPlayerAbilityToggled", "OnAbilityItemCycled",
            "OnRadialMenuShowingToggled",
            // dialogue — per player (goal 6)
            "OnDialogueStarted", "OnDialogueCompleted",
            // small side notifications — only to the player they happened to (project owner's decision, 2026-12-06)
            "OnNotificationTriggered",
        };

        private sealed class Entry
        {
            public Component Target;
            /// <summary>Owner of a non-component handler, determined at subscription.</summary>
            public Seat? PlainOwner;
            public bool Local;
            public string Event;
        }

        // Original handler -> its wrappers. A stack: one handler can be
        // subscribed twice if OnEnable fired without OnDisable.
        private static readonly Dictionary<Delegate, Stack<Delegate>> Wrappers =
            new Dictionary<Delegate, Stack<Delegate>>();

        private static readonly Dictionary<MethodBase, KeyValuePair<string, bool>> AccessorInfo =
            new Dictionary<MethodBase, KeyValuePair<string, bool>>();

        public static long Skipped, RanAsOwner, Wrapped;
        public static int PatchedEvents { get; private set; }

        // ------------------------------------------------------------ install

        public static void Install(Harmony harmony)
        {
            var addGeneric = typeof(CoopEvents).GetMethod(nameof(AddPrefix), BindingFlags.NonPublic | BindingFlags.Static);
            var removeGeneric = typeof(CoopEvents).GetMethod(nameof(RemovePrefix), BindingFlags.NonPublic | BindingFlags.Static);
            int ok = 0, failed = 0;

            foreach (var type in new[] { typeof(GameEvents), typeof(ApplicationEvents) })
            {
                foreach (var ev in type.GetEvents(BindingFlags.Public | BindingFlags.NonPublic |
                                                  BindingFlags.Instance | BindingFlags.Static))
                {
                    var add = ev.GetAddMethod(true);
                    var remove = ev.GetRemoveMethod(true);
                    if (add == null || remove == null) continue;
                    bool local = LocalEvents.Contains(ev.Name);
                    AccessorInfo[add] = new KeyValuePair<string, bool>(ev.Name, local);
                    AccessorInfo[remove] = new KeyValuePair<string, bool>(ev.Name, local);
                    try
                    {
                        var t = ev.EventHandlerType;
                        harmony.Patch(add, prefix: new HarmonyMethod(addGeneric.MakeGenericMethod(t)));
                        harmony.Patch(remove, prefix: new HarmonyMethod(removeGeneric.MakeGenericMethod(t)));
                        ok++;
                    }
                    catch (Exception e)
                    {
                        failed++;
                        WinchCore.Log.Warn($"[SplitScreen] events: {type.Name}.{ev.Name} not patched: {e.Message}");
                    }
                }
            }

            PatchedEvents = ok;
            var unknown = LocalEvents.Where(n => !AccessorInfo.Values.Any(v => v.Key == n)).ToArray();
            WinchCore.Log.Info(
                $"[SplitScreen] events: {ok} events routed ({LocalEvents.Count - unknown.Length} player-local), {failed} failed" +
                (unknown.Length > 0 ? $"; unknown local names: {string.Join(", ", unknown)}" : ""));
        }

        // ------------------------------------------------------------ patches

        // The accessor argument is changed via ref value. The prefix is generic and
        // constructed for each event's delegate type (MakeGenericMethod):
        // HarmonyX does not write __args changes back — the
        // self-test showed that, so a typed ref parameter is needed.
        // __originalMethod tells which event this is.
        private static void AddPrefix<T>(ref T value, MethodBase __originalMethod) where T : class
        {
            if (!(value is Delegate handler) || handler.Target == null) return;
            var c = handler.Target as Component;
            Seat? plainOwner = null;
            if (c == null)
            {
        // Handler classes owned by a player: the grid action modes
        // (DefaultActionHandler etc.) are created by the player's GridManager.
        // Without an owner, P2's handler added its "Place / Rotate /
        // Discard" to P1's action set — prompts were doubled, and P2's
        // gamepad controlled P1's item.
                if (!(handler.Target is BaseGridModeActionHandler)) return;
                plainOwner = CoopBoat.IsActive ? CoopContext.Current : Seat.P1;
            }
            if (!AccessorInfo.TryGetValue(__originalMethod, out var info)) return;

            var wrapper = MakeWrapper(handler, new Entry { Target = c, PlainOwner = plainOwner, Local = info.Value, Event = info.Key });
            if (!(wrapper is T typed)) return;

            if (!Wrappers.TryGetValue(handler, out var stack))
                Wrappers[handler] = stack = new Stack<Delegate>();
            stack.Push(wrapper);
            value = typed;
            Wrapped++;
        }

        private static void RemovePrefix<T>(ref T value) where T : class
        {
            if (!(value is Delegate handler)) return;
            if (!Wrappers.TryGetValue(handler, out var stack) || stack.Count == 0) return;
            if (stack.Pop() is T typed) value = typed;
            if (stack.Count == 0) Wrappers.Remove(handler);
        }

        // ------------------------------------------------------------ dispatch

        /// <summary>
        /// -1 — don't call; 0 — call as is; 1 — call in the owner's
        /// context (Exit after the call).
        /// </summary>
        private static int Enter(Entry e)
        {
            if (!CoopBoat.IsActive) return 0;
            var owner = e.Target != null ? CoopContext.OwnerOf(e.Target) : e.PlainOwner;
            int? ctx = CoopContext.IsExplicit ? (int?)(int)CoopContext.Current : null;
            switch (CoopRules.EventRoute(owner == null ? (int?)null : (int)owner.Value, e.Local, ctx,
                                         SharedUiEvents.Contains(e.Event), CoopRules.SharedUiPad(CoopInput.P2HasFocus)))
            {
                case CoopRules.Route.Skip: Skipped++; return -1;
                case CoopRules.Route.AsIs: return 0;
            }
            if (ctx == null && e.Local && owner == Seat.P2) ReportImplicit(e.Event);
            CoopContext.Enter(owner);
            RanAsOwner++;
            return 1;
        }

        private static readonly Dictionary<string, int> ImplicitReports = new Dictionary<string, int>();

        /// <summary>
        /// A player event raised by unowned code (outside a player scope) is heard
        /// by both. Such sites cause bugs like "P2 is controlled by P1's code":
        /// the first three cases per event are logged with a stack trace so they
        /// show up in the project owner's play sessions.
        /// </summary>
        private static void ReportImplicit(string ev)
        {
            ImplicitReports.TryGetValue(ev, out int n);
            if (n >= 3) return;
            ImplicitReports[ev] = n + 1;
            var lines = Environment.StackTrace.Split('\n');
            var st = string.Join(" | ", lines.Skip(4).Take(8).Select(l => l.Trim()));
            WinchCore.Log.Warn($"[SplitScreen] events: player event {ev} raised outside any player scope (heard by both): {st}");
        }

        private static void Exit(int token)
        {
            if (token == 1) CoopContext.Exit();
        }

        private static readonly MethodInfo EnterMethod =
            typeof(CoopEvents).GetMethod(nameof(Enter), BindingFlags.NonPublic | BindingFlags.Static);
        private static readonly MethodInfo ExitMethod =
            typeof(CoopEvents).GetMethod(nameof(Exit), BindingFlags.NonPublic | BindingFlags.Static);

        // Wrapper factory per delegate type: compiled once, while
        // there are thousands of subscriptions on scene load.
        private static readonly Dictionary<Type, Func<Delegate, Entry, Delegate>> Factories =
            new Dictionary<Type, Func<Delegate, Entry, Delegate>>();

        private static Delegate MakeWrapper(Delegate handler, Entry entry)
        {
            try
            {
                var type = handler.GetType();
                if (!Factories.TryGetValue(type, out var factory))
                    Factories[type] = factory = BuildFactory(type);
                return factory(handler, entry);
            }
            catch (Exception e)
            {
                WinchCore.Log.Warn($"[SplitScreen] events: wrapper for {entry.Event} failed: {e.Message}");
                return null;
            }
        }

        /// <summary>
        /// (h, e) => (TDelegate)((a, b, ...) =>
        ///     { var t = Enter(e); if (t >= 0) try { ((TDelegate)h)(a, b, ...); } finally { Exit(t); } })
        /// </summary>
        private static Func<Delegate, Entry, Delegate> BuildFactory(Type type)
        {
            var h = Expression.Parameter(typeof(Delegate), "h");
            var e = Expression.Parameter(typeof(Entry), "e");
            var ps = type.GetMethod("Invoke").GetParameters()
                         .Select(p => Expression.Parameter(p.ParameterType, p.Name)).ToArray();

            var token = Expression.Variable(typeof(int), "t");
            var body = Expression.Block(
                new[] { token },
                Expression.Assign(token, Expression.Call(EnterMethod, e)),
                Expression.IfThen(
                    Expression.GreaterThanOrEqual(token, Expression.Constant(0)),
                    Expression.TryFinally(
                        Expression.Invoke(Expression.Convert(h, type), ps),
                        Expression.Call(ExitMethod, token))));

            var inner = Expression.Lambda(type, body, ps);
            return Expression.Lambda<Func<Delegate, Entry, Delegate>>(
                Expression.Convert(inner, typeof(Delegate)), h, e).Compile();
        }

        // ------------------------------------------------------- self-test

        /// <summary>
        /// Whether the bus mechanism works: a constructed generic prefix with a
        /// ref parameter that rewrites the argument (HarmonyX does not write
        /// __args back). If this fails, the bus is not installed,
        /// and that shows in the log rather than silently.
        /// </summary>
        public static bool ArgsWriteBackWorks(Harmony harmony)
        {
            try
            {
                var target = typeof(CoopEvents).GetMethod(nameof(Probe), BindingFlags.NonPublic | BindingFlags.Static);
                var prefix = typeof(CoopEvents).GetMethod(nameof(ProbePrefix), BindingFlags.NonPublic | BindingFlags.Static)
                                               .MakeGenericMethod(typeof(string));
                harmony.Patch(target, prefix: new HarmonyMethod(prefix));
                string got = Probe("original");
                WinchCore.Log.Info($"[SplitScreen] events: ref-generic probe returned \"{got}\"");
                return got == "rewritten";
            }
            catch (Exception ex)
            {
                WinchCore.Log.Error($"[SplitScreen] events: ref-generic probe failed: {ex}");
                return false;
            }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static string Probe(string value) => value;

        private static void ProbePrefix<T>(ref T value) where T : class => value = "rewritten" as T;

        public static string Snapshot() =>
            $"events: wrapped={Wrapped} skipped={Skipped} ranAsOwner={RanAsOwner} live={Wrappers.Count}";
    }
}
