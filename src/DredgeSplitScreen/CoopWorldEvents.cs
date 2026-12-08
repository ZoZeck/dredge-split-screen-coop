using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Random world events are per player (project owner's decision, 2026-12-06).
    ///
    /// The game has one WorldEventManager and one current event. The mod splits its
    /// state by seat (CoopFields): current event, last roll time,
    /// foghorn, banish. Update runs twice — as P1 and
    /// as P2 — and every 0.1 day each player rolls for an event using their own panic,
    /// position and time, as in single-player.
    ///
    /// Rules so that threats don't multiply:
    ///  - a kind (or family: ghost ships, waterspouts, rays, whales, Leviathan)
    ///    running for one player is not rolled for the other;
    ///  - the repeat cooldown is shared — there is one history in the save;
    ///  - boats closer than NearDistance share one event: while one has an
    ///    event, the other doesn't roll; if both are free, P1 rolls for both.
    ///
    /// Event objects get an owner — the player they appeared for: their
    /// Update and coroutines see that player's boat (CoopOwnership.PatchTypes).
    /// </summary>
    [HarmonyPatch]
    internal static class CoopWorldEvents
    {
        public const float NearDistance = 150f;

        private sealed class EventRef { public WorldEvent V; }

        private static readonly AccessTools.FieldRef<WorldEventManager, WorldEvent> Current =
            AccessTools.FieldRefAccess<WorldEventManager, WorldEvent>("currentEvent");
        private static readonly Action<WorldEventManager> RunUpdate =
            AccessTools.MethodDelegate<Action<WorldEventManager>>(AccessTools.Method(typeof(WorldEventManager), "Update"));

        private static readonly HashSet<Type> PatchedTypes = new HashSet<Type>();
        private static bool _inP2;

        private static WorldEventManager Wem => GameManager.Instance == null ? null : GameManager.Instance.WorldEventManager;

        public static void Setup()
        {
            CoopFields.AddSlot("WEM.currentEvent",
                () => Wem == null ? null : new EventRef { V = Current(Wem) },
                v => { if (Wem != null && v is EventRef r) Current(Wem) = r.V; },
                () => new EventRef());
            // P2 starts counting rolls from the moment co-op is enabled.
            CoopFields.AddValueField<WorldEventManager, float>("WEM.timeOfLastRoll", () => Wem, "timeOfLastRoll", () => GameManager.Instance.Time.TimeAndDay);
            CoopFields.AddValueField<WorldEventManager, float>("WEM.foghornHoldTime", () => Wem, "foghornHoldTime", () => 0f);
            CoopFields.AddValueField<WorldEventManager, int>("WEM.foghornBlastCount", () => Wem, "foghornBlastCount", () => 0);
            CoopFields.AddValueField<WorldEventManager, bool>("WEM.isFoghornActive", () => Wem, "isFoghornActive", () => false);
            CoopFields.AddValueField<WorldEventManager, bool>("WEM.isBanishActive", () => Wem, "isBanishActive", () => false);
            WinchCore.Log.Info("[SplitScreen] world events: per-seat state registered");
        }

        /// <summary>The player's current event, without touching the fields.</summary>
        public static WorldEvent EventOf(Seat seat)
        {
            if (!CoopBoat.IsActive) return Wem == null ? null : Current(Wem);
            var r = CoopFields.ValueFor("WEM.currentEvent", seat) as EventRef;
            return r == null ? null : r.V;
        }

        private static Player PlayerOf(Seat s) => s == Seat.P2 ? CoopBoat.Secondary : CoopBoat.Primary;
        private static Seat Other(Seat s) => s == Seat.P1 ? Seat.P2 : Seat.P1;

        public static bool BoatsNear()
        {
            var a = CoopBoat.Primary; var b = CoopBoat.Secondary;
            return a != null && b != null && Vector3.Distance(a.transform.position, b.transform.position) < NearDistance;
        }

        /// <summary>Event family: identical threats of different kinds count as one (CoopRules).</summary>
        public static string Family(WorldEventData d) => d == null ? null : CoopRules.ThreatFamily(d.name);

        // ------------------------------------------------- two Update passes

        [HarmonyPrefix, HarmonyPatch(typeof(WorldEventManager), "Update")]
        private static void UpdatePrefix(out bool __state)
        {
            __state = CoopBoat.IsActive;
            if (__state) CoopContext.Enter(_inP2 ? Seat.P2 : Seat.P1);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(WorldEventManager), "Update")]
        private static void UpdatePostfix(WorldEventManager __instance)
        {
            if (!CoopBoat.IsActive || _inP2) return;
            _inP2 = true;
            try { RunUpdate(__instance); }
            finally { _inP2 = false; }
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(WorldEventManager), "Update")]
        private static Exception UpdateFinalizer(Exception __exception, bool __state)
        {
            if (__state) CoopContext.Exit();
            return __exception;
        }

        // ------------------------------------------------- one event for two nearby boats

        [HarmonyPrefix, HarmonyPatch(typeof(WorldEventManager), "RollForEvent")]
        private static bool RollPrefix()
        {
            if (!CoopBoat.IsActive) return true;
            var me = CoopContext.Current;
            var p1 = PlayerOf(Seat.P1);
            return CoopRules.MayRollEvent((int)me, BoatsNear(), EventOf(Other(me)) != null,
                                          p1 != null && !p1.IsDocked && !p1.IsFishing);
        }

        // ------------------------------------------------- no repeats across both players

        [HarmonyPostfix, HarmonyPatch(typeof(WorldEventManager), "TestWorldEvent", new[] { typeof(WorldEventData), typeof(bool) })]
        private static void TestPostfix(WorldEventData __0, ref bool __result)
        {
            if (!__result || !CoopBoat.IsActive || __0 == null) return;
            var me = CoopContext.Current;
            // "Eyes" is a single object bound to P1's boat (FollowPlayer/EyeParticles).
            var other = EventOf(Other(me));
            __result = CoopRules.RandomEventAllowed((int)me, Family(__0), other == null ? null : Family(other.worldEventData),
                                                    __0.eventType == WorldEventType.EYE_PARTICLES);
        }

        // ------------------------------------------------- direct start (world edge, story)

        /// <summary>
        /// The world edge and the story start an event directly, bypassing the roll. Boats
        /// nearby share one event: if the partner already has the same family
        /// (Leviathan beyond the edge), the second one doesn't appear. Far apart —
        /// each gets their own, even two Leviathans at once (project owner's rule, 2026-12-06).
        /// </summary>
        [HarmonyPrefix, HarmonyPatch(typeof(WorldEventManager), "DoEvent")]
        private static bool DoEventPrefix(WorldEventData __0)
        {
            if (!CoopBoat.IsActive || __0 == null) return true;
            var other = EventOf(Other(CoopContext.Current));
            if (!CoopRules.DirectEventAllowed(BoatsNear(), Family(__0), other == null ? null : Family(other.worldEventData)))
            {
                WinchCore.Log.Info($"[SplitScreen] world event {__0.name} for {CoopContext.Current} skipped: partner nearby already has {other.worldEventData?.name}");
                return false;
            }
            return true;
        }

        // ------------------------------------------------- owner of event objects

        [HarmonyPostfix, HarmonyPatch(typeof(WorldEventManager), "DoEvent")]
        private static void DoEventPostfix(WorldEventManager __instance, WorldEventData __0, bool __runOriginal)
        {
            if (!CoopBoat.IsActive || !__runOriginal) return;
            var ev = Current(__instance);
            if (ev == null) return;
            var seat = CoopContext.Current;
            var newTypes = new List<Type>();
            foreach (var c in ev.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (c == null) continue;
                CoopContext.SetOwner(c, seat);
                var t = c.GetType();
                if (t.Assembly == typeof(Player).Assembly && PatchedTypes.Add(t)) newTypes.Add(t);
            }
            if (newTypes.Count > 0) CoopOwnership.PatchTypes(newTypes);
            WinchCore.Log.Info($"[SplitScreen] world event {(__0 == null ? "?" : __0.name)} for {seat} at ({ev.transform.position.x:F0},{ev.transform.position.z:F0})");
        }

        [HarmonyPrefix, HarmonyPatch(typeof(WorldEventManager), "OnEventFinished")]
        private static void FinishedPrefix(WorldEvent __0, out bool __state)
        {
            __state = CoopBoat.IsActive;
            if (__state) CoopContext.Enter(__0 == null ? null : CoopContext.OwnerOf(__0));
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(WorldEventManager), "OnEventFinished")]
        private static Exception FinishedFinalizer(Exception __exception, bool __state)
        {
            if (__state) CoopContext.Exit();
            return __exception;
        }
    }
}
