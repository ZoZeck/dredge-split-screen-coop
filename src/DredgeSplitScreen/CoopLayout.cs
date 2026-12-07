using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Раскладка окон в половине экрана — по макету «DREDGE сплит-скрин:
    /// раскладка интерфейса».
    ///
    /// Логика окон не трогается. Группа окна оборачивается в контейнер-обёртку
    /// размером с родителя, и сдвигается обёртка: выезд панелей (SlidePanel),
    /// анимации и привязки внутри работают как в игре.
    ///
    ///   трюм (PlayerSlidePanel)      — справа, ниже на 89 px: верх по центру занят общими часами;
    ///   магазин / склад / рынок      — слева, верх вровень с трюмом;
    ///   реплика, имя, портрет        — внизу слева и под панелями (окно диалога раньше в иерархии);
    ///   окно лова, лоток улова, подсказка — группой в левой колонке рядом с трюмом, масштаб 0,66;
    ///   компас                       — свой, вверху по центру половины;
    ///   время (день, часы, колесо)   — одно на весь экран, по центру над разделителем;
    ///   уведомления сбоку            — у левого края половины, под часами и сообщением о сохранении (на 134 px ниже).
    ///
    /// Сдвиги считаются от размеров половины (виртуальный экран CoopUi.LayoutWidth
    /// и масштаб CoopUi.HalfScale), числа «в пикселях» — пиксели половины при 1080 строк.
    /// </summary>
    internal static class CoopLayout
    {
        private sealed class Wrapped { public RectTransform T; public RectTransform Wrapper; public Transform Parent; public int Sib; }
        private sealed class PosChange { public RectTransform T; public Vector2 Pos; }

        private static readonly List<Wrapped> Wraps = new List<Wrapped>();
        private static readonly List<PosChange> Moves = new List<PosChange>();
        private static readonly List<CanvasGroup> Hidden = new List<CanvasGroup>();
        private static readonly List<KeyValuePair<Transform, int>> Order = new List<KeyValuePair<Transform, int>>();
        private static GameObject _clock;
        public static GameObject SharedClockRoot => _clock;
        private const float NotesDropPx = 134f;   // под часами и под сообщением о сохранении (CoopSaveBanner)

        public static void Apply(RectTransform half, Seat seat)
        {
            if (half == null) return;
            float s = half.localScale.x;
            Vector2 v = half.rect.size;              // виртуальный экран половины
            float hpx = v.y * s;                     // высота половины в пикселях холста

            // трюм: ниже на 89 px
            var inv = Wrap(half, "PlayerSlidePanel", new Vector2(0f, -89f / s));

            // левые панели (рынок, корабельщик, склад): тело с 180 «игровых» -> 177 px от верха
            Wrap(half, "DestinationUI", new Vector2(0f, (v.y / 2f - 360f) - 180f - 44f / s));
            Wrap(half, "UpgradeGridPanel", new Vector2(0f, (v.y / 2f - 360f) - 180f - 44f / s));

            // уведомления сбоку: у левого края своей половины, ниже общих часов (~90 px
            // экрана с колесом) — у P2 левый верхний угол как раз под часами, а сдвиг
            // вправо наезжал на его компас (замечание владельца на макете, 2026-12-06).
            // У P1 так же, чтобы у обоих одинаково.
            Wrap(half, "NotificationHolder", new Vector2(0f, -NotesDropPx / s));

            // окно диалога: реплика внизу слева, имя и портрет над ней
            float dx = 10f / s - (v.x / 2f - 375f);
            var dlg = half.Find("DialogueView");
            var cont = dlg != null ? dlg.Find("Container") : null;
            if (cont != null)
            {
                WrapChild(cont, "DialogueTextContainer", new Vector2(dx, (hpx - 1074f) / s));
                float dyCenter = -((hpx / 2f - 6f) - 540f * s) / s;
                WrapChild(cont, "CharacterNameContainer", new Vector2(dx, dyCenter));
                WrapChild(cont, "CharacterPortraitContainer", new Vector2(dx, dyCenter));
            }
            // портрет и реплика — под панелями
            if (dlg != null && inv != null)
            {
                int target = Mathf.Min(inv.GetSiblingIndex(), IndexOf(half, "DestinationUI", inv.GetSiblingIndex()));
                Order.Add(new KeyValuePair<Transform, int>(dlg, dlg.GetSiblingIndex()));
                dlg.SetSiblingIndex(target);
            }

            // окно лова + лоток улова + обучающая подсказка: одна группа в левой колонке рядом с трюмом.
            // Масштаб 0,66 (ширина окна 720 -> 475 px, левее трюма), центр окна на 390 px от верха.
            const float fishScale = 0.66f;
            var fish = half.Find("CombinedMinigameView") as RectTransform;
            if (fish != null)
                DoWrap(fish, new Vector2(0f, (hpx / 2f - 390f) / s), new Vector2(0f, 0.5f), Mathf.Min(1f, fishScale / s));

            // верхняя панель: компас в центр половины, время прячем (оно общее)
            var top = half.Find("TopPanel");
            if (top != null)
            {
                var compass = top.Find("Compass") as RectTransform;
                if (compass != null)
                {
                    Moves.Add(new PosChange { T = compass, Pos = compass.anchoredPosition });
                    compass.anchoredPosition = new Vector2(0f, compass.anchoredPosition.y);
                }
                foreach (var n in new[] { "Day", "Time", "TimeWheel" })
                {
                    var t = top.Find(n);
                    if (t == null) continue;
                    var cg = t.gameObject.AddComponent<CanvasGroup>();
                    cg.alpha = 0f; cg.blocksRaycasts = false; cg.interactable = false;
                    Hidden.Add(cg);
                }
                if (seat == Seat.P1) MakeSharedClock(top, s);
            }

            WinchCore.Log.Info($"[SplitScreen] layout {seat}: half {v.x:F0}x{v.y:F0} scale {s:F3}, {Wraps.Count} groups wrapped");
        }

        /// <summary>Общие часы: копия дня, времени и колеса P1 на своём холсте, по центру над разделителем.</summary>
        private static void MakeSharedClock(Transform top, float s)
        {
            var srcCanvas = top.GetComponentInParent<Canvas>()?.rootCanvas;
            _clock = new GameObject("CoopSharedClock", typeof(RectTransform));
            var canvas = _clock.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = (srcCanvas != null ? srcCanvas.sortingOrder : 1) + 1;
            var scaler = _clock.AddComponent<CanvasScaler>();
            var srcScaler = srcCanvas != null ? srcCanvas.GetComponent<CanvasScaler>() : null;
            if (srcScaler != null)
            {
                scaler.uiScaleMode = srcScaler.uiScaleMode;
                scaler.referenceResolution = srcScaler.referenceResolution;
                scaler.screenMatchMode = srcScaler.screenMatchMode;
                scaler.matchWidthOrHeight = srcScaler.matchWidthOrHeight;
                scaler.referencePixelsPerUnit = srcScaler.referencePixelsPerUnit;
            }
            var topRt = (RectTransform)top;
            var holder = new GameObject("TopPanel_Shared", typeof(RectTransform));
            var hrt = (RectTransform)holder.transform;
            hrt.SetParent(_clock.transform, false);
            hrt.anchorMin = topRt.anchorMin; hrt.anchorMax = topRt.anchorMax; hrt.pivot = topRt.pivot;
            hrt.sizeDelta = topRt.sizeDelta; hrt.anchoredPosition = topRt.anchoredPosition * s;
            hrt.localScale = new Vector3(s, s, 1f);
            foreach (var n in new[] { "TimeWheel", "Day", "Time" })
            {
                var t = top.Find(n);
                if (t == null) continue;
                var copy = Object.Instantiate(t.gameObject, hrt, false);
                copy.name = n;
                var cg = copy.GetComponent<CanvasGroup>();
                if (cg != null) Object.Destroy(cg);      // копия видна, хотя оригинал спрятан
            }
            Object.DontDestroyOnLoad(_clock);
        }

        private static int IndexOf(Transform half, string name, int fallback)
        {
            for (int i = 0; i < half.childCount; i++)
            {
                var c = half.GetChild(i);
                if (c.name == name || c.name == "CoopOffset_" + name) return i;
            }
            return fallback;
        }

        private static RectTransform Wrap(Transform half, string name, Vector2 delta)
        {
            var t = half.Find(name) as RectTransform;
            if (t == null) return null;
            return DoWrap(t, delta);
        }

        private static void WrapChild(Transform parent, string name, Vector2 delta)
        {
            var t = parent.Find(name) as RectTransform;
            if (t != null) DoWrap(t, delta);
        }

        private static RectTransform DoWrap(RectTransform t, Vector2 delta) => DoWrap(t, delta, new Vector2(0.5f, 0.5f), 1f);

        private static RectTransform DoWrap(RectTransform t, Vector2 delta, Vector2 pivot, float scale)
        {
            var parent = t.parent;
            int sib = t.GetSiblingIndex();
            var go = new GameObject("CoopOffset_" + t.name, typeof(RectTransform));
            var w = (RectTransform)go.transform;
            w.SetParent(parent, false);
            w.anchorMin = Vector2.zero; w.anchorMax = Vector2.one; w.pivot = pivot;
            w.offsetMin = Vector2.zero; w.offsetMax = Vector2.zero;
            w.anchoredPosition = delta;
            w.localScale = new Vector3(scale, scale, 1f);
            w.SetSiblingIndex(sib);
            t.SetParent(w, false);
            Wraps.Add(new Wrapped { T = t, Wrapper = w, Parent = parent, Sib = sib });
            return w;
        }

        /// <param name="immediate">Сразу, а не в конце кадра — для пересчёта раскладки
        /// (CoopUi.RelayoutOnResize): Apply тут же повесит новые CanvasGroup и обёртки.</param>
        public static void Teardown(bool immediate = false)
        {
            void Kill(Object o) { if (o == null) return; if (immediate) Object.DestroyImmediate(o); else Object.Destroy(o); }
            CoopSaveBanner.Teardown();
            Kill(_clock);
            _clock = null;
            foreach (var cg in Hidden) Kill(cg);
            Hidden.Clear();
            foreach (var m in Moves) if (m.T != null) m.T.anchoredPosition = m.Pos;
            Moves.Clear();
            for (int i = Wraps.Count - 1; i >= 0; i--)
            {
                var w = Wraps[i];
                if (w.T != null && w.Parent != null) { w.T.SetParent(w.Parent, false); w.T.SetSiblingIndex(w.Sib); }
                if (w.Wrapper != null) Kill(w.Wrapper.gameObject);
            }
            Wraps.Clear();
            for (int i = Order.Count - 1; i >= 0; i--) if (Order[i].Key != null) Order[i].Key.SetSiblingIndex(Order[i].Value);
            Order.Clear();
        }
    }
}
