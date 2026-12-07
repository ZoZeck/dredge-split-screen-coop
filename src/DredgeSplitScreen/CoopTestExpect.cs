using System.Linq;
using HarmonyLib;
using InControl;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Проверки для команды автотеста «expect &lt;условие&gt; [секунды]».
    /// Каждая отвечает на один вопрос о том, что игрок видит или может сделать,
    /// и смотрит на настоящее состояние игры, а не на флаги мода.
    /// </summary>
    internal static class Expect
    {
        private static readonly Vector3[] C = new Vector3[4];

        public static Rect ScreenRectOf(RectTransform rt) => ScreenRect(rt);
        private static Rect ScreenRect(RectTransform rt)
        {
            rt.GetWorldCorners(C);
            return Rect.MinMaxRect(C[0].x, C[0].y, C[2].x, C[2].y);
        }

        /// <summary>Источник ввода игрока — геймпад (значки подсказок геймпадные).</summary>
        public static bool Gamepad(Seat seat)
        {
            var v = CoopFields.ValueFor("InputType", seat);
            return v is BindingSourceType b && b == BindingSourceType.DeviceBindingSource;
        }

        public static bool WindowShowing(Seat seat, UIWindowType type)
        {
            var ui = seat == Seat.P1 ? CoopSingletons.RawUiP1 : CoopUi.P2Ui;
            var list = ui == null ? null : AccessTools.Field(typeof(UIController), "showingWindowTypes")?.GetValue(ui) as System.Collections.IEnumerable;
            return list != null && list.Cast<object>().Any(o => o is UIWindowType t && t == type);
        }

        /// <summary>Карта игрока открыта и стоит в его половине.</summary>
        public static bool MapShowing(Seat seat)
        {
            foreach (var m in Object.FindObjectsOfType<MapWindow>(true))
            {
                if ((CoopContext.OwnerOf(m) ?? Seat.P1) != seat || !m.IsShowing) continue;
                var r = ScreenRect((RectTransform)m.transform);
                float cx = r.center.x / Screen.width;
                return seat == Seat.P1 ? cx < 0.5f : cx > 0.5f;
            }
            return false;
        }

        /// <summary>Окно каюты/причала игрока открыто и целиком в его половине.</summary>
        public static bool PopupInHalf<T>(Seat seat) where T : PopupWindow
        {
            foreach (var w in Object.FindObjectsOfType<T>(true))
            {
                if ((CoopContext.OwnerOf(w) ?? Seat.P1) != seat || !w.IsShowing) continue;
                var win = w.transform.Find("Container/Window") as RectTransform ?? (RectTransform)w.transform;
                var r = ScreenRect(win);
                float x0 = seat == Seat.P1 ? 0f : Screen.width / 2f;
                bool inside = r.xMin >= x0 - 2f && r.xMax <= x0 + Screen.width / 2f + 2f;
                if (!inside)
                {
                    var path = w.name; for (var t = w.transform.parent; t != null; t = t.parent) path = t.name + "/" + path;
                    Winch.Core.WinchCore.Log.Info($"[SplitScreen] TEST popup {typeof(T).Name} {seat} rect {r} at {path} scale {w.transform.lossyScale.x:F3}");
                }
                return inside;
            }
            return false;
        }

        /// <summary>Затемнение вокруг открытой карты закрывает всю половину игрока (как в оригинале — весь экран).</summary>
        public static bool MapScrimCoversHalf(Seat seat)
        {
            foreach (var m in Object.FindObjectsOfType<MapWindow>(true))
            {
                if ((CoopContext.OwnerOf(m) ?? Seat.P1) != seat || !m.IsShowing) continue;
                var scrim = m.transform.Find("Container/Scrim") as RectTransform;
                if (scrim == null || !scrim.gameObject.activeInHierarchy) return false;
                var r = ScreenRect(scrim);
                float x0 = seat == Seat.P1 ? 0f : Screen.width / 2f;
                return r.xMin <= x0 + 2f && r.xMax >= x0 + Screen.width / 2f - 2f && r.yMin <= 2f && r.yMax >= Screen.height - 2f;
            }
            return false;
        }

        private static readonly AccessTools.FieldRef<TooltipUI, CanvasGroup> TooltipGroup = AccessTools.FieldRefAccess<TooltipUI, CanvasGroup>("canvasGroup");
        private static readonly AccessTools.FieldRef<TooltipUI, RectTransform> TooltipRect = AccessTools.FieldRefAccess<TooltipUI, RectTransform>("containerRect");

        /// <summary>Подсказка видна и целиком в половине своего игрока.</summary>
        public static bool TooltipShowing(TooltipUI t)
        {
            if (t == null) return false;
            var cg = TooltipGroup(t); var rt = TooltipRect(t);
            if (cg == null || rt == null || cg.alpha < 0.5f || !rt.gameObject.activeInHierarchy) return false;
            var r = ScreenRect(rt);
            bool p1 = t == CoopTooltip.P1;
            float half = Screen.width / 2f;
            return p1 ? r.xMax <= half + 2f : r.xMin >= half - 2f;
        }

        private static readonly AccessTools.FieldRef<TooltipUI, RectTransform> TooltipCursor = AccessTools.FieldRefAccess<TooltipUI, RectTransform>("cachedCursorRef");

        /// <summary>Подсказка видна и не закрывает ячейку под курсором.</summary>
        public static bool TooltipClearOfCursor(TooltipUI t)
        {
            if (!TooltipShowing(t)) return false;
            var cur = TooltipCursor(t);
            if (cur == null) return false;
            var a = ScreenRect(TooltipRect(t)); var b = ScreenRect(cur);
            bool clear = !a.Overlaps(b);
            if (!clear) Winch.Core.WinchCore.Log.Info($"[SplitScreen] TEST tooltip {a} overlaps cursor {b}");
            return clear;
        }

        private static readonly AccessTools.FieldRef<UIFocusObject, GameObject> FocusTarget = AccessTools.FieldRefAccess<UIFocusObject, GameObject>("targetObject");

        /// <summary>Список открытых окон интерфейса игрока пуст (иначе игра не даёт лодке плыть).</summary>
        public static bool NoWindows(Seat seat)
        {
            var ui = seat == Seat.P2 ? CoopUi.P2Ui : CoopSingletons.RawUi;
            return ui != null && ui.ShowingWindowTypes.Count == 0;
        }

        private static readonly AccessTools.FieldRef<UIFocusObject, RectTransform> FocusContainer = AccessTools.FieldRefAccess<UIFocusObject, RectTransform>("container");

        /// <summary>Рамка выбора видна, а её цели нет или цель скрыта — рамка «висит» на экране (замечание 23).</summary>
        public static bool FrameStale(UIFocusObject f)
        {
            if (f == null) return false;
            var c = FocusContainer(f);
            if (c == null || !c.gameObject.activeInHierarchy) return false;
            var t = FocusTarget(f);
            return t == null || !t.activeInHierarchy;
        }

        /// <summary>
        /// Объекты мира рядом с лодкой (пояс 0 от ближайшей лодки) включены — у лодки
        /// не гаснет мир, как бы далеко ни был напарник (замечание 29).
        /// </summary>
        public static bool NearVisible(Player boat, System.Action<string> log)
        {
            if (boat == null) return false;
            int near = 0;
            foreach (var cu in Object.FindObjectsOfType<Cullable>(true))
            {
                var mate = boat == CoopBoat.Secondary ? CoopBoat.Primary : CoopBoat.Secondary;
                float dMe = Vector3.Distance(cu.transform.position, boat.transform.position);
                if (mate != null && Vector3.Distance(cu.transform.position, mate.transform.position) <= dMe) continue;
                if (CoopCulling.DistanceBand(cu, -1) != 0) continue;   // ближний пояс по порогам игры
                near++;
                if (!cu.gameObject.activeSelf) { log?.Invoke($"[SplitScreen] TEST culled near {boat.name}: {cu.name}"); return false; }
            }
            log?.Invoke($"[SplitScreen] TEST {near} cullables near {boat.name} ({(boat == CoopBoat.Secondary ? "P2" : "P1")}), all active");
            return near > 0;
        }

        /// <summary>У ближайшей к лодке точки лова (до 20 м) включены и идут частицы — точку видно (замечание 29).</summary>
        public static bool PoiParticles(Player boat, System.Action<string> log)
        {
            if (boat == null) return false;
            HarvestPOI best = null; float bd = 20f;
            foreach (var h in Object.FindObjectsOfType<HarvestPOI>(true))
            {
                float d = Vector3.Distance(h.transform.position, boat.transform.position);
                if (d < bd) { bd = d; best = h; }
            }
            if (best == null) { log?.Invoke("[SplitScreen] TEST no fishing spot within 20 m"); return false; }
            var ps = best.GetComponentsInChildren<ParticleSystem>(false);
            int live = ps.Count(p => p.isPlaying && p.particleCount > 0);
            log?.Invoke($"[SplitScreen] TEST spot \"{best.name}\" active={best.gameObject.activeInHierarchy} particle systems={ps.Length} live={live}");
            return best.gameObject.activeInHierarchy && live > 0;
        }

        /// <summary>Рамка выбора игрока стоит на кнопке из его интерфейса.</summary>
        public static bool FocusIn(UIFocusObject f, string pathPart)
        {
            if (f == null) return false;
            var t = FocusTarget(f);
            if (t == null) return false;
            for (var x = t.transform; x != null; x = x.parent)
                if (x.name == pathPart) return true;
            return false;
        }

        /// <summary>Уведомления обоих игроков — у левого края своей половины и не наезжают
        /// ни на общие часы, ни на свой компас.</summary>
        public static bool P2NotesClearOfClock()
        {
            var go = GameObject.Find("CoopSharedClock");
            var tp = go == null ? null : go.transform.Find("TopPanel_Shared") as RectTransform;
            if (tp == null) return false;
            var clock = ScreenRect(tp);
            bool any = false;
            foreach (var seat in new[] { Seat.P1, Seat.P2 })
            {
                var canvas = seat == Seat.P1 ? CoopUi.P1Canvas : CoopUi.P2Canvas;
                if (canvas == null) return false;
                var all = canvas.GetComponentsInChildren<RectTransform>(true);
                var holder = all.FirstOrDefault(x => x.name == "NotificationHolder");
                var compass = all.FirstOrDefault(x => x.name == "Compass" && x.parent != null && x.parent.name == "TopPanel");
                if (holder == null) return false;
                float x0 = seat == Seat.P1 ? 0f : Screen.width / 2f;
                foreach (var n in holder.GetComponentsInChildren<NotificationUI>(false))
                {
                    any = true;
                    var r = ScreenRect((RectTransform)n.transform);
                    string why = r.Overlaps(clock) ? $"clock {clock}"
                        : compass != null && compass.gameObject.activeInHierarchy && r.Overlaps(ScreenRect(compass)) ? $"compass {ScreenRect(compass)}"
                        : r.xMin > x0 + 20f || r.xMin < x0 - 2f ? $"not at left edge {x0}" : null;
                    if (why != null) { Winch.Core.WinchCore.Log.Info($"[SplitScreen] TEST note {seat} {r} {why}"); return false; }
                }
            }
            return any;
        }

        /// <summary>Общие часы по центру экрана.</summary>
        public static bool ClockCentered()
        {
            var go = GameObject.Find("CoopSharedClock");
            var tp = go == null ? null : go.transform.Find("TopPanel_Shared") as RectTransform;
            if (tp == null) return false;
            var r = ScreenRect(tp);
            return Mathf.Abs(r.center.x - Screen.width / 2f) < 6f && r.yMax >= Screen.height - 20f;
        }

        private static RectTransform InventoryPanel(Seat seat)
        {
            var canvas = seat == Seat.P1 ? CoopUi.P1Canvas : CoopUi.P2Canvas;
            var t = canvas == null ? null : canvas.GetComponentsInChildren<Transform>(true).FirstOrDefault(x => x.name == "PlayerSlidePanel");
            var back = t == null ? null : t.Find("Backplate") as RectTransform;
            return back;
        }

        /// <summary>Окно лова целиком в своей половине и не заходит на трюм.</summary>
        public static bool FishWindowBesideInventory(Seat seat)
        {
            var canvas = seat == Seat.P1 ? CoopUi.P1Canvas : CoopUi.P2Canvas;
            var view = canvas == null ? null : canvas.GetComponentInChildren<HarvestMinigameView>(true);
            var back = view == null ? null : view.transform.Find("Container/Backplate") as RectTransform;
            var inv = InventoryPanel(seat);
            if (back == null || inv == null || !back.gameObject.activeInHierarchy) return false;
            var a = ScreenRect(back); var b = ScreenRect(inv);
            float x0 = seat == Seat.P1 ? 0f : Screen.width / 2f;
            return a.xMin >= x0 - 2f && a.xMax <= b.xMin + 2f && a.yMin >= 0f;
        }

        private static readonly AccessTools.FieldRef<HarvestMinigameView, GameObject> Tray = AccessTools.FieldRefAccess<HarvestMinigameView, GameObject>("storageTrayContainer");

        /// <summary>Лоток улова виден, на экране и левее трюма.</summary>
        public static bool TrayBesideInventory(Seat seat)
        {
            var canvas = seat == Seat.P1 ? CoopUi.P1Canvas : CoopUi.P2Canvas;
            var view = canvas == null ? null : canvas.GetComponentInChildren<HarvestMinigameView>(true);
            var tray = view == null ? null : Tray(view);
            var inv = InventoryPanel(seat);
            if (tray == null || inv == null || !tray.activeInHierarchy) return false;
            var a = ScreenRect((RectTransform)tray.transform); var b = ScreenRect(inv);
            return a.yMin >= 0f && a.xMax <= b.xMin + 2f;
        }

        /// <summary>
        /// Значок над местом действия свой у каждого (замечание 30): у P2 — отдельный
        /// экземпляр в его интерфейсе, у каждого — слой, который видит только своя камера.
        /// </summary>
        public static bool InteractSplit(System.Action<string> log)
        {
            var i1 = CoopInteractPoint.For(Seat.P1); var i2 = CoopInteractPoint.For(Seat.P2);
            if (i1 == null || i2 == null || i1 == i2) { log($"interact: P1={i1} P2={i2}"); return false; }
            InteractPointUI ui2;
            using (CoopContext.As(Seat.P2)) ui2 = GameManager.Instance.UI.InteractPointUI;
            if (ui2 != i2) { log("interact: P2 UI holds another icon"); return false; }
            foreach (var (cam, own, other) in new[] { (CoopBoat.Cam1, i1, i2), (CoopBoat.Cam2, i2, i1) })
            {
                CoopInteractPoint.ApplyFor(cam);
                bool ok = own.GetComponentsInChildren<Renderer>(true).All(r => r.enabled)
                       && other.GetComponentsInChildren<Renderer>(true).All(r => !r.enabled);
                if (!ok) { log($"interact: before {cam.name} wrong icon enabled"); return false; }
            }
            return true;
        }
    }
}

