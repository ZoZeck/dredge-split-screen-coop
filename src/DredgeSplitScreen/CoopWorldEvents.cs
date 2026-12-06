using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Случайные события мира — у каждого игрока свои (решение владельца 2026-12-06).
    ///
    /// В игре один WorldEventManager и одно текущее событие. Мод делит его
    /// состояние по местам (CoopFields): текущее событие, время последней
    /// попытки, туманный горн, изгнание. Update выполняется дважды — как P1 и
    /// как P2, — и каждый игрок раз в 0,1 дня пробует событие по своей панике,
    /// своему месту и времени, как в одиночной игре.
    ///
    /// Правила, чтобы угроз не становилось больше:
    ///  - вид (или семья: корабли-призраки, смерчи, скаты, киты, Левиафан),
    ///    который идёт у одного, другому не выпадает;
    ///  - задержка повтора общая — история в сейве одна;
    ///  - лодки ближе NearDistance делят одно событие: пока у одного идёт
    ///    событие, другой не пробует; если оба свободны, пробует P1 за двоих.
    ///
    /// Объекты события получают владельца — того, у кого оно появилось: их
    /// Update и корутины видят его лодку (CoopOwnership.PatchTypes).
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
            // P2 начинает отсчёт попыток с момента включения коопа.
            AddValue("WEM.timeOfLastRoll", "timeOfLastRoll", () => GameManager.Instance.Time.TimeAndDay);
            AddValue("WEM.foghornHoldTime", "foghornHoldTime", () => 0f);
            AddValue("WEM.foghornBlastCount", "foghornBlastCount", () => 0);
            AddValue("WEM.isFoghornActive", "isFoghornActive", () => false);
            AddValue("WEM.isBanishActive", "isBanishActive", () => false);
            WinchCore.Log.Info("[SplitScreen] world events: per-seat state registered");
        }

        private static void AddValue(string name, string field, Func<object> p2)
        {
            var f = AccessTools.Field(typeof(WorldEventManager), field);
            CoopFields.AddSlot(name,
                () => Wem == null ? null : f.GetValue(Wem),
                v => { if (Wem != null && v != null) f.SetValue(Wem, v); },
                p2);
        }

        /// <summary>Текущее событие игрока, не трогая поля.</summary>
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

        /// <summary>Семья события: одинаковые угрозы разных видов считаются одной.</summary>
        public static string Family(WorldEventData d)
        {
            if (d == null) return null;
            string n = d.name;
            foreach (var p in new[] { "GhostBoat", "Waterspout", "MonsterRay", "Leviathan" })
                if (n.StartsWith(p, StringComparison.Ordinal)) return p;
            if (n.Contains("Whale")) return "Whale";
            return n;
        }

        // ------------------------------------------------- два прохода Update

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

        // ------------------------------------------------- одно на двоих рядом

        [HarmonyPrefix, HarmonyPatch(typeof(WorldEventManager), "RollForEvent")]
        private static bool RollPrefix()
        {
            if (!CoopBoat.IsActive || !BoatsNear()) return true;
            var me = CoopContext.Current;
            if (EventOf(Other(me)) != null) return false;
            if (me == Seat.P2)
            {
                var p1 = PlayerOf(Seat.P1);
                if (p1 != null && !p1.IsDocked && !p1.IsFishing) return false;
            }
            return true;
        }

        // ------------------------------------------------- без повторов у двоих

        [HarmonyPostfix, HarmonyPatch(typeof(WorldEventManager), "TestWorldEvent", new[] { typeof(WorldEventData), typeof(bool) })]
        private static void TestPostfix(WorldEventData __0, ref bool __result)
        {
            if (!__result || !CoopBoat.IsActive || __0 == null) return;
            var me = CoopContext.Current;
            // «Глаза» — один объект, привязанный к лодке P1 (FollowPlayer/EyeParticles).
            if (me == Seat.P2 && __0.eventType == WorldEventType.EYE_PARTICLES) { __result = false; return; }
            var other = EventOf(Other(me));
            if (other != null && Family(other.worldEventData) == Family(__0)) __result = false;
        }

        // ------------------------------------------------- прямой запуск (край мира, сюжет)

        /// <summary>
        /// Край мира и сюжет запускают событие напрямую, мимо выбора. Лодки
        /// рядом — одно событие на двоих: если у напарника уже идёт та же семья
        /// (Левиафан за краем), второе не появляется. Далеко друг от друга —
        /// у каждого своё, даже два Левиафана сразу (правило владельца 2026-12-06).
        /// </summary>
        [HarmonyPrefix, HarmonyPatch(typeof(WorldEventManager), "DoEvent")]
        private static bool DoEventPrefix(WorldEventData __0)
        {
            if (!CoopBoat.IsActive || __0 == null || !BoatsNear()) return true;
            var other = EventOf(Other(CoopContext.Current));
            if (other != null && Family(other.worldEventData) == Family(__0))
            {
                WinchCore.Log.Info($"[SplitScreen] world event {__0.name} for {CoopContext.Current} skipped: partner nearby already has {other.worldEventData?.name}");
                return false;
            }
            return true;
        }

        // ------------------------------------------------- владелец объектов события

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
