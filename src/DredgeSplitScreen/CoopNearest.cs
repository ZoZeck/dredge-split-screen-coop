using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Area monsters are shared by both players and follow the nearest boat
    /// (project owner's decision, 2026-12-06).
    ///
    /// The Marrows night fish, the Gale Cliffs serpent, the Devil's Spine and Twisted Strand monsters, the ice
    /// monster, the crocodiles and their spawners live in their areas, in the same
    /// numbers as in single player. Originally they only look at
    /// GameManager.Player and at a stored Player field (i.e. at P1).
    ///
    /// Here their Update, FixedUpdate, Start, OnEnable and coroutines run on behalf
    /// of the player whose boat is closer to the monster (or its spawner), and fields
    /// of type Player are repointed to that boat. The target changes only when
    /// the other boat is closer by Hysteresis meters, so the monster does not flip-flop.
    ///
    /// The night fish spawner (MonsterManager) sits at the world center, so "nearest"
    /// makes no sense for it: a spawn attempt is made for each player,
    /// but the "one fish per route" limit is shared, so there are no more fish.
    /// </summary>
    internal static class CoopNearest
    {
        public const float Hysteresis = 15f;

        private static readonly string[] TypeNames =
        {
            "MarrowMonster", "GCMonster", "GCMonsterManager", "DSBigMonster", "DSMonsterManager",
            "DSLittleMonster", "DSLittleMonsterSpawner", "TSMonster", "TwistedStrandMonsterManager",
            "IceMonster", "IceMonsterSpawner", "CrocodileSpawner", "CrocodileWorldEvent", "WreckMonster",
        };

        private static readonly string[] Lifecycle = { "Start", "OnEnable", "Update", "FixedUpdate", "LateUpdate" };

        private static readonly Dictionary<int, Seat> Target = new Dictionary<int, Seat>();
        private static readonly Dictionary<Type, FieldInfo[]> PlayerFields = new Dictionary<Type, FieldInfo[]>();
        private static readonly Dictionary<Type, FieldInfo> CoroutineThis = new Dictionary<Type, FieldInfo>();
        private static bool _installed, _spawnP2;

        public static void Install()
        {
            Target.Clear();
            PartMap.Clear();
            if (_installed) return;
            _installed = true;

            var prefix = new HarmonyMethod(typeof(CoopNearest), nameof(Prefix));
            var coPrefix = new HarmonyMethod(typeof(CoopNearest), nameof(CoroutinePrefix));
            var finalizer = new HarmonyMethod(typeof(CoopNearest), nameof(Finalizer));
            const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            int n = 0;
            var seen = new HashSet<MethodBase>();
            foreach (var name in TypeNames)
            {
                var t = AccessTools.TypeByName(name);
                if (t == null) { WinchCore.Log.Warn($"[SplitScreen] nearest: no type {name}"); continue; }
                for (var cur = t; cur != null && cur.Assembly == typeof(Player).Assembly; cur = cur.BaseType)
                {
                    foreach (var mn in Lifecycle)
                    {
                        var m = cur.GetMethod(mn, F, null, Type.EmptyTypes, null);
                        if (m == null || m.IsAbstract || !seen.Add(m)) continue;
                        try { Loader.HarmonyInstance.Patch(m, prefix: prefix, finalizer: finalizer); n++; }
                        catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] nearest: {cur.Name}.{mn}: {e.Message}"); }
                    }
                    foreach (var nt in cur.GetNestedTypes(BindingFlags.NonPublic))
                    {
                        if (!typeof(System.Collections.IEnumerator).IsAssignableFrom(nt) || nt.ContainsGenericParameters) continue;
                        var thisField = nt.GetField("<>4__this", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        var move = nt.GetMethod("MoveNext", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        if (thisField == null || move == null || !seen.Add(move)) continue;
                        CoroutineThis[nt] = thisField;
                        try { Loader.HarmonyInstance.Patch(move, prefix: coPrefix, finalizer: finalizer); n++; }
                        catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] nearest: coroutine {nt.Name}: {e.Message}"); }
                    }
                }
            }

            var trySpawn = AccessTools.Method(typeof(MonsterManager), "TrySpawnMonsters");
            Loader.HarmonyInstance.Patch(trySpawn,
                prefix: new HarmonyMethod(typeof(CoopNearest), nameof(SpawnPrefix)),
                postfix: new HarmonyMethod(typeof(CoopNearest), nameof(SpawnPostfix)),
                finalizer: new HarmonyMethod(typeof(CoopNearest), nameof(SpawnFinalizer)));
            WinchCore.Log.Info($"[SplitScreen] nearest: {n} monster methods patched");
        }

        private static Player PlayerOf(Seat s) => s == Seat.P2 ? CoopBoat.Secondary : CoopBoat.Primary;

        /// <summary>Whose boat is closer to the monster, with a margin so the target does not flip-flop.</summary>
        public static Seat NearestSeat(Component c)
        {
            var p1 = CoopBoat.Primary; var p2 = CoopBoat.Secondary;
            if (p1 == null || p2 == null) return Seat.P1;
            var pos = c.transform.position;
            float d1 = Vector3.Distance(pos, p1.transform.position);
            float d2 = Vector3.Distance(pos, p2.transform.position);
            int id = c.GetInstanceID();
            int? prev = Target.TryGetValue(id, out var was) ? (int)was : (int?)null;
            var seat = (Seat)CoopRules.NearestSeat(prev, d1, d2, Hysteresis);
            Target[id] = seat;
            return seat;
        }

        /// <summary>
        /// Before co-op is torn down (death, exit), all monsters hunt P1's boat
        /// again. Otherwise a monster targeting P2 keeps a reference to the destroyed boat and its
        /// Update throws every frame.
        /// </summary>
        public static void BeforeTeardown()
        {
            if (CoopBoat.Primary == null) return;
            int n = 0;
            foreach (var name in TypeNames)
            {
                var t = AccessTools.TypeByName(name);
                if (t == null) continue;
                foreach (var o in Object.FindObjectsOfType(t))
                    try { Retarget(o, Seat.P1); n++; }
                    catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] nearest: retarget {name} on teardown: {e.Message}"); }
            }
            Target.Clear();
            if (n > 0) WinchCore.Log.Info($"[SplitScreen] nearest: {n} monsters back on P1 before teardown");
        }

        public static Seat? TargetOf(Component c) =>
            c != null && Target.TryGetValue(c.GetInstanceID(), out var s) ? s : (Seat?)null;

        private static void Retarget(object o, Seat seat)
        {
            var t = o.GetType();
            if (!PlayerFields.TryGetValue(t, out var fs))
            {
                var list = new List<FieldInfo>();
                for (var cur = t; cur != null && cur != typeof(MonoBehaviour); cur = cur.BaseType)
                    list.AddRange(cur.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                        .Where(f => f.FieldType == typeof(Player)));
                PlayerFields[t] = fs = list.ToArray();
            }
            var want = PlayerOf(seat);
            foreach (var f in fs)
            {
                var cur = f.GetValue(o) as Player;
                if (cur != null && cur != want && (cur == CoopBoat.Primary || cur == CoopBoat.Secondary)) f.SetValue(o, want);
            }

            // References to boat parts (look point, attach point, collider…):
            // e.g. the small Devil's Spine fire fish find the boat via playerDetectTransform,
            // which the spawner hands out from P1's boat, so they would never see or attack
            // the second player. Repoint them to the same part of the nearest boat.
            if (!PartFields.TryGetValue(t, out var ps))
            {
                var list = new List<FieldInfo>();
                for (var cur = t; cur != null && cur != typeof(MonoBehaviour); cur = cur.BaseType)
                    list.AddRange(cur.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)
                        .Where(f => f.FieldType != typeof(Player) &&
                                    (typeof(Component).IsAssignableFrom(f.FieldType) || f.FieldType == typeof(GameObject))));
                PartFields[t] = ps = list.ToArray();
            }
            if (ps.Length == 0 || want == null) return;
            var other = want == CoopBoat.Primary ? CoopBoat.Secondary : CoopBoat.Primary;
            if (other == null) return;
            foreach (var f in ps)
            {
                var v = f.GetValue(o) as Object;
                if (v == null) continue;
                var mapped = MapPart(v, other.transform, want.transform);
                if (mapped != null && mapped != v && f.FieldType.IsInstanceOfType(mapped)) f.SetValue(o, mapped);
            }
        }

        private static readonly Dictionary<Type, FieldInfo[]> PartFields = new Dictionary<Type, FieldInfo[]>();
        private static readonly Dictionary<long, Object> PartMap = new Dictionary<long, Object>();
        private static readonly List<int> PathBuf = new List<int>();

        /// <summary>The same part (by path from the boat root and component index) in another boat; null if it is not part of boat from.</summary>
        private static Object MapPart(Object v, Transform from, Transform to)
        {
            var tr = v is Component vc ? vc.transform : v is GameObject vg ? vg.transform : null;
            if (tr == null || from == null || to == null || !tr.IsChildOf(from)) return null;
            long key = ((long)v.GetInstanceID() << 32) ^ (uint)to.GetInstanceID();
            if (PartMap.TryGetValue(key, out var hit) && hit != null) return hit;
            PathBuf.Clear();
            for (var x = tr; x != from; x = x.parent) PathBuf.Insert(0, x.GetSiblingIndex());
            var y = to;
            foreach (int i in PathBuf) { if (i >= y.childCount) return null; y = y.GetChild(i); }
            Object res;
            if (v is GameObject) res = y.gameObject;
            else
            {
                var comps = tr.GetComponents(v.GetType());
                int idx = Array.IndexOf(comps, (Component)v);
                var twins = y.GetComponents(v.GetType());
                res = idx >= 0 && idx < twins.Length ? twins[idx] : null;
            }
            if (res != null) PartMap[key] = res;
            return res;
        }

        private static void Enter(object instance)
        {
            Seat? seat = null;
            if (CoopBoat.IsActive && instance is Component c && c != null)
            {
                seat = NearestSeat(c);
                Retarget(c, seat.Value);
            }
            CoopContext.Enter(seat);
        }

        private static void Prefix(object __instance) => Enter(__instance);

        private static void CoroutinePrefix(object __instance)
        {
            object owner = null;
            if (__instance != null && CoroutineThis.TryGetValue(__instance.GetType(), out var f)) owner = f.GetValue(__instance);
            Enter(owner);
        }

        private static Exception Finalizer(Exception __exception)
        {
            CoopContext.Exit();
            return __exception;
        }

        // --------------------------------------------- night fish spawn for each player

        private static void SpawnPrefix(out bool __state)
        {
            __state = CoopBoat.IsActive;
            if (__state) CoopContext.Enter(_spawnP2 ? Seat.P2 : Seat.P1);
        }

        private static readonly Action<MonsterManager> TrySpawnMonsters =
            AccessTools.MethodDelegate<Action<MonsterManager>>(AccessTools.Method(typeof(MonsterManager), "TrySpawnMonsters"));

        private static void SpawnPostfix(MonsterManager __instance)
        {
            if (!CoopBoat.IsActive || _spawnP2) return;
            _spawnP2 = true;
            try { TrySpawnMonsters(__instance); }
            finally { _spawnP2 = false; }
        }

        private static Exception SpawnFinalizer(Exception __exception, bool __state)
        {
            if (__state) CoopContext.Exit();
            return __exception;
        }
    }
}