namespace DredgeSplitScreen
{
    /// <summary>Тест: сколько уведомлений получила панель уведомлений каждой половины.</summary>
    [HarmonyPatch(typeof(NotificationsUI), "OnNotificationTriggered")]
    internal static class CoopTestNotes
    {
        public static readonly int[] Received = new int[2];
        private static int _stacks = 12;

        private static void Postfix(NotificationsUI __instance, string __1)
        {
            if (!CoopTest.Active) return;
            var seat = CoopContext.OwnerOf(__instance) ?? Seat.P1;
            Received[seat == Seat.P2 ? 1 : 0]++;
            Winch.Core.WinchCore.Log.Info($"[SplitScreen] TEST NOTE -> {seat}: {__1}");
            if (_stacks-- > 0)
                Winch.Core.WinchCore.Log.Info("[SplitScreen] TEST NOTE stack: " + string.Join(" < ", System.Linq.Enumerable.Take(
                    System.Linq.Enumerable.Select(new System.Diagnostics.StackTrace().GetFrames() ?? new System.Diagnostics.StackFrame[0],
                        f => f.GetMethod() == null ? "?" : f.GetMethod().DeclaringType?.Name + "." + f.GetMethod().Name), 22)));
        }
    }
}

namespace DredgeSplitScreen
{
    /// <summary>
    /// Тест: нет ли светлой полоски на стыке половин (затемнение карты).
    /// Кадр берётся в конце отрисовки (ScreenCapture), сравниваются столбцы у
    /// середины экрана с соседними слева и справа на нескольких высотах.
    /// </summary>
    internal sealed class SeamProbe : UnityEngine.MonoBehaviour
    {
        public static bool? Closed;
        public static string Detail = "";
        private static SeamProbe _inst;

