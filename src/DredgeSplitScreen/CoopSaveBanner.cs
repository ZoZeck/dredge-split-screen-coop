using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace DredgeSplitScreen
{
    /// <summary>
    /// One shared message under the shared clock (project owner's decision, 2026-12-07):
    ///   • only one boat at a dock — "To save, both players must
    ///     dock" (game icon: a diamond with "!") until the second docks or the
    ///     first undocks;
    ///   • the game saved — "Game saved" (icon: boats) for 3 seconds;
    ///   • otherwise (both at sea — most of the game) — nothing.
    /// Only in a co-op save and while co-op is on.
    /// </summary>
    internal static class CoopSaveBanner
    {
        private const float SavedSeconds = 3f;
        private static readonly Color Cream = new Color(0.886f, 0.839f, 0.745f);
        private static readonly Color Green = new Color(0.455f, 0.824f, 0.478f);

        private static GameObject _root;
        private static Image _bar, _iconA, _iconB;
        private static TMP_Text _text;
        private static float _savedUntil = -1f;
        private static bool _hooked;
        public static string Shown { get; private set; } = "";

        public static void Tick()
        {
            if (!_hooked) { CoopSaveRules.Saved += () => _savedUntil = Time.unscaledTime + SavedSeconds; _hooked = true; }
            var p1 = CoopBoat.Primary; var p2 = CoopBoat.Secondary;
            string want = "";
            if (CoopSaves.IsCoop && CoopBoat.IsActive && p1 != null && p2 != null)
            {
                if (Time.unscaledTime < _savedUntil) want = "saved";
                else if (p1.IsDocked != p2.IsDocked) want = "dock";
            }
            if (want == Shown) return;
            Shown = want;
            if (want.Length == 0) { if (_root != null) _root.SetActive(false); return; }
            if (!Ensure()) return;
            bool saved = want == "saved";
            _text.text = CoopMenu.Text(saved ? CoopTexts.BannerSaved : CoopTexts.BannerDock);
            // The clock's font follows the game language (CJK fonts differ) — take it every time.
            var sample = CoopLayout.SharedClockRoot != null ? CoopLayout.SharedClockRoot.GetComponentsInChildren<TMP_Text>(true).FirstOrDefault(t => t != _text) : null;
            if (sample != null && sample.font != _text.font) { _text.font = sample.font; _text.fontSharedMaterial = sample.fontSharedMaterial; }
            _bar.color = saved ? Green : Cream;
            _iconA.sprite = Sprite(saved ? "ShipIcon" : "AlertIcon");
            _iconB.sprite = Sprite("ShipIcon");
            _iconB.gameObject.SetActive(saved);
            Layout(saved);
            _root.SetActive(true);
        }

        private static Sprite Sprite(string name) =>
            Resources.FindObjectsOfTypeAll<Sprite>().FirstOrDefault(s => s.name == name);

        private static bool Ensure()
        {
            if (_root != null) return true;
            var clock = CoopLayout.SharedClockRoot;
            if (clock == null) return false;
            _root = new GameObject("CoopSaveBanner", typeof(RectTransform), typeof(Image));
            var rt = (RectTransform)_root.transform;
            rt.SetParent(clock.transform, false);
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.anchoredPosition = new Vector2(0f, -90f);
            _root.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.88f);

            _bar = NewImage("Bar", rt);
            var brt = _bar.rectTransform;
            brt.anchorMin = new Vector2(0f, 0f); brt.anchorMax = new Vector2(1f, 0f); brt.pivot = new Vector2(0.5f, 0f);
            brt.sizeDelta = new Vector2(0f, 3f); brt.anchoredPosition = Vector2.zero;

            _iconA = NewImage("IconA", rt); _iconA.preserveAspect = true;
            _iconB = NewImage("IconB", rt); _iconB.preserveAspect = true;

            var tgo = new GameObject("Text", typeof(RectTransform));
            tgo.transform.SetParent(rt, false);
            _text = tgo.AddComponent<TextMeshProUGUI>();
            var sample = clock.GetComponentsInChildren<TMP_Text>(true).FirstOrDefault();
            if (sample != null) { _text.font = sample.font; _text.fontSharedMaterial = sample.fontSharedMaterial; }
            _text.fontSize = 22f;
            _text.color = Color.white;
            _text.alignment = TextAlignmentOptions.MidlineLeft;
            _text.enableWordWrapping = false;
            return true;
        }

        private static Image NewImage(string name, RectTransform parent)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image));
            go.transform.SetParent(parent, false);
            var img = go.GetComponent<Image>();
            img.raycastTarget = false;
            return img;
        }

        private static void Layout(bool saved)
        {
            const float h = 34f, pad = 12f, gap = 6f;
            float iw = saved ? 30f : 26f, ih = saved ? 18f : 26f;
            float x = pad;
            void Place(Image img)
            {
                var r = img.rectTransform;
                r.anchorMin = r.anchorMax = new Vector2(0f, 0.5f); r.pivot = new Vector2(0f, 0.5f);
                r.sizeDelta = new Vector2(iw, ih); r.anchoredPosition = new Vector2(x, 1.5f);
                x += iw + gap;
            }
            Place(_iconA);
            if (saved) Place(_iconB);
            x += 2f;
            _text.ForceMeshUpdate();
            float tw = _text.preferredWidth;
            var trt = _text.rectTransform;
            trt.anchorMin = trt.anchorMax = new Vector2(0f, 0.5f); trt.pivot = new Vector2(0f, 0.5f);
            trt.sizeDelta = new Vector2(tw, h); trt.anchoredPosition = new Vector2(x, 1.5f);
            ((RectTransform)_root.transform).sizeDelta = new Vector2(x + tw + pad + 4f, h);
        }

        public static void Teardown()
        {
            if (_root != null) Object.Destroy(_root);
            _root = null; Shown = "";
        }
    }
}
