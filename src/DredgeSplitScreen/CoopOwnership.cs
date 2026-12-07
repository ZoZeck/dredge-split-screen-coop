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
            { "Awake", "Start", "OnEnable", "OnDisable", "OnDestroy", "Update", "FixedUpdate", "LateUpdate" };

        private static readonly string[] LifecycleOneArg =
            { "OnTriggerEnter", "OnTriggerStay", "OnTriggerExit",
              "OnCollisionEnter", "OnCollisionStay", "OnCollisionExit" };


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
            var (types, added, failed) = PatchRoots();
            WinchCore.Log.Info(
                $"[SplitScreen] context: {types} player types, {added} methods patched now, {failed} failed, {Patched.Count} total patched");
        }

        private static readonly HashSet<Type> SeenTypes = new HashSet<Type>();
        private static float _nextRescan;

        /// <summary>
        /// Все игровые типы на объектах игроков (лодки, интерфейсы, окна, подсказки,
        /// рамки выбора, разговоры — все корни CoopContext): жизненный цикл,
        /// корутины и методы, поднимающие события игрока, выполняются от имени
        /// владельца экземпляра.
        ///
        /// Раньше типы с большим числом «ничьих» экземпляров (кнопки UISelectable,
        /// подсказки TextTooltipRequester…) пропускались, а корни, добавленные после
        /// запуска (окна каюты, подсказка, рамка выбора), не просматривались. Их код
        /// шёл «ничьим», то есть от имени P1: рамка выбора P2 зависала на экране
        /// (замечание 23), окно P1 «оставалось открытым» в интерфейсе P2 и запрещало
        /// его лодке ход (замечание 25). У ничьих экземпляров префикс контекст не
        /// меняет — для них всё как в ванили.
        /// </summary>
        public static (int types, int added, int failed) PatchRoots()
        {
            var gameAssembly = typeof(Player).Assembly;
            var fresh = new List<Type>();
            foreach (var root in CoopContext.AllRoots())
                foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (mb == null) continue;
                    var t = mb.GetType();
                    if (t.Assembly != gameAssembly) continue;
                    if (SeenTypes.Add(t)) fresh.Add(t);
                }
            int globalAdded = 0;
            if (!_globalClosures) { _globalClosures = true; globalAdded = PatchGlobalClosures(); }
            if (fresh.Count == 0) return (SeenTypes.Count, globalAdded, 0);
            var (added, failed) = PatchTypes(fresh);
            return (SeenTypes.Count, added + globalAdded, failed);
        }

        private static bool _globalClosures;

        /// <summary>
        /// Замыкания общих объектов игры (GridManager, способности…), поднимающие события
        /// игрока или показывающие уведомление, — в контексте, где их создали. Пример
        /// (игровой тест 2026-12-07): удар ночной рыбы по P2 — GridManager готовит
        /// «повреждено снаряжение» с загрузкой названия предмета, обратный вызов шёл
        /// «ничьим», и уведомление о повреждении лодки P2 показывалось у P1.
        /// Вызывается после типов игроков: их замыкания с полем this уже идут от
        /// имени владельца компонента и здесь не трогаются.
        /// </summary>
        private static int PatchGlobalClosures()
        {
            var gameAssembly = typeof(Player).Assembly;
            const BindingFlags FI = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var finalizer = new HarmonyMethod(typeof(CoopOwnership), nameof(ScopeFinalizer));
            int n = 0;
            Type[] types;
            try { types = gameAssembly.GetTypes(); }
            catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }
            foreach (var nt in types)
            {
                if (!nt.IsNested || nt.ContainsGenericParameters || !nt.Name.StartsWith("<>c__DisplayClass")) continue;
                List<MethodInfo> raisers;
                try { raisers = nt.GetMethods(FI).Where(m => !m.IsAbstract && !m.IsGenericMethod && !Patched.Contains(m) && RaisesEvents(m)).ToList(); }
                catch { continue; }
                if (raisers.Count == 0) continue;
                CaptureAtCreation(nt);
                foreach (var m in raisers)
                {
                    if (!Patched.Add(m)) continue;
                    try { Loader.HarmonyInstance.Patch(m, prefix: new HarmonyMethod(typeof(CoopOwnership), nameof(ClosureCapturedPrefix)), finalizer: finalizer); n++; }
                    catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] context: global closure {nt.FullName}.{m.Name}: {e.Message}"); }
                }
            }
            WinchCore.Log.Info($"[SplitScreen] context: {n} closure methods of shared objects patched (creation context)");
            return n;
        }

        /// <summary>Новые типы на объектах игроков (кнопки и окна, созданные позже) — раз в 10 с.</summary>
        public static void Tick()
        {
            if (!CoopBoat.IsActive || Time.unscaledTime < _nextRescan) return;
            _nextRescan = Time.unscaledTime + 10f;
            try
            {
                var (types, added, failed) = PatchRoots();
                if (added > 0 || failed > 0)
                    WinchCore.Log.Info($"[SplitScreen] context: new player types, {added} methods patched, {failed} failed ({types} types)");
            }
            catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] context: rescan failed: {e.Message}"); }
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
                        // Лямбды и замыкания компонента (DisplayClass с полем this): их зовут
                        // позже и откуда угодно — обратный вызов загрузки строки, таймер. Так
                        // UIController.ShowNotification поднимал уведомление «ничьим», и его
                        // видели оба игрока. Теперь — от имени владельца компонента.
                        if (!typeof(System.Collections.IEnumerator).IsAssignableFrom(nt) &&
                            !typeof(System.Runtime.CompilerServices.IAsyncStateMachine).IsAssignableFrom(nt))
                        {
                            PatchClosure(nt, cur, finalizer, ref coroutines);
                            continue;
                        }
                        // Асинхронные методы (IAsyncStateMachine) — как корутины: MoveNext после await.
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

            // Методы компонентов, поднимающие события GameEvents / ApplicationEvents
            // (окно показано/скрыто, подсказка, причал…): событие — владельца
            // экземпляра, откуда бы метод ни был вызван (колбэк анимации, событие
            // Unity, чужой код). Иначе «ничье» событие слышат оба игрока.
            foreach (var t in accepted)
                for (var cur = t; cur != null && cur.Assembly == gameAssembly; cur = cur.BaseType)
                {
                    const BindingFlags FM = BindingFlags.Public | BindingFlags.NonPublic |
                                            BindingFlags.Instance | BindingFlags.DeclaredOnly;
                    foreach (var m in cur.GetMethods(FM))
                        if (!m.IsAbstract && !m.IsGenericMethod && !m.ContainsGenericParameters && RaisesEvents(m))
                            methods.Add(m);
                }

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

        private static readonly Dictionary<Type, FieldInfo> ClosureThis = new Dictionary<Type, FieldInfo>();

        /// <summary>Методы замыкания с полем this типа компонента — от имени владельца этого компонента.</summary>
        private static void PatchClosure(Type nt, Type outer, HarmonyMethod finalizer, ref int count)
        {
            if (nt.ContainsGenericParameters) return;
            const BindingFlags FI = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var thisField = nt.GetField("<>4__this", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            bool hasThis = thisField != null && typeof(Component).IsAssignableFrom(thisField.FieldType);
            if (!hasThis)
            {
                // Замыкание без ссылки на компонент (UIController.ShowNotification: тип
                // уведомления и обратный вызов загрузки строки) — выполняется в том
                // контексте, в котором его создали. Только замыкания, поднимающие события.
                if (!nt.Name.StartsWith("<>c__DisplayClass")) return;
                var raisers = nt.GetMethods(FI).Where(m => !m.IsAbstract && !m.IsGenericMethod && RaisesEvents(m)).ToList();
                if (raisers.Count == 0) return;
                CaptureAtCreation(nt);
                foreach (var m in raisers)
                {
                    if (!Patched.Add(m)) continue;
                    try { Loader.HarmonyInstance.Patch(m, prefix: new HarmonyMethod(typeof(CoopOwnership), nameof(ClosureCapturedPrefix)), finalizer: finalizer); count++; }
                    catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] context: closure {outer.Name}.{nt.Name}.{m.Name} not patched: {e.Message}"); }
                }
                return;
            }
            ClosureThis[nt] = thisField;
            var prefix = new HarmonyMethod(typeof(CoopOwnership), nameof(ClosurePrefix));
            foreach (var m in nt.GetMethods(FI))
            {
                if (m.IsAbstract || m.IsGenericMethod || !Patched.Add(m)) continue;
                try { Loader.HarmonyInstance.Patch(m, prefix: prefix, finalizer: finalizer); count++; }
                catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] context: closure {outer.Name}.{nt.Name}.{m.Name} not patched: {e.Message}"); }
            }
        }

        private static readonly HashSet<ConstructorInfo> CaptureCtors = new HashSet<ConstructorInfo>();
        private static readonly HashSet<MethodBase> Transpiled = new HashSet<MethodBase>();

        /// <summary>
        /// Запомнить контекст, в котором создаётся замыкание. Патч на его конструктор
        /// не годится: конструктор пустой, Mono его встраивает, и постфикс не
        /// срабатывает (так уведомление об ударе по P2 изредка уходило P1, игровой
        /// тест 2026-12-07). Поэтому правятся методы-создатели: сразу после
        /// newobj замыкания вызывается ClosureCreated.
        /// </summary>
        private static void CaptureAtCreation(Type nt)
        {
            var outer = nt.DeclaringType;
            if (outer == null) return;
            foreach (var ctor in nt.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
                CaptureCtors.Add(ctor);
            const BindingFlags FA = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var creators = new List<MethodBase>();
            foreach (var t in new[] { outer }.Concat(outer.GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public)))
            {
                if (t.ContainsGenericParameters) continue;
                creators.AddRange(t.GetMethods(FA).Where(m => !m.IsAbstract && !m.IsGenericMethod && !m.ContainsGenericParameters));
                creators.AddRange(t.GetConstructors(FA));
            }
            var transpiler = new HarmonyMethod(typeof(CoopOwnership), nameof(CaptureTranspiler));
            foreach (var m in creators)
            {
                if (Transpiled.Contains(m)) continue;
                bool creates = false;
                try
                {
                    if (m.GetMethodBody() == null) continue;
                    foreach (var ins in PatchProcessor.GetOriginalInstructions(m))
                        if (ins.opcode == System.Reflection.Emit.OpCodes.Newobj && ins.operand is ConstructorInfo c && CaptureCtors.Contains(c)) { creates = true; break; }
                }
                catch { continue; }
                if (!creates) continue;
                Transpiled.Add(m);
                try { Loader.HarmonyInstance.Patch(m, transpiler: transpiler); }
                catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] context: closure creator {outer.Name}.{m.Name}: {e.Message}"); }
            }
        }

        private static IEnumerable<CodeInstruction> CaptureTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            var record = AccessTools.Method(typeof(CoopOwnership), nameof(ClosureCreated));
            foreach (var ins in instructions)
            {
                yield return ins;
                if (ins.opcode == System.Reflection.Emit.OpCodes.Newobj && ins.operand is ConstructorInfo c && CaptureCtors.Contains(c))
                {
                    yield return new CodeInstruction(System.Reflection.Emit.OpCodes.Dup);
                    yield return new CodeInstruction(System.Reflection.Emit.OpCodes.Call, record);
                }
            }
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, SeatBox> ClosureSeat =
            new System.Runtime.CompilerServices.ConditionalWeakTable<object, SeatBox>();

        private static void ClosureCreated(object __instance)
        {
            if (!CoopBoat.IsActive || __instance == null || !CoopContext.IsExplicit) return;
            ClosureSeat.Remove(__instance);
            ClosureSeat.Add(__instance, new SeatBox { Seat = CoopContext.Current });
        }

        private static void ClosureCapturedPrefix(object __instance)
        {
            Seat? seat = null;
            if (CoopBoat.IsActive && __instance != null && ClosureSeat.TryGetValue(__instance, out var box)) seat = box.Seat;
            CoopContext.Enter(seat);
        }

        private static void ClosurePrefix(object __instance)
        {
            Seat? seat = null;
            if (CoopBoat.IsActive && __instance != null && ClosureThis.TryGetValue(__instance.GetType(), out var f) && f.GetValue(__instance) is Component c)
                seat = CoopContext.OwnerOf(c);
            CoopContext.Enter(seat);
        }

        private static readonly HashSet<MethodBase> Scanned = new HashSet<MethodBase>();
        private static readonly HashSet<MethodBase> Raisers = new HashSet<MethodBase>();

        /// <summary>Вызывает ли метод что-то у GameEvents / ApplicationEvents (кроме подписки).</summary>
        private static bool RaisesEvents(MethodInfo m)
        {
            if (!Scanned.Add(m)) return Raisers.Contains(m);
            try
            {
                if (m.GetMethodBody() == null) return false;
                foreach (var ins in PatchProcessor.GetOriginalInstructions(m))
                {
                    if (!(ins.operand is MethodInfo callee)) continue;
                    var dt = callee.DeclaringType;
                    // показ уведомления — тоже событие игрока: UIController поднимает его позже,
                    // из обратного вызова загрузки строки, в контексте, где его попросили
                    if (dt == typeof(UIController) && callee.Name.StartsWith("ShowNotification")) { Raisers.Add(m); return true; }
                    if (dt != typeof(GameEvents) && dt != typeof(ApplicationEvents)) continue;
                    var n = callee.Name;
                    if (n.StartsWith("add_") || n.StartsWith("remove_") || n.StartsWith("get_")) continue;
                    Raisers.Add(m);
                    return true;
                }
            }
            catch { }
            return false;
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
            var starter = __instance != null ? CoopContext.OwnerOf(__instance) : null;
            int? s = CoopRules.CoroutineSeat(null, starter == null ? (int?)null : (int)starter.Value,
                                             CoopContext.IsExplicit ? (int?)(int)CoopContext.Current : null);
            Seat? seat = s == null ? (Seat?)null : (Seat)s.Value;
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
