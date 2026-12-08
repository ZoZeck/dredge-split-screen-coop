using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Window layout in a half of the screen — per the "DREDGE split screen:
    /// UI layout" mockup.
    ///
    /// Window logic is untouched. A window's group is put into a wrapper container
    /// the size of its parent, and the wrapper is shifted: panel slide-ins (SlidePanel),
    /// animations and anchors inside work as in the game.
    ///
    ///   hold (PlayerSlidePanel)       — right, 89 px lower: the top centre is taken by the shared clock;
    ///   shop / storage / market       — left, top level with the hold;
    ///   dialogue line, name, portrait — bottom left and under the panels (the dialogue window is earlier in the hierarchy);
    ///   fishing window, catch tray, tooltip — as a group in the left column next to the hold, scale 0.66;
    ///   compass                       — its own, at the top centre of the half;
    ///   time (day, clock, wheel)      — one for the whole screen, centred above the divider;
    ///   side notifications            — at the left edge of the half, under the clock and the save message (134 px lower).
    ///
    /// Offsets are computed from the half's size (virtual screen CoopUi.LayoutWidth
    /// and scale CoopUi.HalfScale); "pixel" numbers are half pixels at 1080 lines.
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
        private const float NotesDropPx = 134f;   // under the clock and under the save message (CoopSaveBanner)

        public static void Apply(RectTransform half, Seat seat)
        {
            if (half == null) return;
            float s = half.localScale.x;
            Vector2 v = half.rect.size;              // the half's virtual screen
            float hpx = v.y * s;                     // half height in canvas pixels

            var inv = Wrap(half, "PlayerSlidePanel", new Vector2(0f, -89f / s));

            // left panels (market, shipwright, storage): body from 180 "game" -> 177 px from the top
            Wrap(half, "DestinationUI", new Vector2(0f, (v.y / 2f - 360f) - 180f - 44f / s));
            Wrap(half, "UpgradeGridPanel", new Vector2(0f, (v.y / 2f - 360f) - 180f - 44f / s));

            // side notifications: at the left edge of their own half, below the shared clock (~90 px
            // of screen with the wheel) — for P2 the top-left corner is right under the clock, and shifting
            // right ran into P2's compass (reported by the project owner on the mockup, 2026-12-06).
            // Same for P1, so both look alike.
            Wrap(half, "NotificationHolder", new Vector2(0f, -NotesDropPx / s));

            // dialogue window: the line at the bottom left, name and portrait above it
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
            // portrait and line — under the panels
            if (dlg != null && inv != null)
            {
                int target = Mathf.Min(inv.GetSiblingIndex(), IndexOf(half, "DestinationUI", inv.GetSiblingIndex()));
                Order.Add(new KeyValuePair<Transform, int>(dlg, dlg.GetSiblingIndex()));
                dlg.SetSiblingIndex(target);
            }

            // fishing window + catch tray + tutorial tooltip: one group in the left column next to the hold.
            // Scale 0.66 (window width 720 -> 475 px, left of the hold), window centre 390 px from the top.
            const float fishScale = 0.66f;
            var fish = half.Find("CombinedMinigameView") as RectTransform;
            if (fish != null)
                DoWrap(fish, new Vector2(0f, (hpx / 2f - 390f) / s), new Vector2(0f, 0.5f), Mathf.Min(1f, fishScale / s));

            // top panel: compass to the centre of the half, time hidden (it's shared)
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

        /// <summary>Shared clock: a copy of P1's day, time and wheel on its own canvas, centred above the divider.</summary>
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
                if (cg != null) Object.Destroy(cg);      // the copy is visible even though the original is hidden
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

        /// <param name="immediate">Right away, not at the end of the frame — for re-laying out
        /// (CoopUi.RelayoutOnResize): Apply will immediately add new CanvasGroups and wrappers.</param>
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