        public static void Request()
        {
            Closed = null;
            if (_inst == null) _inst = new UnityEngine.GameObject("CoopTestSeamProbe").AddComponent<SeamProbe>();
            _inst.StartCoroutine(_inst.Capture());
        }

        private System.Collections.IEnumerator Capture()
        {
            // Как команда shot: снимок в файл, затем чтение файла. Захват текстуры
            // прямо в кадре (CaptureScreenshotAsTexture) иногда ловил чужой кадр.
            string path = System.IO.Path.Combine(UnityEngine.Application.temporaryCachePath, "coop-seam-probe.png");
            if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
            UnityEngine.ScreenCapture.CaptureScreenshot(path);
            float until = UnityEngine.Time.unscaledTime + 5f;
            while (!System.IO.File.Exists(path) && UnityEngine.Time.unscaledTime < until) yield return null;
            yield return new UnityEngine.WaitForSecondsRealtime(0.3f);   // файл дописан
            var tex = new UnityEngine.Texture2D(2, 2);
            try { UnityEngine.ImageConversion.LoadImage(tex, System.IO.File.ReadAllBytes(path)); }
            catch (System.Exception e) { Detail = "seam probe: " + e.Message; Closed = false; yield break; }
            int w = tex.width, h = tex.height, mid = w / 2;
            // Шов — столбец у середины, который светлее (или темнее) ОБОИХ соседей через
            // пиксель, и так по всей высоте. Края картинки мира (ель в одной половине,
            // небо в другой) отличаются только от одного соседа — их отсекает min/max,
            // а случайные строки — медиана по высоте.
            float L(int x, int y) { var c = tex.GetPixel(x, y); return (0.299f * c.r + 0.587f * c.g + 0.114f * c.b) * 255f; }
            float worst = 0f;
            for (int col = mid - 1; col <= mid; col++)
            {
                var devs = new System.Collections.Generic.List<float>();
                for (int y = h / 10; y < h * 9 / 10; y += 12)
                {
                    float a1 = L(col - 2, y), b1 = L(col + 2, y), v = L(col, y);
                    devs.Add(UnityEngine.Mathf.Max(v - UnityEngine.Mathf.Max(a1, b1), UnityEngine.Mathf.Min(a1, b1) - v, 0f));
                }
                devs.Sort();
                worst = UnityEngine.Mathf.Max(worst, devs[devs.Count / 2]);
            }
            Destroy(tex);
            // было: незакрытая полоска +60…80; полпикселя полутона на стыке (до ~12) глазом не видно
            Closed = worst < 10f;
            Detail = $"seam column differs from its half by {worst:F1}";
            Winch.Core.WinchCore.Log.Info($"[SplitScreen] TEST SEAM {Detail}");
        }
    }
}

