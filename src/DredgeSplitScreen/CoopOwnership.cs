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
    /// Stage 3: where the CoopContext comes from.
    ///
    /// Two kinds of patches, both installed at runtime rather than via attributes:
    ///
    /// 1. Lifecycle. For every game MonoBehaviour type that
    ///    appears on a player's boat or camera, the declared
    ///    Start / OnEnable / OnDisable / Update / FixedUpdate / LateUpdate
    ///    and OnTrigger* / OnCollision* methods are wrapped. The prefix opens a scope with the
    ///    component's owner, the finalizer closes it — the finalizer also runs on
    ///    an exception, so the stack does not leak.
    ///
    ///    Unity calls these methods from its native loop, so they cannot be
    ///    inlined into the caller — the hook is reliable.
    ///
    ///    Types with too many instances in the world outside the boats are
    ///    not patched: each of their Updates would pay for the owner lookup for nothing. They
    ///    are listed in the log — if something important for the second boat
    ///    ends up there, it shows right away.
    ///
    /// 2. Input. Update of every DredgePlayerActionBase subclass opens a
    ///    scope by binding set: an action deployed to the second
    ///    gamepad runs its handlers (OnPressBegin and others) as P2.
    ///    Action Update is virtual — not inlined either.
    ///
    /// The patches stay in place after co-op is turned off: without a second boat
    /// there are no owners, and the prefixes change nothing.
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

        // Actions of the second set — by reference to the InControl object.
        private static readonly HashSet<object> P2Controls =
            new HashSet<object>(ReferenceEqualityComparer.Instance);

        // Compiled field access: ActionPrefix is called on every
        // action every frame, FieldInfo.GetValue is too expensive there.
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
                // A second-gamepad action is explicitly P2. A vanilla one is explicitly P1 (or
                // P2 while it holds the shared UI): events raised by the press
                // must know whose they are (CoopEvents).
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
        /// All game types on player objects (boats, UIs, windows, tooltips,
        /// selection frames, dialogues — all CoopContext roots): lifecycle,
        /// coroutines and methods raising player events run on behalf of
        /// the instance's owner.
        ///
        /// Types with many ownerless instances (UISelectable buttons, tooltips…) and roots
        /// added later (cabin windows, tooltip, selection frame) are covered too: otherwise
        /// their code ran as P1 and, e.g., P2's selection frame got stuck on screen. For
        /// ownerless instances the prefix does not change the context — as in vanilla.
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
        /// Closures of shared game objects (GridManager, abilities…) that raise player events
        /// or show a notification run in the context where they were created (e.g. the
        /// "equipment damaged" notification for P2 is shown from an item-name load callback).
        /// Called after the player types: their closures with a this field already run on
        /// behalf of the component's owner and are left alone here.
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

        /// <summary>New types on player objects (buttons and windows created later) — every 10 s.</summary>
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
        /// Wrap the lifecycle methods and coroutines of types in an owner scope.
        /// For types that appear after the boats (world events, monsters).
        /// </summary>
        public static (int added, int failed) PatchTypes(List<Type> accepted)
        {
            var gameAssembly = typeof(Player).Assembly;
            var ourAssembly = typeof(CoopOwnership).Assembly;
            // Methods declared on the type itself and on its game ancestors.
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

            // Coroutines: MoveNext of the generated state machines. Unity calls it
            // from its scheduler, outside any scope — without the patch a P2 component's
            // coroutine would run as P1. The owner is the <>4__this field.
            int coroutines = 0;
            var coPrefix = new HarmonyMethod(typeof(CoopOwnership), nameof(CoroutinePrefix));
            foreach (var t in accepted)
            {
                for (var cur = t; cur != null && cur.Assembly == gameAssembly; cur = cur.BaseType)
                {
                    foreach (var nt in cur.GetNestedTypes(BindingFlags.NonPublic))
                    {
                        // Lambdas and closures of a component (DisplayClass with a this field) are called
                        // later and from anywhere (a string-load callback, a timer) — run them on behalf
                        // of the component's owner.
                        if (!typeof(System.Collections.IEnumerator).IsAssignableFrom(nt) &&
                            !typeof(System.Runtime.CompilerServices.IAsyncStateMachine).IsAssignableFrom(nt))
                        {
                            PatchClosure(nt, cur, finalizer, ref coroutines);
                            continue;
                        }
                        // Async methods (IAsyncStateMachine) — like coroutines: MoveNext after await.
                        var thisField = nt.GetField("<>4__this", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        var move = nt.GetMethod("MoveNext", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                        if (move == null || nt.ContainsGenericParameters || !Patched.Add(move)) continue;
                        // A coroutine that does not touch this (UIController.RemoveWindow etc.):
                        // the owner is not in its fields — it is remembered at start (StartCoroutine).
                        if (thisField != null) CoroutineThis[nt] = thisField;
                        else { NoThisCoroutines.Add(nt); PatchStartCoroutine(); }
                        try { Loader.HarmonyInstance.Patch(move, prefix: coPrefix, finalizer: finalizer); coroutines++; }
                        catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] context: coroutine {nt.Name} not patched: {e.Message}"); }
                    }
                }
            }
            if (coroutines > 0) WinchCore.Log.Info($"[SplitScreen] context: {coroutines} coroutine state machines patched now");

            // Component methods raising GameEvents / ApplicationEvents events
            // (window shown/hidden, tooltip, dock…): the event belongs to the instance's
            // owner, wherever the method was called from (tween callback, Unity
            // event, foreign code). Otherwise both players hear an "ownerless" event.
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

        /// <summary>Methods of a closure with a this field of a component type run on behalf of that component's owner.</summary>
        private static void PatchClosure(Type nt, Type outer, HarmonyMethod finalizer, ref int count)
        {
            if (nt.ContainsGenericParameters) return;
            const BindingFlags FI = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var thisField = nt.GetField("<>4__this", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            bool hasThis = thisField != null && typeof(Component).IsAssignableFrom(thisField.FieldType);
            if (!hasThis)
            {
                // A closure with no reference to a component (UIController.ShowNotification: the
                // notification type and the string-load callback) runs in the
                // context where it was created. Only closures that raise events.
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
        /// Remember the context in which a closure is created. A patch on its constructor
        /// does not work: the constructor is empty, Mono inlines it, and the postfix does not
        /// fire. So the creating methods are patched instead: right after
        /// the closure's newobj, ClosureCreated is called.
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

        /// <summary>Whether the method calls anything on GameEvents / ApplicationEvents (other than subscribing).</summary>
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
                    // showing a notification is a player event too: UIController raises it later,
                    // from the string-load callback, in the context where it was requested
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

        // ------------------------------------------------ coroutines without this

        private sealed class SeatBox { public Seat? Seat; }
        private static readonly HashSet<Type> NoThisCoroutines = new HashSet<Type>();
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, SeatBox> StartedBy =
            new System.Runtime.CompilerServices.ConditionalWeakTable<object, SeatBox>();
        private static bool _startPatched;

        /// <summary>
        /// The owner of a coroutine without a this field is the component that started it (or
        /// the explicit scope at start time). Otherwise, e.g., UIController.RemoveWindow
        /// of a P1 window would raise "window closed" ownerless, reach P2 and
        /// reset P2's input layer.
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
        /// DOTween animation callbacks (OnComplete and others) run outside any
        /// scope — i.e. as P1. Closing P2's inventory restores the input
        /// layer from exactly such a callback, and without the patch would restore P1's layer, not
        /// P2's. All callbacks go through Tween.OnTweenCallback(callback, tween):
        /// the context is taken from the owner of the animation target (tween.target).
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

        /// <summary>Closes the scope and rethrows the exception as is.</summary>
        private static Exception ScopeFinalizer(Exception __exception)
        {
            CoopContext.Exit();
            return __exception;
        }

        /// <summary>Reference comparison: InControl objects may have their own Equals.</summary>
        private sealed class ReferenceEqualityComparer : IEqualityComparer<object>
        {
            public static readonly ReferenceEqualityComparer Instance = new ReferenceEqualityComparer();
            public new bool Equals(object a, object b) => ReferenceEquals(a, b);
            public int GetHashCode(object o) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
        }
    }
}
