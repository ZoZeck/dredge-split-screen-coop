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
    /// Этап 5: свой интерфейс у каждого игрока, каждый в своей половине.
    ///
    /// Устройство интерфейса (из дампа UiDump):
    ///   GameCanvases                [UIController, ShortcutResponder, DialogManager]
    ///     GameCanvas                [Canvas, GridManager]   <- HUD, инвентарь (PlayerSlidePanel
    ///                                  с вкладкой InventoryPanelTab), мини-игра ловли
    ///                                  (CombinedMinigameView), причал (DockUI), диалоги,
    ///                                  курсор, полоса умений, бинокль, верхняя панель
    ///     PopupCanvas, Tooltip, ...   — общие окна, пока остаются общими
    ///
    /// Что делается:
    ///   1. Копия GameCanvas для P2 — со своим GridManager (курсор, предмет в руке).
    ///   2. Свой экземпляр UIController для P2: новый компонент, поля скопированы
    ///      с оригинала, ссылки на объекты GameCanvas переведены на копию,
    ///      состояние (списки открытых окон и т.п.) — своё, пустое.
    ///   3. Перевод ссылок: компоненты копии и лодки P2, ссылавшиеся на
    ///      UIController P1 или на объекты оригинального GameCanvas, получают
    ///      объекты P2. Так Harvester клона запускает свою мини-игру, а не
    ///      общую.
    ///   4. Подмена полей GameManager.UI и GameManager.GridManager по местам.
    ///   5. Пробуждение копии и UIController P2 — в контексте P2: всё, что они
    ///      создают из GameManager.Input.Controls, привязывается ко второму
    ///      геймпаду.
    ///   6. Раскладка: дети каждого GameCanvas переносятся в контейнер,
    ///      растянутый на свою половину экрана. Всё, что привязано к краям и
    ///      центру, само встаёт в свою половину.
    ///   7. Страховка: если пробуждение копии записало что-то в поля синглтонов
    ///      (GameManager, DredgeInputManager, DialogueRunner, UIController P1),
    ///      эти поля становятся подменяемыми по местам автоматически.
    /// </summary>
    internal static class CoopUi
    {
        public static GameObject P1Canvas { get; private set; }
        public static GameObject P2Canvas { get; private set; }
        public static GameObject P2Logic { get; private set; }
        public static UIController P2Ui { get; private set; }
        public static GridManager P2Grid { get; private set; }

        // оригинал -> объект P2
        private static readonly Dictionary<Object, Object> Map = new Dictionary<Object, Object>();

        /// <summary>Объект интерфейса P2, соответствующий объекту P1 (или null).</summary>
        public static Object MapObject(Object o) => o != null && Map.TryGetValue(o, out var m) ? m : null;

        /// <summary>Ширина «виртуального экрана» половины: склад + инвентарь помещаются рядом.</summary>
        internal const float LayoutWidth = 1300f;   // две панели по 650 бок о бок (макет)

        private struct Half
        {
            public Transform Canvas;
            public RectTransform Container;
            public List<Transform> Children;
        }

        private static readonly List<Half> Halves = new List<Half>();

        /// <summary>Масштаб половин (у обеих одинаковый), 1 вне коопа.</summary>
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

            // 1. копия под неактивным держателем: ни один Awake ещё не выполнен
            var holder = new GameObject("CoopUiHolder");
            holder.SetActive(false);
            var copy = Object.Instantiate(P1Canvas, holder.transform, false);
            copy.name = "GameCanvas_P2";
            BuildMap(P1Canvas.transform, copy.transform);
            P2Grid = copy.GetComponent<GridManager>();

            // 2. свой UIController
            P2Logic = new GameObject("UIController_P2");
            P2Logic.SetActive(false);
            P2Logic.transform.SetParent(root, false);
            P2Ui = (UIController)CloneComponent(ui, P2Logic);
            Map[ui] = P2Ui;

            // Владельцы — до пробуждения копии: события окон P2 (скрытие DockUI
            // ниже и все последующие) не должны доходить до интерфейса P1.
            CoopContext.SetOwner(ui, Seat.P1);
            CoopContext.SetOwner(P2Ui, Seat.P2);
            CoopContext.AddRoot(P1Canvas.transform, Seat.P1);
            CoopContext.AddRoot(holder.transform, Seat.P2);
            CoopContext.AddRoot(copy.transform, Seat.P2);
            CoopContext.AddRoot(P2Logic.transform, Seat.P2);

            // 3. перевод ссылок
            int remapped = 0;
            remapped += RemapFields(P2Ui);
            foreach (var c in copy.GetComponentsInChildren<Component>(true)) remapped += RemapFields(c);
            if (p2Boat != null)
                foreach (var c in p2Boat.GetComponentsInChildren<Component>(true)) remapped += RemapFields(c);

            // 4. подмены по местам — до пробуждения
            CoopFields.AddField<GameManager, UIController>("UI", () => GameManager.Instance, "<UI>k__BackingField", () => P2Ui);
            CoopFields.AddField<GameManager, GridManager>("GridManager", () => GameManager.Instance, "<GridManager>k__BackingField", () => P2Grid);

            // 5. пробуждение от имени P2, со страховкой по полям синглтонов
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

            // Копия унаследовала СОСТОЯНИЕ интерфейса P1 на момент клонирования:
            // сейв загружается у причала, и у P2 висели кнопки причала и панель
            // долга, хотя его лодка не у причала. Как и с лодкой — «отчалил» от
            // имени P2 у всех компонентов копии.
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
            // Кнопки причала DockUI прячет своим HideUI — обработчик стыковки их не трогает.
            using (CoopContext.As(Seat.P2))
                foreach (var dock in copy.GetComponentsInChildren<DockUI>(true))
                {
                    try
                    {
                        AccessTools.Method(typeof(DockUI), "HideUI")?.Invoke(dock, null); undocked++;
                        // Кнопки причала копия унаследовала объектами, а их список
                        // (destinationButtonObjects) не сериализуется — у копии он
                        // пуст, и ClearUI их не находит. Убираем сами.
                        if (AccessTools.Field(typeof(DockUI), "destinationButtonContainer")?.GetValue(dock) is Transform cont)
                            foreach (Transform child in cont) Object.Destroy(child.gameObject);
                    }
                    catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] ui: DockUI.HideUI failed: {e.InnerException?.Message ?? e.Message}"); }
                }
            WinchCore.Log.Info($"[SplitScreen] ui: P2 interface set undocked ({undocked} handlers)");

            // Верхняя панель (часы, компас): UIController.OnEnable прячет её до
            // GameEvents.OnTopUIToggleRequested(true), который игра шлёт один раз
            // при старте — копия P2 его уже не получит. Состояние — как у P1.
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

            // 6. раскладка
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
        /// Перевести ссылки компонента на объекты P2: поля-объекты Unity и
        /// списки/массивы объектов. Возвращает, сколько ссылок изменено.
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
                    catch { /* поле не читается — пропускаем */ }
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
        /// Второй экземпляр компонента на другом объекте: поля скопированы,
        /// списки — свои (пустые для состояния, копии для ссылок на объекты),
        /// делегаты и действия ввода не копируются — их создаст пробуждение.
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
                                f.SetValue(c, Activator.CreateInstance(ft));   // своё состояние, пустое
                            else if (ft.IsArray) f.SetValue(c, ((Array)v).Clone());
                            continue;
                        }
                        if (v is IDictionary || ft.IsGenericType && ft.Name.StartsWith("HashSet"))
                        {
                            if (ft.GetConstructor(Type.EmptyTypes) != null) f.SetValue(c, Activator.CreateInstance(ft));
                            continue;
                        }
                        // прочие сериализуемые объекты-настройки — общая ссылка
                        if (ft.IsSerializable) f.SetValue(c, v);
                    }
                    catch { /* пропускаем */ }
                }
            }
            return c;
        }

        // ============================================================== layout

        // Окна шире половины («виртуального экрана» LayoutWidth): доля, до которой
        // уменьшить. UpgradeWindow (улучшения у корабельщика) — 1680 при ширине
        // половины 1300: обрезалось с обеих сторон.
        private static readonly Dictionary<string, float> Shrink = new Dictionary<string, float>
        {
            { "UpgradeWindow", 0.74f },
        };
        private static readonly Dictionary<Transform, Vector3> Shrunk = new Dictionary<Transform, Vector3>();

        /// <summary>Размер и масштаб «виртуального экрана» половины — по нынешнему размеру холста.</summary>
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
        /// Размер окна изменился (игрок сменил разрешение или растянул окно) — разложить
        /// половины заново: раскладка считается от пропорций холста, и со старой на
        /// ультрашироком экране интерфейс стоял колонкой посередине половины (проверка
        /// разрешений 2026-12-08). Пересчёт — через полсекунды после последнего изменения,
        /// когда холсты уже приняли новый размер.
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
            // RectMask2D — обрезка по своей половине. Панели прячутся, уезжая
            // «за край экрана», а край теперь — граница половины: без обрезки
            // скрытый инвентарь P1 уезжал на экран P2 чёрным прямоугольником.
            var go = new GameObject("CoopHalf_" + seat, typeof(RectTransform), typeof(UnityEngine.UI.RectMask2D));
            var rt = (RectTransform)go.transform;
            rt.SetParent(canvas, false);

            // Интерфейс рассчитан на ширину 1920, а у игрока 960: склад (привязан
            // к левому краю) и инвентарь (к правому) не помещались рядом и
            // накладывались. Поэтому половина — это «виртуальный экран»
            // шириной LayoutWidth и той же пропорции высоты, уменьшенный
            // масштабом до размеров половины. Всё, что привязано к углам и
            // центру, остаётся на месте; текст мельче на (1 - масштаб).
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
                // окна шире половины — уменьшить само окно (Container/Window), затемнения
                // фона остаются во всю половину; исходный масштаб — для выхода из коопа
                if (Shrink.TryGetValue(ch.name, out var f) && ch.Find("Container/Window") is Transform win)
                {
                    Shrunk[win] = win.localScale;
                    win.localScale = new Vector3(win.localScale.x * f, win.localScale.y * f, 1f);
                }
            }
            rt.SetAsFirstSibling();
            return new Half { Canvas = canvas, Container = rt, Children = children };
        }

        // ============================================================ верхняя панель P2

        private static float _topCheckAt = -1f;
        private static readonly AccessTools.FieldRef<UIController, CanvasGroup> TopGroup =
            AccessTools.FieldRefAccess<UIController, CanvasGroup>("topUICanvasGroup");

        /// <summary>
        /// Компас и глаз паники (верхняя панель) прячутся и показываются событием.
        /// Если кооп собрался, пока у P1 панель была спрятана (вступление новой
        /// игры), копия P2 так и оставалась пустой (замечание 19, 2026-12-07).
        /// Через секунду после старта: у P1 панель видна, у P2 нет, и у P2 не
        /// открыто окно — показать и у P2.
        /// </summary>
        /// <summary>Верхняя панель (компас, глаз паники) игрока видна.</summary>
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

        /// <summary>Объект P2 для оригинала (или сам оригинал, если копии нет).</summary>
        public static T ForP2<T>(T original) where T : Object => Remap(original) as T ?? original;
    }
}
