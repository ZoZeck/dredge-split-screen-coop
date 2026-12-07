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
    /// Этап 3: откуда берётся контекст CoopContext.
    ///
    /// Два вида патчей, оба ставятся во время выполнения, а не через атрибуты:
    ///
    /// 1. Жизненный цикл. Для каждого игрового типа MonoBehaviour, который
    ///    встречается на лодке или на камере игрока, оборачиваются объявленные
    ///    методы Start / OnEnable / OnDisable / Update / FixedUpdate / LateUpdate
    ///    и OnTrigger* / OnCollision*. Префикс открывает область с владельцем
    ///    компонента, финализатор её закрывает — финализатор выполняется и при
    ///    исключении, так что стек не протекает.
    ///
    ///    Эти методы Unity зовёт из нативного цикла, то есть их невозможно
    ///    встроить в вызывающий код — врезка надёжна.
    ///
    ///    Типы, у которых в мире слишком много экземпляров вне лодок, не
    ///    патчатся: каждый их Update платил бы за поиск владельца впустую. Они
    ///    перечисляются в логе — если в списке окажется что-то важное для
    ///    второй лодки, это видно сразу.
    ///
    /// 2. Ввод. Update каждого подкласса DredgePlayerActionBase открывает
    ///    область по набору биндингов: действие, развёрнутое на второй
    ///    геймпад, выполняет свои обработчики (OnPressBegin и прочие) как P2.
    ///    Update действий виртуальный — тоже не встраивается.
    ///
    /// Патчи остаются стоять и после выключения co-op: без второй лодки
    /// владельцев нет, и префиксы ничего не меняют.
    /// </summary>
    internal static class CoopOwnership
    {
        private static readonly string[] LifecycleNoArgs =
            { "Start", "OnEnable", "OnDisable", "Update", "FixedUpdate", "LateUpdate" };

        private static readonly string[] LifecycleOneArg =
            { "OnTriggerEnter", "OnTriggerStay", "OnTriggerExit",
              "OnCollisionEnter", "OnCollisionStay", "OnCollisionExit" };

        /// <summary>Экземпляров вне лодок больше этого — тип не патчим.</summary>
        private const int MaxForeignInstances = 40;

        private static readonly HashSet<MethodBase> Patched = new HashSet<MethodBase>();
        private static bool _actionsPatched;

        // Действия второго набора — по ссылке на объект InControl.
        private static readonly HashSet<object> P2Controls =
            new HashSet<object>(ReferenceEqualityComparer.Instance);

        // Компилированный доступ к полю: ActionPrefix зовётся на каждом
        // действии каждый кадр, FieldInfo.GetValue там слишком дорог.
        private static readonly AccessTools.FieldRef<DredgePlayerActionBase, InControl.IInputControl> Inner =
            AccessTools.FieldRefAccess<DredgePlayerActionBase, InControl.IInputControl>("playerAction");

        // ------------------------------------------------------------ install

        public static void Install(IEnumerable<GameObject> p1Roots, IEnumerable<GameObject> p2Roots)
        {
            var p1 = p1Roots.Where(g => g != null).ToList();
            var p2 = p2Roots.Where(g => g != null).ToList();

            CoopContext.SetRoots(p1.Select(g => g.transform), p2.Select(g => g.transform));

            IndexP2Controls();
            PatchActions();
            PatchTweenCallbacks();
            PatchLifecycle(p1, p2);
        }

        public static void Uninstall()
        {
            CoopContext.ClearRoots();
            P2Controls.Clear();
            CoopContext.Reset();
        }

        private static void IndexP2Controls()
        {
            P2Controls.Clear();
            var p2 = CoopInput.Player2Bindings;
            if (p2 == null) return;

            foreach (var f in typeof(DredgeControlBindings).GetFields(
                         BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                var v = f.GetValue(p2);
                if (v != null) P2Controls.Add(v);
            }
            WinchCore.Log.Info($"[SplitScreen] context: indexed {P2Controls.Count} P2 controls");
        }

        // ------------------------------------------------------------ actions

        private static void PatchActions()
        {
            if (_actionsPatched) return;
            _actionsPatched = true;

            var prefix = new HarmonyMethod(typeof(CoopOwnership), nameof(ActionPrefix));
            var finalizer = new HarmonyMethod(typeof(CoopOwnership), nameof(ScopeFinalizer));

            var types = typeof(DredgePlayerActionBase).Assembly.GetTypes()
                .Where(t => typeof(DredgePlayerActionBase).IsAssignableFrom(t));

            int n = 0;
            foreach (var t in types)
            {
                var m = t.GetMethod("Update", BindingFlags.Public | BindingFlags.NonPublic |
                                              BindingFlags.Instance | BindingFlags.DeclaredOnly,
                                    null, Type.EmptyTypes, null);
                if (m == null || m.IsAbstract || !Patched.Add(m)) continue;
                try
                {
                    Loader.HarmonyInstance.Patch(m, prefix: prefix, finalizer: finalizer);
                    n++;
                }
                catch (Exception e)
                {
                    WinchCore.Log.Warn($"[SplitScreen] context: action patch {t.Name}.Update failed: {e.Message}");
                }
            }
            WinchCore.Log.Info($"[SplitScreen] context: patched Update of {n} action types");
        }

        private static void ActionPrefix(DredgePlayerActionBase __instance)
        {
            Seat? seat = null;
            if (CoopBoat.IsActive && __instance != null)
            {
                object inner = Inner(__instance);
                // Действие второго геймпада — явно P2. Ванильное — явно P1 (или
                // P2, пока он держит общий UI): события, поднятые нажатием,
                // должны знать, чьи они (CoopEvents).
                if (inner != null)
                    seat = P2Controls.Contains(inner) || CoopInput.P2HasFocus ? Seat.P2 : Seat.P1;
            }
            CoopContext.Enter(seat);
        }

        // ---------------------------------------------------------- lifecycle

        private static void PatchLifecycle(List<GameObject> p1, List<GameObject> p2)
        {
            var gameAssembly = typeof(Player).Assembly;
            var ourAssembly = typeof(CoopOwnership).Assembly;

            // Все игровые типы, встречающиеся на объектах игроков.
            var types = new HashSet<Type>();
            foreach (var root in p1.Concat(p2))
                foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
                    if (mb != null && mb.GetType().Assembly == gameAssembly)
                        types.Add(mb.GetType());

            // Сколько экземпляров каждого типа живёт вне лодок.
            var skipped = new List<string>();
            var accepted = new List<Type>();
            foreach (var t in types)
            {
                int foreign = 0;
                try
                {
                    foreach (var o in Object.FindObjectsOfType(t, true))
                        if (o is Component c && CoopContext.OwnerOf(c) == null) foreign++;
                }
                catch { /* тип без поиска — считаем своим */ }

                if (foreign > MaxForeignInstances) skipped.Add($"{t.Name}({foreign})");
                else accepted.Add(t);
            }

            var (added, failed) = PatchTypes(accepted);

            WinchCore.Log.Info(
                $"[SplitScreen] context: {types.Count} player types, {accepted.Count} accepted, " +
                $"{added} lifecycle methods patched now, {failed} failed, {Patched.Count} total patched\n" +
                $"    accepted: {string.Join(", ", accepted.Select(t => t.Name).OrderBy(s => s).ToArray())}\n" +
                $"    skipped (too many foreign instances): " +
                $"{(skipped.Count == 0 ? "none" : string.Join(", ", skipped.ToArray()))}");
        }

        /// <summary>
        /// Обернуть методы жизненного цикла и корутины типов областью владельца.
        /// Для типов, которые появляются позже лодок (события мира, монстры).
        /// </summary>
        public static (int added, int failed) PatchTypes(List<Type> accepted)
        {
            var gameAssembly = typeof(Player).Assembly;
            var ourAssembly = typeof(CoopOwnership).Assembly;
            // Методы, объявленные на самом типе и на его игровых предках.
            var methods = new HashSet<MethodInfo>();
            foreach (var t in accepted)
            {
                for (var cur = t; cur != null && cur.Assembly == gameAssembly; cur = cur.BaseType)
                {
                    const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic |
                                           BindingFlags.Instance | BindingFlags.DeclaredOnly;
                    foreach (var name in LifecycleNoArgs)
                    {
                        var m = cur.GetMethod(name, F, null, Type.EmptyTypes, null);
                        if (m != null) methods.Add(m);
                    }
                    foreach (var name in LifecycleOneArg)
                    {
                        foreach (var m in cur.GetMethods(F))
                            if (m.Name == name && m.GetParameters().Length == 1) methods.Add(m);
                    }
                }
            }

            var prefix = new HarmonyMethod(typeof(CoopOwnership), nameof(LifecyclePrefix));
            var finalizer = new HarmonyMethod(typeof(CoopOwnership), nameof(ScopeFinalizer));

            // Корутины: MoveNext сгенерированных машин состояний. Unity зовёт его
            // из своего планировщика, вне всякой области — без патча корутина
            // компонента P2 выполнялась бы от имени P1. Владелец — поле <>4__this.
            int coroutines = 0;
            var coPrefix = new HarmonyMethod(typeof(CoopOwnership), nameof(CoroutinePrefix));
            foreach (var t in accepted)
            {
                for (var cur = t; cur != null && cur.Assembly == gameAssembly; cur = cur.BaseType)
                {
                    foreach (var nt in cur.GetNestedTypes(BindingFlags.NonPublic))
                    {
                        if (!typeof(System.Collections.IEnumerator).IsAssignableFrom(nt)) continue;
                        var thisField = nt.GetField("<>4__this", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        var move = nt.GetMethod("MoveNext", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        if (move == null || nt.ContainsGenericParameters || !Patched.Add(move)) continue;
                        // Корутина без обращения к this (UIController.RemoveWindow и т.п.):
                        // владельца нет в полях — он запоминается при запуске (StartCoroutine).
                        if (thisField != null) CoroutineThis[nt] = thisField;
                        else { NoThisCoroutines.Add(nt); PatchStartCoroutine(); }
                        try { Loader.HarmonyInstance.Patch(move, prefix: coPrefix, finalizer: finalizer); coroutines++; }
                        catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] context: coroutine {nt.Name} not patched: {e.Message}"); }
                    }
                }
            }
            if (coroutines > 0) WinchCore.Log.Info($"[SplitScreen] context: {coroutines} coroutine state machines patched now");

            int added = 0, failed = 0;
            foreach (var m in methods)
            {
                if (m.IsAbstract || m.DeclaringType?.Assembly == ourAssembly) continue;
                if (m.IsGenericMethod || m.DeclaringType.ContainsGenericParameters) continue;
                if (!Patched.Add(m)) continue;
                try
                {
                    Loader.HarmonyInstance.Patch(m, prefix: prefix, finalizer: finalizer);
                    added++;
                }
                catch (Exception e)
                {
                    failed++;
                    WinchCore.Log.Warn($"[SplitScreen] context: {m.DeclaringType.Name}.{m.Name} not patched: {e.Message}");
                }
            }

            return (added, failed);
        }

        private static readonly Dictionary<Type, FieldInfo> CoroutineThis = new Dictionary<Type, FieldInfo>();

        private static void CoroutinePrefix(object __instance)
        {
            Seat? seat = null;
            if (CoopBoat.IsActive && __instance != null)
            {
                if (CoroutineThis.TryGetValue(__instance.GetType(), out var f) && f.GetValue(__instance) is Component c)
                    seat = CoopContext.OwnerOf(c);
                else if (StartedBy.TryGetValue(__instance, out var box))
                    seat = box.Seat;
            }
            CoopContext.Enter(seat);
        }

        // ------------------------------------------------ корутины без this

        private sealed class SeatBox { public Seat? Seat; }
        private static readonly HashSet<Type> NoThisCoroutines = new HashSet<Type>();
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, SeatBox> StartedBy =
            new System.Runtime.CompilerServices.ConditionalWeakTable<object, SeatBox>();
        private static bool _startPatched;

        /// <summary>
        /// Владелец корутины без поля this — компонент, который её запустил (или
        /// явная область в момент запуска). Без этого UIController.RemoveWindow
        /// окна P1 поднимал «окно закрыто» ничьим — событие доходило до P2 и
        /// сбрасывало его слой ввода: окно улучшений P2 переставало закрываться
        /// (замечание 15, 2026-12-07).
        /// </summary>
        private static void PatchStartCoroutine()
        {
            if (_startPatched) return;
            _startPatched = true;
            var m = AccessTools.Method(typeof(MonoBehaviour), nameof(MonoBehaviour.StartCoroutine), new[] { typeof(System.Collections.IEnumerator) });
            if (m == null) { WinchCore.Log.Warn("[SplitScreen] context: StartCoroutine not found"); return; }
            Loader.HarmonyInstance.Patch(m, prefix: new HarmonyMethod(typeof(CoopOwnership), nameof(StartCoroutinePrefix)));
        }

        private static void StartCoroutinePrefix(MonoBehaviour __instance, System.Collections.IEnumerator routine)
        {
            if (!CoopBoat.IsActive || routine == null || !NoThisCoroutines.Contains(routine.GetType())) return;
            Seat? seat = __instance != null ? CoopContext.OwnerOf(__instance) : null;
            if (seat == null && CoopContext.IsExplicit) seat = CoopContext.Current;
            StartedBy.Remove(routine);
            StartedBy.Add(routine, new SeatBox { Seat = seat });
        }

        // ------------------------------------------------------------ DOTween

        private static bool _tweensPatched;
        private static FieldInfo _tweenTarget;

        /// <summary>
        /// Колбэки анимаций DOTween (OnComplete и прочие) выполняются вне всякой
        /// области — то есть от имени P1. Закрытие инвентаря P2 возвращает слой
        /// ввода как раз из такого колбэка, и без патча вернуло бы слой P1, а
        /// не P2. Все колбэки идут через Tween.OnTweenCallback(callback, tween):
        /// контекст берётся по владельцу цели анимации (tween.target).
        /// </summary>
        private static void PatchTweenCallbacks()
        {
            if (_tweensPatched) return;
            _tweensPatched = true;
            var tweenType = AccessTools.TypeByName("DG.Tweening.Tween");
            var cbType = AccessTools.TypeByName("DG.Tweening.TweenCallback");
            var m = tweenType == null || cbType == null ? null
                : AccessTools.Method(tweenType, "OnTweenCallback", new[] { cbType, tweenType });
            _tweenTarget = tweenType == null ? null : AccessTools.Field(tweenType, "target");
            if (m == null || _tweenTarget == null) { WinchCore.Log.Warn("[SplitScreen] context: DOTween callback hook not found"); return; }
            Loader.HarmonyInstance.Patch(m,
                prefix: new HarmonyMethod(typeof(CoopOwnership), nameof(TweenPrefix)),
                finalizer: new HarmonyMethod(typeof(CoopOwnership), nameof(ScopeFinalizer)));
            WinchCore.Log.Info("[SplitScreen] context: DOTween callbacks routed by tween target owner");
        }

        private static void TweenPrefix(object __1)
        {
            Seat? seat = null;
            if (CoopBoat.IsActive && __1 != null)
            {
                var target = _tweenTarget.GetValue(__1);
                if (target is Component c) seat = CoopContext.OwnerOf(c);
                else if (target is GameObject go && go != null) seat = CoopContext.OwnerOf(go.transform);
            }
            CoopContext.Enter(seat);
        }

        private static void LifecyclePrefix(object __instance)
        {
            Seat? seat = null;
            if (CoopBoat.IsActive && __instance is Component c) seat = CoopContext.OwnerOf(c);
            CoopContext.Enter(seat);
        }

        /// <summary>Закрывает область и пробрасывает исключение как было.</summary>
        private static Exception ScopeFinalizer(Exception __exception)
        {
            CoopContext.Exit();
            return __exception;
        }

        /// <summary>Сравнение по ссылке: у объектов InControl может быть свой Equals.</summary>
        private sealed class ReferenceEqualityComparer : IEqualityComparer<object>
        {
            public static readonly ReferenceEqualityComparer Instance = new ReferenceEqualityComparer();
            public new bool Equals(object a, object b) => ReferenceEquals(a, b);
            public int GetHashCode(object o) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
        }
    }
}
