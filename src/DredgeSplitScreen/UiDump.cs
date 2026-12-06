using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using UnityEngine;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Дамп интерфейса в Logs/ui-dump.txt — то, чего не видно в дампе сборки:
    /// живая иерархия Canvas'ов, где висят UIController и прочие синглтоны
    /// интерфейса, настройки масштабирования, эффекты постобработки (Volume)
    /// и камеры URP, полноэкранные картинки, состояние полос умений.
    /// Нужен для этапа 5 — дублирования GameCanvas под второго игрока.
    /// </summary>
    internal static class UiDump
    {
        private static string PathOf(Transform t)
        {
            var parts = new List<string>();
            for (; t != null; t = t.parent) parts.Add(t.name);
            parts.Reverse();
            return string.Join("/", parts.ToArray());
        }

        private static string Comps(GameObject go) =>
            string.Join(", ", go.GetComponents<Component>().Where(c => c != null)
                                .Select(c => c.GetType().Name).Where(n => n != "RectTransform" && n != "Transform").ToArray());

        private static Type FindType(string fullName) =>
            AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(fullName, false)).FirstOrDefault(t => t != null);

        public static void Write(string label, bool full)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"# UI dump — {DateTime.Now:HH:mm:ss} — {label} — screen {Screen.width}x{Screen.height}");
            sb.AppendLine($"action layers: P1={CoopFields.ValueFor("ActionLayer", Seat.P1) ?? "?"} P2={CoopFields.ValueFor("ActionLayer", Seat.P2) ?? "?"}");
            try
            {
                if (full) WriteStructure(sb);
                WriteBars(sb);
                WriteVolumesAndCameras(sb);
                WriteFullscreenGraphics(sb);
            }
            catch (Exception e) { sb.AppendLine("!! dump failed: " + e); }

            string dir = Path.Combine(Application.dataPath, "..", "Logs");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "ui-dump.txt"), sb.ToString() + "\n");
            WinchCore.Log.Info($"[SplitScreen] ui dump written ({label})");
        }

        private static void WriteStructure(StringBuilder sb)
        {
            var ui = CoopSingletons.RawUi;
            sb.AppendLine("\n## UIController");
            sb.AppendLine(ui == null ? "null" : $"{PathOf(ui.transform)}  [{Comps(ui.gameObject)}]");

            sb.AppendLine("\n## GameManager singletons (backing fields that are Components)");
            var gm = GameManager.Instance;
            foreach (var f in typeof(GameManager).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
            {
                object v;
                try { v = f.GetValue(gm); } catch { continue; }
                if (v is Component c && c != null)
                    sb.AppendLine($"  {f.Name,-45} {c.GetType().Name,-28} {PathOf(c.transform)}");
            }

            sb.AppendLine("\n## key UI components");
            foreach (var tn in new[] { "GridManager", "ShortcutResponder", "HarvestMinigameView", "InventoryPanelTab",
                                       "TabbedPanelContainer", "CursorProxy", "TooltipUI", "DockUI", "DredgeDialogueView",
                                       "ControlPromptUI", "SlidePanel", "GridUI", "HarvestPOIHandler", "SpyglassUI",
                                       "AbilityBarUI", "AbilityRadial" })
            {
                var t = typeof(Player).Assembly.GetType(tn);
                if (t == null) { sb.AppendLine($"  {tn}: type not found"); continue; }
                var all = Object.FindObjectsOfType(t, true).OfType<Component>().ToArray();
                sb.AppendLine($"  {tn}: {all.Length}");
                foreach (var c in all.Take(6))
                    sb.AppendLine($"      {(c.gameObject.activeInHierarchy ? "+" : "-")} {PathOf(c.transform)}");
            }

            sb.AppendLine("\n## canvases (root) + scalers");
            foreach (var cv in Object.FindObjectsOfType<Canvas>(true).Where(c => c.isRootCanvas))
            {
                var scaler = cv.GetComponent<UnityEngine.UI.CanvasScaler>();
                sb.AppendLine($"  {PathOf(cv.transform)} mode={cv.renderMode} order={cv.sortingOrder} cam={(cv.worldCamera == null ? "null" : cv.worldCamera.name)} " +
                              (scaler == null ? "" : $"scaler={scaler.uiScaleMode} ref={scaler.referenceResolution} match={scaler.matchWidthOrHeight} screenMatch={scaler.screenMatchMode} scale={cv.scaleFactor:F2}"));
            }

            var root = GameObject.Find("GameCanvases");
            if (root != null)
            {
                sb.AppendLine("\n## GameCanvases tree (depth 3)");
                Tree(sb, root.transform, 0, 3);
            }
        }

        private static void Tree(StringBuilder sb, Transform t, int depth, int max)
        {
            sb.AppendLine($"{new string(' ', depth * 2)}{(t.gameObject.activeSelf ? "+" : "-")} {t.name}  [{Comps(t.gameObject)}]");
            if (depth >= max) return;
            for (int i = 0; i < t.childCount; i++) Tree(sb, t.GetChild(i), depth + 1, max);
        }

        private static void WriteBars(StringBuilder sb)
        {
            sb.AppendLine("\n## ability bars (subtree, + active / - inactive)");
            foreach (var bar in Object.FindObjectsOfType<AbilityBarUI>(true))
            {
                var owner = CoopContext.OwnerOf(bar);
                var data = AccessTools.Field(typeof(AbilityBarUI), "currentAbilityData")?.GetValue(bar) as Object;
                sb.AppendLine($"  bar owner={(owner?.ToString() ?? "none")} path={PathOf(bar.transform)} current={(data == null ? "null" : data.name)}");
                Tree(sb, bar.transform, 2, 5);
            }
        }

        private static void WriteVolumesAndCameras(StringBuilder sb)
        {
            sb.AppendLine("\n## volumes");
            var vt = FindType("UnityEngine.Rendering.Volume");
            if (vt == null) sb.AppendLine("  Volume type not found");
            else
            {
                // Resources.FindObjectsOfTypeAll видит и скрытые объекты — например,
                // эффекты, которые CinemachineVolumeSettings создаёт под камерой.
                foreach (var v in Resources.FindObjectsOfTypeAll(vt).OfType<Component>().Where(x => x.gameObject.scene.IsValid()))
                {
                    object Get(string n) { try { return vt.GetProperty(n)?.GetValue(v) ?? vt.GetField(n)?.GetValue(v); } catch { return "?"; } }
                    var profile = Get("sharedProfile") as Object;
                    bool enabled = v is Behaviour b && b.enabled;
                    sb.AppendLine($"  {(v.gameObject.activeInHierarchy && enabled ? "+" : "-")} {PathOf(v.transform)} layer={v.gameObject.layer} " +
                                  $"global={Get("isGlobal")} weight={Get("weight")} priority={Get("priority")} profile={(profile == null ? "null" : profile.name)} owner={CoopContext.OwnerOf(v)?.ToString() ?? "none"} hide={v.gameObject.hideFlags}");
                }
            }

            sb.AppendLine("\n## cameras (URP data)");
            var ct = FindType("UnityEngine.Rendering.Universal.UniversalAdditionalCameraData");
            foreach (var cam in Camera.allCameras)
            {
                string urp = "";
                var data = ct == null ? null : cam.GetComponent(ct);
                if (data != null)
                {
                    object P(string n) { try { return ct.GetProperty(n)?.GetValue(data); } catch { return "?"; } }
                    var stack = P("cameraStack") as System.Collections.ICollection;
                    urp = $"renderType={P("renderType")} volumeMask=0x{(P("volumeLayerMask") is LayerMask lm ? lm.value : -1):X8} " +
                          $"post={P("renderPostProcessing")} stack={(stack == null ? -1 : stack.Count)} volumeTrigger={(P("volumeTrigger") is Transform tr ? tr.name : "null")}";
                }
                sb.AppendLine($"  {cam.name} rect={cam.rect} depth={cam.depth} mask=0x{cam.cullingMask:X8} {urp}");
            }
        }

        /// <summary>
        /// Кто ссылается на объекты под данными корнями: все поля всех
        /// MonoBehaviour сцены (включая приватные, массивы и списки).
        /// Нужно, чтобы найти, какой код включает общий оверлей.
        /// </summary>
        public static void WriteReferrers(string label, params string[] rootPaths)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"# referrers — {DateTime.Now:HH:mm:ss} — {label}");
            var roots = rootPaths.Select(GameObject.Find).Where(g => g != null).Select(g => g.transform).ToList();
            sb.AppendLine("roots: " + string.Join(", ", roots.Select(r => PathOf(r)).ToArray()));

            bool Under(Object o)
            {
                Transform t = (o as Component)?.transform ?? (o as GameObject)?.transform;
                return t != null && roots.Any(r => t.IsChildOf(r));
            }

            int hits = 0;
            foreach (var mb in Object.FindObjectsOfType<MonoBehaviour>(true))
            {
                if (mb == null || roots.Any(r => mb.transform.IsChildOf(r))) continue;
                for (var t = mb.GetType(); t != null && t != typeof(MonoBehaviour); t = t.BaseType)
                {
                    foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    {
                        object v;
                        try { v = f.GetValue(mb); } catch { continue; }
                        IEnumerable<Object> objs = v is Object one ? new[] { one }
                            : v is System.Collections.IEnumerable en && !(v is string) ? en.OfType<Object>() : Enumerable.Empty<Object>();
                        foreach (var o in objs)
                        {
                            if (o == null || !Under(o)) continue;
                            hits++;
                            Transform tt = (o as Component)?.transform ?? (o as GameObject)?.transform;
                            sb.AppendLine($"  {mb.GetType().Name}.{f.Name} @ {PathOf(mb.transform)} -> {o.GetType().Name} {PathOf(tt)}");
                        }
                    }
                }
            }
            sb.AppendLine($"  total: {hits}");

            string dir = Path.Combine(Application.dataPath, "..", "Logs");
            File.AppendAllText(Path.Combine(dir, "ui-dump.txt"), sb.ToString() + "\n");
            WinchCore.Log.Info($"[SplitScreen] referrers written ({label}, {hits} hits)");
        }

        private static void WriteFullscreenGraphics(StringBuilder sb)
        {
            sb.AppendLine("\n## active graphics wider than 40% of screen");
            int n = 0;
            foreach (var g in Object.FindObjectsOfType<UnityEngine.UI.Graphic>())
            {
                if (!g.isActiveAndEnabled || g.color.a <= 0.01f) continue;
                var rt = g.rectTransform;
                float w = rt.rect.width * rt.lossyScale.x;
                if (w < Screen.width * 0.4f) continue;
                if (n++ >= 40) { sb.AppendLine("  ..."); break; }
                var cv = g.canvas;
                sb.AppendLine($"  {g.GetType().Name,-14} w={w:F0} x={rt.position.x:F0} canvas={(cv == null ? "?" : cv.rootCanvas.name)} owner={CoopContext.OwnerOf(g)?.ToString() ?? "none"} {PathOf(rt)}");
            }
        }
    }
}