namespace DredgeSplitScreen
{
    /// <summary>Тест: кто и от чьего имени просит показать уведомление (отладка маршрута уведомлений).</summary>
    [HarmonyLib.HarmonyPatch]
    internal static class CoopTestNoteSource
    {
        private static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            foreach (var m in typeof(UIController).GetMethods(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
                if (m.Name.StartsWith("ShowNotification")) yield return m;
        }

        private static int _left = 30;

        private static void Prefix(UIController __instance, System.Reflection.MethodBase __originalMethod, object[] __args)
        {
            if (!CoopTest.Active || _left-- <= 0) return;
            var owner = CoopContext.OwnerOf(__instance);
            Winch.Core.WinchCore.Log.Info($"[SplitScreen] TEST NOTESRC {__originalMethod.Name}({(__args.Length > 1 ? __args[1] : "")}) ui={owner} ctx={CoopContext.Current} explicit={CoopContext.IsExplicit} < " +
                string.Join(" < ", System.Linq.Enumerable.Take(System.Linq.Enumerable.Select(new System.Diagnostics.StackTrace().GetFrames() ?? new System.Diagnostics.StackFrame[0],
                    f => f.GetMethod() == null ? "?" : f.GetMethod().DeclaringType?.Name + "." + f.GetMethod().Name), 14)));
        }
    }
}

namespace DredgeSplitScreen
{
    /// <summary>Тест: обо что ударилась лодка (отладка автопилота).</summary>
    [HarmonyLib.HarmonyPatch(typeof(PlayerCollider), "OnCollisionEnter")]
    internal static class CoopTestCollisionLog
    {
        private static void Postfix(PlayerCollider __instance, UnityEngine.Collision __0)
        {
            if (!CoopTest.Active || __0 == null || __0.collider == null) return;
            var seat = CoopContext.OwnerOf(__instance);
            Winch.Core.WinchCore.Log.Info($"[SplitScreen] TEST BUMP {seat}: {__0.collider.name} layer={__0.collider.gameObject.layer} root={__0.collider.transform.root.name} speed={__0.relativeVelocity.magnitude:F1} at ({__0.collider.transform.position.x:F0},{__0.collider.transform.position.z:F0})");
        }
    }
}
