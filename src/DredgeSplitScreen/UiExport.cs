using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Только для тестов: выгрузка интерфейса игры для макета.
    /// Каждый спрайт видимых Image сохраняется в PNG (Logs/uiexport/sprites),
    /// а дерево видимых элементов — в JSON: прямоугольник на экране (px, от
    /// левого верхнего угла), спрайт и способ его растяжения (9-slice),
    /// цвет, текст со шрифтом и размером.
    /// </summary>
    internal static class UiExport
    {
        /// <summary>Подмена вида мини-игры (только в тесте): «minigame FISHING_DIAMOND», «minigame off».</summary>
        public static HarvestMinigameType? ForcedMinigame;

        // На время съёмки мини-игр снаряжение не проверяется.
        [HarmonyLib.HarmonyPatch(typeof(PlayerStats), "GetHasEquipmentForHarvestType")]
        private static class AnyEquipment
        {
            private static void Postfix(ref bool __result) { if (CoopTest.Active && ForcedMinigame != null) __result = true; }
        }

        [HarmonyLib.HarmonyPatch(typeof(HarvestMinigameView), "HasUndamagedEquipment")]
        private static class AnyUndamaged
        {
            private static void Postfix(ref bool __result) { if (CoopTest.Active && ForcedMinigame != null) __result = true; }
        }

        [HarmonyLib.HarmonyPatch(typeof(HarvestMinigameView), "RefreshHarvestTarget")]
        private static class ForceMinigame
        {
            private static void Postfix(HarvestMinigameView __instance)
            {
                if (!CoopTest.Active || ForcedMinigame == null) return;
                var t = HarmonyLib.Traverse.Create(__instance);
                var list = t.Field("minigames").GetValue<List<HarvestMinigame>>();
                if (list == null) return;
                HarvestMinigame chosen = null;
                foreach (var m in list)
                {
                    bool on = HarmonyLib.Traverse.Create(m).Field("harvestMinigameType").GetValue<HarvestMinigameType>() == ForcedMinigame.Value;
                    m.gameObject.SetActive(on);
                    if (on && chosen == null) chosen = m;
                }
                if (chosen == null) { WinchCore.Log.Warn($"[SplitScreen] TEST minigame {ForcedMinigame} not found"); return; }
                t.Field("activeMinigameType").SetValue(ForcedMinigame.Value);
                t.Field("activeMinigame").SetValue(chosen);
                chosen.PrepareGame(t.Field("difficultyConfig").GetValue<HarvestDifficultyConfigData>());
                WinchCore.Log.Info($"[SplitScreen] TEST minigame forced {ForcedMinigame} -> {chosen.GetType().Name}");
            }
        }

        private static string Dir => Path.Combine(Application.dataPath, "..", "Logs", "uiexport");
        private static readonly HashSet<string> Saved = new HashSet<string>();
        private static readonly Vector3[] Corners = new Vector3[4];

        public static void Run(string tag)
        {
            Directory.CreateDirectory(Path.Combine(Dir, "sprites"));
            var nodes = new List<object>();
            int images = 0, texts = 0;
            foreach (var cv in Object.FindObjectsOfType<Canvas>().OrderBy(c => c.sortingOrder))
            {
                if (!cv.isRootCanvas || !cv.isActiveAndEnabled || cv.renderMode == RenderMode.WorldSpace) continue;
                Walk(cv.transform, cv.transform.name, nodes, ref images, ref texts, 1f);
            }
            var json = JsonConvert.SerializeObject(new Dictionary<string, object> { ["screen"] = new[] { Screen.width, Screen.height }, ["nodes"] = nodes }, Formatting.Indented);
            File.WriteAllText(Path.Combine(Dir, tag + ".json"), json);
            WinchCore.Log.Info($"[SplitScreen] TEST uiexport {tag}: {nodes.Count} nodes, {images} images, {texts} texts, {Saved.Count} sprites total");
        }

        private static void Walk(Transform t, string path, List<object> nodes, ref int images, ref int texts, float alpha)
        {
            if (!t.gameObject.activeInHierarchy) return;
            var cg = t.GetComponent<CanvasGroup>();
            if (cg != null) alpha *= cg.alpha;
            if (alpha < 0.02f) return;
            var mask2d = t.GetComponent<RectMask2D>() != null || t.GetComponent<Mask>() != null;

            if (t is RectTransform rt)
            {
                rt.GetWorldCorners(Corners);
                // углы с учётом поворота: у повёрнутых на 90° элементов (удочка в трюме)
                // Corners[2] левее/ниже Corners[0] — размер выходил отрицательным
                float x0 = Mathf.Min(Corners[0].x, Corners[2].x), x1 = Mathf.Max(Corners[0].x, Corners[2].x);
                float y0 = Mathf.Min(Corners[0].y, Corners[2].y), y1 = Mathf.Max(Corners[0].y, Corners[2].y);
                float x = x0, y = Screen.height - y1;
                float w = x1 - x0, h = y1 - y0;
                bool onScreen = w > 0.5f && h > 0.5f && x < Screen.width && y < Screen.height && x + w > 0 && y + h > 0;

                var img = t.GetComponent<Image>();
                var tmp = t.GetComponent<TextMeshProUGUI>();
                var raw = t.GetComponent<RawImage>();
                bool hasImg = img != null && img.enabled && img.color.a > 0.01f;
                bool hasRaw = raw != null && raw.enabled && raw.texture != null && raw.color.a > 0.01f;
                if (onScreen && (hasImg || hasRaw || (tmp != null && tmp.enabled && !string.IsNullOrWhiteSpace(tmp.text))))
                {
                    var n = new Dictionary<string, object>
                    {
                        ["path"] = path,
                        ["x"] = Mathf.Round(x * 10) / 10, ["y"] = Mathf.Round(y * 10) / 10,
                        ["w"] = Mathf.Round(w * 10) / 10, ["h"] = Mathf.Round(h * 10) / 10,
                        ["alpha"] = Math.Round(alpha, 3),
                        ["scale"] = Math.Round(t.lossyScale.x, 4),
                        ["rot"] = Math.Round(t.eulerAngles.z, 2),
                        ["cx"] = Math.Round((Corners[0].x + Corners[2].x) * 0.5f, 1),
                        ["cy"] = Math.Round(Screen.height - (Corners[0].y + Corners[2].y) * 0.5f, 1),
                        ["rw"] = Math.Round(rt.rect.width * Mathf.Abs(t.lossyScale.x), 1),
                        ["rh"] = Math.Round(rt.rect.height * Mathf.Abs(t.lossyScale.y), 1),
                    };
                    if (mask2d) n["mask"] = true;
                    if (hasRaw)
                    {
                        n["raw"] = new Dictionary<string, object> { ["texture"] = SaveTexture(raw.texture), ["color"] = ColorHex(raw.color),
                            ["uv"] = new[] { raw.uvRect.x, raw.uvRect.y, raw.uvRect.width, raw.uvRect.height } };
                        images++;
                    }
                    if (hasImg && img.sprite == null)
                    {
                        n["image"] = new Dictionary<string, object> { ["sprite"] = null, ["type"] = "Solid", ["color"] = ColorHex(img.color) };
                        images++;
                    }
                    else if (hasImg)
                    {
                        var s = img.sprite;
                        string file = SaveSprite(s);
                        n["image"] = new Dictionary<string, object>
                        {
                            ["sprite"] = file,
                            ["type"] = img.type.ToString(),
                            ["border"] = new[] { s.border.x, s.border.y, s.border.z, s.border.w }, // left, bottom, right, top
                            ["ppu"] = s.pixelsPerUnit,
                            ["ppuMul"] = img.pixelsPerUnitMultiplier,
                            ["refPpu"] = img.canvas != null ? img.canvas.referencePixelsPerUnit : 100f,
                            ["color"] = ColorHex(img.color),
                            ["fill"] = img.type == Image.Type.Filled ? (object)Math.Round(img.fillAmount, 3) : null,
                            ["fillMethod"] = img.type == Image.Type.Filled ? img.fillMethod.ToString() : null,
                            ["preserveAspect"] = img.preserveAspect,
                            ["size"] = new[] { s.rect.width, s.rect.height },
                        };
                        // спрайты атласа обрезаны по содержимому — смещение обрезки
                        try { ((Dictionary<string, object>)n["image"])["offset"] = new[] { s.textureRectOffset.x, s.textureRectOffset.y }; } catch { }
                        images++;
                    }
                    if (tmp != null && tmp.enabled && !string.IsNullOrWhiteSpace(tmp.text))
                    {
                        n["text"] = new Dictionary<string, object>
                        {
                            ["value"] = tmp.GetParsedText(),
                            ["rich"] = tmp.text,
                            ["font"] = tmp.font != null ? tmp.font.name : null,
                            ["fontFile"] = tmp.font != null && tmp.font.sourceFontFile != null ? tmp.font.sourceFontFile.name : null,
                            ["size"] = Math.Round(tmp.fontSize * t.lossyScale.x, 2),
                            ["color"] = ColorHex(tmp.color),
                            ["align"] = tmp.alignment.ToString(),
                            ["style"] = tmp.fontStyle.ToString(),
                            ["spacing"] = tmp.characterSpacing,
                            ["lineSpacing"] = tmp.lineSpacing,
                            ["upper"] = (tmp.fontStyle & FontStyles.UpperCase) != 0,
                        };
                        texts++;
                    }
                    nodes.Add(n);
                }
            }
            for (int i = 0; i < t.childCount; i++)
            {
                var ch = t.GetChild(i);
                Walk(ch, path + "/" + ch.name, nodes, ref images, ref texts, alpha);
            }
        }

        private static string ColorHex(Color c) => "#" + ColorUtility.ToHtmlStringRGBA(c);

        private static string SaveSprite(Sprite s)
        {
            string tex = s.texture != null ? s.texture.name : "notex";
            string name = San(s.name) + "__" + San(tex) + "_" + (int)s.textureRect.x + "_" + (int)s.textureRect.y + ".png";
            if (Saved.Contains(name)) return name;
            Saved.Add(name);
            try
            {
                var r = s.textureRect;
                var full = Readable(s.texture);
                var px = full.GetPixels((int)r.x, (int)r.y, Mathf.Max(1, (int)r.width), Mathf.Max(1, (int)r.height));
                var crop = new Texture2D(Mathf.Max(1, (int)r.width), Mathf.Max(1, (int)r.height), TextureFormat.RGBA32, false);
                crop.SetPixels(px); crop.Apply();
                File.WriteAllBytes(Path.Combine(Dir, "sprites", name), crop.EncodeToPNG());
                Object.Destroy(crop); Object.Destroy(full);
            }
            catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] uiexport: sprite {s.name}: {e.Message}"); }
            return name;
        }

        private static string SaveTexture(Texture tex)
        {
            string name = "tex__" + San(tex.name) + "_" + tex.GetInstanceID() + ".png";
            if (Saved.Contains(name)) return name;
            Saved.Add(name);
            try { var full = Readable(tex); File.WriteAllBytes(Path.Combine(Dir, "sprites", name), full.EncodeToPNG()); Object.Destroy(full); }
            catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] uiexport: texture {tex.name}: {e.Message}"); }
            return name;
        }

        private static Texture2D Readable(Texture tex)
        {
            var rt = RenderTexture.GetTemporary(tex.width, tex.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            Graphics.Blit(tex, rt);
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var t = new Texture2D(tex.width, tex.height, TextureFormat.RGBA32, false);
            t.ReadPixels(new Rect(0, 0, tex.width, tex.height), 0, 0);
            t.Apply();
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            return t;
        }

        private static string San(string s)
        {
            if (string.IsNullOrEmpty(s)) return "x";
            var chars = s.Select(c => char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_').ToArray();
            var r = new string(chars);
            return r.Length > 60 ? r.Substring(0, 60) : r;
        }
    }
}
