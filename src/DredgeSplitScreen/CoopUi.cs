using System;
using System.Collections;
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
    /// Stage 5: each player has their own UI, each in their own half.
    ///
    /// UI layout (from the UiDump dump):
    ///   GameCanvases                [UIController, ShortcutResponder, DialogManager]
    ///     GameCanvas                [Canvas, GridManager]   <- HUD, inventory (PlayerSlidePanel
    ///                                  with the InventoryPanelTab tab), fishing minigame
    ///                                  (CombinedMinigameView), dock (DockUI), dialogues,
    ///                                  cursor, ability bar, spyglass, top panel
    ///     PopupCanvas, Tooltip, ...   — shared windows, stay shared for now
    ///
    /// What is done:
    ///   1. A copy of GameCanvas for P2 — with its own GridManager (cursor, held item).
    ///   2. A separate UIController instance for P2: a new component, fields copied
    ///      from the original, references to GameCanvas objects redirected to the copy,
    ///      state (lists of open windows etc.) is its own, empty.
    ///   3. Reference redirection: components of the copy and of the P2 boat that referenced
    ///      P1's UIController or objects of the original GameCanvas get
    ///      the P2 objects. So the clone's Harvester starts its own minigame, not
    ///      the shared one.
    ///   4. GameManager.UI and GameManager.GridManager fields are swapped per call site.
    ///   5. The copy and P2's UIController are woken up in P2's context: everything they
    ///      create from GameManager.Input.Controls binds to the second
    ///      gamepad.
    ///   6. Layout: the children of each GameCanvas are moved into a container
    ///      stretched over its half of the screen. Everything anchored to the edges and
    ///      center lands in its half by itself.
    ///   7. Safety net: if waking the copy wrote something into singleton fields
    ///      (GameManager, DredgeInputManager, DialogueRunner, UIController P1),
    ///      those fields automatically become swappable per call site.
    /// </summary>
    internal static class CoopUi
    {
        public static GameObject P1Canvas { get; private set; }
        public static GameObject P2Canvas { get; private set; }
        public static GameObject P2Logic { get; private set; }
        public static UIController P2Ui { get; private set; }
        public static GridManager P2Grid { get; private set; }

        // original -> P2 object
        private static readonly Dictionary<Object, Object> Map = new Dictionary<Object, Object>();

        /// <summary>The P2 UI object matching the P1 object (or null).</summary>
        public static Object MapObject(Object o) => o != null && Map.TryGetValue(o, out var m) ? m : null;

        /// <summary>Width of a half's "virtual screen": stash + inventory fit side by side.</summary>
        internal const float LayoutWidth = 1300f;   // two 650 panels side by side (mockup)

        private struct Half
        {
            public Transform Canvas;
            public RectTransform Container;
            public List<Transform> Children;
        }

        private static readonly List<Half> Halves = new List<Half>();

        /// <summary>Scale of the halves (the same for both), 1 outside co-op.</summary>
        public static float HalfScale
        {
            get
            {
                foreach (var h in Halves) if (h.Container != null) return h.Container.localScale.x;
                return 1f;
            }
        }

        // ================================================================ setup

        public static void Setup(GameObject p2Boat)
        {
            var ui = CoopSingletons.RawUi;
            if (ui == null) throw new Exception("no UIController");
            var root = ui.transform;                     // GameCanvases
            var canvasT = root.Find("GameCanvas");
            if (canvasT == null) throw new Exception("GameCanvases/GameCanvas not found");
            P1Canvas = canvasT.gameObject;

            Map.Clear();

            // 1. copy under an inactive holder: no Awake has run yet
            var holder = new GameObject("CoopUiHolder");
            holder.SetActive(false);
            var copy = Object.Instantiate(P1Canvas, holder.transform, false);
            copy.name = "GameCanvas_P2";
            BuildMap(P1Canvas.transform, copy.transform);
            P2Grid = copy.GetComponent<GridManager>();

            // 2. own UIController
            P2Logic = new GameObject("UIController_P2");
            P2Logic.SetActive(false);
            P2Logic.transform.SetParent(root, false);
            P2Ui = (UIController)CloneComponent(ui, P2Logic);
            Map[ui] = P2Ui;

            // Owners — before the copy wakes up: P2 window events (hiding DockUI
            // below and everything after) must not reach P1's UI.
            CoopContext.SetOwner(ui, Seat.P1);
            CoopContext.SetOwner(P2Ui, Seat.P2);
            CoopContext.AddRoot(P1Canvas.transform, Seat.P1);
            CoopContext.AddRoot(holder.transform, Seat.P2);
            CoopContext.AddRoot(copy.transform, Seat.P2);
            CoopContext.AddRoot(P2Logic.transform, Seat.P2);

            // 3. reference redirection
            int remapped = 0;
            remapped += RemapFields(P2Ui);
            foreach (var c in copy.GetComponentsInChildren<Component>(true)) remapped += RemapFields(c);
            if (p2Boat != null)
                foreach (var c in p2Boat.GetComponentsInChildren<Component>(true)) remapped += RemapFields(c);

            // 4. per-call-site swaps — before waking up
            CoopFields.AddField<GameManager, UIController>("UI", () => GameManager.Instance, "<UI>k__BackingField", () => P2Ui);
            CoopFields.AddField<GameManager, GridManager>("GridManager", () => GameManager.Instance, "<GridManager>k__BackingField", () => P2Grid);

            // 5. wake up on behalf of P2, with the singleton-field safety net
            var watched = WatchedSingletons();
            using (CoopContext.As(Seat.P2))
            {
                var before = watched.Select(o => CoopFields.Snapshot(o)).ToList();
                copy.transform.SetParent(root, false);
                copy.transform.SetSiblingIndex(P1Canvas.transform.GetSiblingIndex() + 1);
                P2Logic.SetActive(true);
                for (int i = 0; i < watched.Count; i++)
                    CoopFields.AdoptChanges(watched[i], before[i], "P2 UI wake");
            }
            Object.Destroy(holder);
            P2Canvas = copy;

            // The copy inherited P1's UI STATE at the moment of cloning:
            // the save loads at the dock, and P2 had dock buttons and the debt
            // panel showing even though their boat was not at the dock. As with the boat — "undocked" on
            // behalf of P2 for all components of the copy.
            int undocked = 0;
            using (CoopContext.As(Seat.P2))
            {
                foreach (var mb in copy.GetComponentsInChildren<MonoBehaviour>(true).Concat(P2Logic.GetComponents<MonoBehaviour>()))
                {
                    if (mb == null) continue;
                    var m = mb.GetType().GetMethod("OnPlayerDockedToggled",
                        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(Dock) }, null);
                    if (m == null) continue;
                    try { m.Invoke(mb, new object[] { null }); undocked++; }
                    catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] ui: undock reset {mb.GetType().Name} failed: {e.InnerException?.Message ?? e.Message}"); }
                }
            }
            // DockUI hides the dock buttons in its HideUI — the docking handler does not touch them.
            using (CoopContext.As(Seat.P2))
                foreach (var dock in copy.GetComponentsInChildren<DockUI>(true))
                {
                    try
                    {
                        AccessTools.Method(typeof(DockUI), "HideUI")?.Invoke(dock, null); undocked++;
                        // The copy inherited the dock buttons as objects, but their list
                        // (destinationButtonObjects) is not serialized — in the copy it is
                        // empty, and ClearUI does not find them. Remove them ourselves.
                        if (AccessTools.Field(typeof(DockUI), "destinationButtonContainer")?.GetValue(dock) is Transform cont)
                            foreach (Transform child in cont) Object.Destroy(child.gameObject);
                    }
                    catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] ui: DockUI.HideUI failed: {e.InnerException?.Message ?? e.Message}"); }
                }
            WinchCore.Log.Info($"[SplitScreen] ui: P2 interface set undocked ({undocked} handlers)");

            // Top panel (clock, compass): UIController.OnEnable hides it until
            // GameEvents.OnTopUIToggleRequested(true), which the game sends once
            // at startup — P2's copy will never get it. State is the same as P1's.
            try
            {
                var cgField = AccessTools.Field(typeof(UIController), "topUICanvasGroup");
                bool p1Shown = cgField?.GetValue(ui) is CanvasGroup cg1 && cg1 != null && cg1.alpha > 0.5f;
                if (p1Shown)
                    using (CoopContext.As(Seat.P2))
                        AccessTools.Method(typeof(UIController), "OnTopUIToggleRequested")?.Invoke(P2Ui, new object[] { true });
                WinchCore.Log.Info($"[SplitScreen] ui: P2 top panel {(p1Shown ? "shown" : "left hidden (hidden for P1 too)")}");
            }
            catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] ui: P2 top panel: {e.InnerException?.Message ?? e.Message}"); }

            // 6. layout
            Halves.Clear();
            Halves.Add(MakeHalf(P1Canvas.transform, Seat.P1));
            Halves.Add(MakeHalf(P2Canvas.transform, Seat.P2));
            CoopUiScale.Layout(P1Canvas.transform);
            CoopUiScale.Layout(P2Canvas.transform);
            try
            {
                CoopLayout.Apply(Halves[0].Container as RectTransform, Seat.P1);
                CoopLayout.Apply(Halves[1].Container as RectTransform, Seat.P2);
            }
            catch (Exception e) { WinchCore.Log.Error($"[SplitScreen] layout failed: {e}"); }

            WinchCore.Log.Info(
                $"[SplitScreen] ui: GameCanvas duplicated for P2 ({Map.Count} objects mapped, {remapped} references remapped), " +
                $"P2 UIController and GridManager live, halves laid out");
        }

        private static List<object> WatchedSingletons()
        {
            var gm = GameManager.Instance;
            var list = new List<object> { gm, gm?.Input, gm?.DialogueRunner, CoopSingletons.RawUi };
            return list.Where(o => o != null).ToList();
        }

        // ============================================================== mapping

        private static void BuildMap(Transform orig, Transform copy)
        {
            Map[orig.gameObject] = copy.gameObject;
            var oc = orig.GetComponents<Component>();
            var cc = copy.GetComponents<Component>();
            for (int i = 0; i < oc.Length && i < cc.Length; i++)
                if (oc[i] != null && cc[i] != null && oc[i].GetType() == cc[i].GetType())
                    Map[oc[i]] = cc[i];
            for (int i = 0; i < orig.childCount && i < copy.childCount; i++)
                BuildMap(orig.GetChild(i), copy.GetChild(i));
        }

        private static Object Remap(Object o) =>
            o != null && Map.TryGetValue(o, out var m) ? m : o;

        /// <summary>
        /// Redirect a component's references to P2 objects: Unity object fields and
        /// lists/arrays of objects. Returns how many references were changed.
        /// </summary>
        private static int RemapFields(Component c)
        {
            if (c == null || c is Transform) return 0;
            int n = 0;
            for (var t = c.GetType(); t != null && t != typeof(MonoBehaviour) && t != typeof(Behaviour) &&
                                      t != typeof(Component) && t != typeof(Object); t = t.BaseType)
            {
                foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    try
                    {
                        var v = f.GetValue(c);
                        if (v is Object o)
                        {
                            var m = Remap(o);
                            if (!ReferenceEquals(m, o)) { f.SetValue(c, m); n++; }
                        }
                        else if (v is IList list && !(v is string) && ElementIsUnityObject(f.FieldType))
                        {
                            for (int i = 0; i < list.Count; i++)
                            {
                                if (!(list[i] is Object lo)) continue;
                                var m = Remap(lo);
                                if (!ReferenceEquals(m, lo)) { list[i] = m; n++; }
                            }
                        }
                    }
                    catch { /* field cannot be read — skip */ }
                }
            }
            return n;
        }

        private static bool ElementIsUnityObject(Type t)
        {
            var e = t.IsArray ? t.GetElementType()
                  : t.IsGenericType ? t.GetGenericArguments().FirstOrDefault() : null;
            return e != null && typeof(Object).IsAssignableFrom(e);
        }

        /// <summary>
        /// A second instance of the component on another object: fields copied,
        /// lists are its own (empty for state, copies for object references),
        /// delegates and input actions are not copied — waking up creates them.
        /// </summary>
        private static Component CloneComponent(Component original, GameObject target)
        {
            var type = original.GetType();
            var c = target.AddComponent(type);
            for (var t = type; t != null && t != typeof(MonoBehaviour) && t != typeof(Behaviour); t = t.BaseType)
            {
                foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    try
                    {
                        var v = f.GetValue(original);
                        if (v == null) continue;
                        var ft = f.FieldType;
                        if (typeof(Delegate).IsAssignableFrom(ft)) continue;
                        if (typeof(DredgePlayerActionBase).IsAssignableFrom(ft)) continue;
                        if (ft.IsValueType || v is string || v is Object) { f.SetValue(c, v); continue; }
                        if (v is IList list)
                        {
                            if (ElementIsUnityObject(ft))
                            {
                                if (ft.IsArray) f.SetValue(c, ((Array)v).Clone());
                                else { var nl = (IList)Activator.CreateInstance(ft); foreach (var x in list) nl.Add(x); f.SetValue(c, nl); }
                            }
                            else if (!ft.IsArray && ft.GetConstructor(Type.EmptyTypes) != null)
                                f.SetValue(c, Activator.CreateInstance(ft));   // own state, empty
                            else if (ft.IsArray) f.SetValue(c, ((Array)v).Clone());
                            continue;
                        }
                        if (v is IDictionary || ft.IsGenericType && ft.Name.StartsWith("HashSet"))
                        {
                            if (ft.GetConstructor(Type.EmptyTypes) != null) f.SetValue(c, Activator.CreateInstance(ft));
                            continue;
                        }
                        // other serializable settings objects — shared reference
                        if (ft.IsSerializable) f.SetValue(c, v);
                    }
                    catch { /* skip */ }
                }
            }
            return c;
        }

        // ============================================================== layout

        // Windows wider than a half (the LayoutWidth "virtual screen"): the fraction to
        // shrink to. UpgradeWindow (shipwright upgrades) is 1680 with a half
        // width of 1300: it was clipped on both sides.
        private static readonly Dictionary<string, float> Shrink = new Dictionary<string, float>
        {
            { "UpgradeWindow", 0.74f },
        };
        private static readonly Dictionary<Transform, Vector3> Shrunk = new Dictionary<Transform, Vector3>();

        /// <summary>Size and scale of a half's "virtual screen" — from the current canvas size.</summary>
        private static void SizeHalf(RectTransform rt, Transform canvas, Seat seat)
        {
            var canvasRect = ((RectTransform)canvas).rect;
            float halfW = canvasRect.width * 0.5f;
            float scale = Mathf.Min(1f, halfW / LayoutWidth);
            rt.anchorMin = rt.anchorMax = new Vector2(seat == Seat.P1 ? 0.25f : 0.75f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(halfW / scale, canvasRect.height / scale);
            rt.anchoredPosition = Vector2.zero;
            rt.localScale = new Vector3(scale, scale, 1f);
        }

        private static Vector2Int _laidOutFor;
        private static float _relayoutAt = -1f;

        /// <summary>
        /// The window size changed (the player changed resolution or resized the window) — lay out
        /// the halves again: the layout is computed from the canvas proportions (with stale ones
        /// the UI on an ultrawide screen stood as a column in the middle of the half).
        /// Recalculated half a second after the last change,
        /// when the canvases have already taken the new size.
        /// </summary>
        private static void RelayoutOnResize()
        {
            if (Halves.Count < 2) { _laidOutFor = default; return; }
            var cur = new Vector2Int(Screen.width, Screen.height);
            if (_laidOutFor == default) { _laidOutFor = cur; return; }
            if (cur != _laidOutFor)
            {
                _laidOutFor = cur;
                _relayoutAt = Time.unscaledTime + 0.5f;
                return;
            }
            if (_relayoutAt < 0f || Time.unscaledTime < _relayoutAt) return;
            _relayoutAt = -1f;
            try
            {
                CoopLayout.Teardown(immediate: true);
                CoopUiScale.Teardown();
                SizeHalf(Halves[0].Container as RectTransform, Halves[0].Canvas, Seat.P1);
                SizeHalf(Halves[1].Container as RectTransform, Halves[1].Canvas, Seat.P2);
                CoopUiScale.Layout(P1Canvas.transform);
                CoopUiScale.Layout(P2Canvas.transform);
                CoopLayout.Apply(Halves[0].Container as RectTransform, Seat.P1);
                CoopLayout.Apply(Halves[1].Container as RectTransform, Seat.P2);
                CoopTooltip.Resize();
                CoopPrompts.Resize();
                WinchCore.Log.Info($"[SplitScreen] layout: screen {cur.x}x{cur.y} — halves laid out again (interface, tooltips, prompts)");
            }
            catch (Exception e) { WinchCore.Log.Error($"[SplitScreen] layout: relayout failed: {e}"); }
        }

        private static Half MakeHalf(Transform canvas, Seat seat)
        {
            // RectMask2D clips to its own half. Panels hide by sliding
            // "off the screen edge", and the edge is now the half's border: without clipping
            // P1's hidden inventory slid onto P2's screen as a black rectangle.
            var go = new GameObject("CoopHalf_" + seat, typeof(RectTransform), typeof(UnityEngine.UI.RectMask2D));
            var rt = (RectTransform)go.transform;
            rt.SetParent(canvas, false);

            // The UI is designed for a width of 1920, but a player has 960: the stash (anchored
            // to the left edge) and the inventory (to the right) did not fit side by side and
            // overlapped. So a half is a "virtual screen"
            // LayoutWidth wide with the same height proportion, scaled down
            // to the size of the half. Everything anchored to the corners and
            // center stays in place; text is smaller by (1 - scale).
            SizeHalf(rt, canvas, seat);

            var children = new List<Transform>();
            for (int i = 0; i < canvas.childCount; i++)
            {
                var ch = canvas.GetChild(i);
                if (ch != rt) children.Add(ch);
            }
            foreach (var ch in children)
            {
                ch.SetParent(rt, false);
                // windows wider than a half — shrink the window itself (Container/Window), background
                // dimmers stay full-half; original scale — for leaving co-op
                if (Shrink.TryGetValue(ch.name, out var f) && ch.Find("Container/Window") is Transform win)
                {
                    Shrunk[win] = win.localScale;
                    win.localScale = new Vector3(win.localScale.x * f, win.localScale.y * f, 1f);
                }
            }
            rt.SetAsFirstSibling();
            return new Half { Canvas = canvas, Container = rt, Children = children };
        }

        // ============================================================ P2 top panel

        private static float _topCheckAt = -1f;
        private static readonly AccessTools.FieldRef<UIController, CanvasGroup> TopGroup =
            AccessTools.FieldRefAccess<UIController, CanvasGroup>("topUICanvasGroup");

        /// <summary>
        /// The compass and the panic eye (top panel) are hidden and shown by an event.
        /// If co-op started while P1's panel was hidden (new game
        /// intro), P2's copy stayed empty.
        /// One second after start: if P1's panel is visible, P2's is not, and P2 has no
        /// window open — show it for P2 too.
        /// </summary>
        /// <summary>The player's top panel (compass, panic eye) is visible.</summary>
        public static bool TopVisible(Seat seat)
        {
            var ui = seat == Seat.P2 ? P2Ui : CoopSingletons.RawUi;
            var g = ui == null ? null : TopGroup(ui);
            return g != null && g.gameObject.activeInHierarchy && g.alpha > 0.5f;
        }

        public static void Tick()
        {
            if (!CoopBoat.IsActive || P2Ui == null) { _topCheckAt = -1f; _laidOutFor = default; return; }
            RelayoutOnResize();
            if (_topCheckAt < 0f) { _topCheckAt = Time.unscaledTime + 1f; return; }
            if (_topCheckAt == float.MaxValue || Time.unscaledTime < _topCheckAt) return;
            _topCheckAt = float.MaxValue;
            try
            {
                var p1 = TopGroup(CoopSingletons.RawUi); var p2 = TopGroup(P2Ui);
                if (p1 == null || p2 == null) return;
                ActionLayer layer;
                using (CoopContext.As(Seat.P2)) layer = GameManager.Instance.Input.GetActiveActionLayer();
                if (!CoopRules.TopPanelNeedsShow(p1.alpha > 0.5f, p2.alpha > 0.5f,
                        layer != ActionLayer.BASE && layer != ActionLayer.DOCKED)) return;
                using (CoopContext.As(Seat.P2)) AccessTools.Method(typeof(UIController), "OnTopUIToggleRequested").Invoke(P2Ui, new object[] { true });
                WinchCore.Log.Info("[SplitScreen] ui: P2 top panel (compass, panic eye) was hidden at start — shown");
            }
            catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] ui: top panel check failed: {e.Message}"); }
        }

        // ============================================================ teardown

        public static void Teardown()
        {
            CoopLayout.Teardown();
            CoopUiScale.Teardown();
            foreach (var h in Halves)
            {
                if (h.Canvas == null) continue;
                foreach (var ch in h.Children) if (ch != null) ch.SetParent(h.Canvas, false);
                if (h.Container != null) Object.Destroy(h.Container.gameObject);
            }
            Halves.Clear();
            foreach (var kv in Shrunk) if (kv.Key != null) kv.Key.localScale = kv.Value;
            Shrunk.Clear();

            if (P2Canvas != null) Object.Destroy(P2Canvas);
            if (P2Logic != null) Object.Destroy(P2Logic);
            P2Canvas = null; P2Logic = null; P2Ui = null; P2Grid = null; P1Canvas = null;
            Map.Clear();
        }

        /// <summary>The P2 object for an original (or the original itself if there is no copy).</summary>
        public static T ForP2<T>(T original) where T : Object => Remap(original) as T ?? original;
    }
}
