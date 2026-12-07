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
    /// Монстры мест — один на двоих и идут за ближайшей лодкой
    /// (решение владельца 2026-12-06).
    ///
    /// Ночная рыба Отмелей, змей Скал, монстры Хребта и Прядей, ледяной
    /// монстр, крокодилы и их спавнеры живут в своих местах, в том же
    /// количестве, что в одиночной игре. В оригинале они смотрят только на
    /// GameManager.Player и на сохранённое поле Player (то есть на P1).
    ///
    /// Здесь их Update, FixedUpdate, Start, OnEnable и корутины выполняются от
    /// имени игрока, чья лодка ближе к монстру (или к его спавнеру), а поля
    /// типа Player переставляются на эту лодку. Цель меняется только когда
    /// другая лодка ближе на Hysteresis метров — монстр не мечется.
    ///
    /// Спавнер ночной рыбы (MonsterManager) стоит в центре мира, «ближайший»
    /// для него не имеет смысла: попытка появиться делается за каждого игрока,
    /// а лимит «одна рыба на маршрут» общий — рыб не становится больше.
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

        /// <summary>Чья лодка ближе к монстру — с запасом, чтобы цель не металась.</summary>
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
        /// Перед разборкой коопа (гибель, выход) — все монстры снова охотятся за лодкой
        /// P1. Иначе монстр, нацеленный на P2, держал ссылку на удалённую лодку, и его
        /// Update падал каждый кадр (игровой тест 2026-12-07, экран гибели).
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

            // Ссылки на части лодки (точка обзора, точка крепления, коллайдер…):
            // маленькие огненные рыбы Хребта ищут лодку по playerDetectTransform,
            // который спавнер выдаёт от лодки P1, — второго игрока они не видели
            // и не атаковали (замечание владельца 2026-12-07). Переводим на ту же
            // часть ближайшей лодки.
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

        /// <summary>Та же часть (по пути от корня лодки и номеру компонента) в другой лодке; null — не часть лодки from.</summary>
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

        // --------------------------------------------- спавн ночной рыбы за каждого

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
