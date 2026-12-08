using System;
using System.IO;
using System.Linq;
using System.Text;
using Cinemachine;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Recon for stage 2: writes the structure of the boat and everything camera-related to a file.
    /// This can't be seen statically; it needs a live loaded save.
    /// </summary>
    internal static class SceneDump
    {
        private const int MaxDepth = 6;

        public static string OutputPath =>
            Path.Combine(Path.Combine(Paths.GameRootPath, "Logs"), "scene-dump.txt");

        public static void Dump(string reason)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"# DREDGE scene dump — {DateTime.Now:yyyy-MM-dd HH:mm:ss} — trigger: {reason}");
            sb.AppendLine();

            try { DumpPlayer(sb); } catch (Exception e) { sb.AppendLine($"!! player: {e}"); }
            try { DumpCameras(sb); } catch (Exception e) { sb.AppendLine($"!! cameras: {e}"); }
            try { DumpCinemachine(sb); } catch (Exception e) { sb.AppendLine($"!! cinemachine: {e}"); }
            try { DumpCanvases(sb); } catch (Exception e) { sb.AppendLine($"!! canvases: {e}"); }

            try
            {
                File.WriteAllText(OutputPath, sb.ToString());
                WinchCore.Log.Info($"[SplitScreen] scene dump written: {OutputPath}");
            }
            catch (Exception e)
            {
                WinchCore.Log.Error($"[SplitScreen] scene dump failed to write: {e}");
            }
        }

        // ---------- boat ----------

        private static void DumpPlayer(StringBuilder sb)
        {
            sb.AppendLine("## PLAYER");
            var player = GameManager.Instance?.Player;
            if (player == null) { sb.AppendLine("GameManager.Player == null"); sb.AppendLine(); return; }

            var root = player.transform.root;
            sb.AppendLine($"GameManager.Player  : \"{player.name}\"");
            sb.AppendLine($"path                : {PathOf(player.transform)}");
            sb.AppendLine($"root                : \"{root.name}\" (is player root: {root == player.transform})");
            sb.AppendLine($"scene               : {player.gameObject.scene.name}");
            sb.AppendLine($"layer               : {LayerMask.LayerToName(player.gameObject.layer)} ({player.gameObject.layer})");
            sb.AppendLine($"position            : {player.transform.position}");

            var controller = player.Controller;
            if (controller != null)
            {
                sb.AppendLine($"controller          : \"{controller.name}\" path={PathOf(controller.transform)}");
                var rb = controller.GetComponent<Rigidbody>();
                sb.AppendLine($"rigidbody           : {(rb == null ? "null" : $"on \"{rb.name}\", mass={rb.mass}, drag={rb.drag}, kinematic={rb.isKinematic}")}");
            }

            sb.AppendLine();
            sb.AppendLine("### hierarchy from player root");
            DumpTransform(sb, root, 0);
            sb.AppendLine();
        }

        // ---------- cameras ----------

        private static void DumpCameras(StringBuilder sb)
        {
            sb.AppendLine("## CAMERAS");
            sb.AppendLine($"Camera.main         : {(Camera.main == null ? "null" : $"\"{Camera.main.name}\" path={PathOf(Camera.main.transform)}")}");
            sb.AppendLine($"Camera.allCamerasCount: {Camera.allCamerasCount}");
            sb.AppendLine();

            foreach (var cam in SceneObjects<Camera>())
            {
                sb.AppendLine($"- \"{cam.name}\"  path={PathOf(cam.transform)}");
                sb.AppendLine($"    activeInHierarchy={cam.gameObject.activeInHierarchy} enabled={cam.enabled} tag={cam.tag}");
                sb.AppendLine($"    depth={cam.depth} rect={cam.rect} targetTexture={(cam.targetTexture == null ? "null" : cam.targetTexture.name)}");
                sb.AppendLine($"    clearFlags={cam.clearFlags} cullingMask=0x{cam.cullingMask:X8} fov={cam.fieldOfView} orthographic={cam.orthographic}");
                sb.AppendLine($"    components: {ComponentNames(cam.gameObject)}");
            }
            sb.AppendLine();
        }

        private static void DumpCinemachine(StringBuilder sb)
        {
            sb.AppendLine("## CINEMACHINE");

            foreach (var brain in SceneObjects<CinemachineBrain>())
            {
                sb.AppendLine($"- Brain on \"{brain.name}\" path={PathOf(brain.transform)} enabled={brain.enabled}");
                sb.AppendLine($"    activeVirtualCamera={(brain.ActiveVirtualCamera == null ? "null" : brain.ActiveVirtualCamera.Name)}");
            }

            var pc = GameManager.Instance?.PlayerCamera;
            sb.AppendLine($"GameManager.PlayerCamera: {(pc == null ? "null" : $"\"{pc.name}\" path={PathOf(pc.transform)}")}");

            foreach (var vcam in SceneObjects<CinemachineVirtualCameraBase>())
            {
                sb.AppendLine($"- vcam \"{vcam.name}\" ({vcam.GetType().Name}) path={PathOf(vcam.transform)}");
                sb.AppendLine($"    enabled={vcam.enabled} priority={vcam.Priority} " +
                              $"follow={(vcam.Follow == null ? "null" : vcam.Follow.name)} " +
                              $"lookAt={(vcam.LookAt == null ? "null" : vcam.LookAt.name)}");
                sb.AppendLine($"    components: {ComponentNames(vcam.gameObject)}");
            }
            sb.AppendLine();
        }

        private static void DumpCanvases(StringBuilder sb)
        {
            sb.AppendLine("## CANVASES");
            foreach (var c in SceneObjects<Canvas>())
            {
                if (!c.isRootCanvas) continue;
                sb.AppendLine($"- \"{c.name}\" path={PathOf(c.transform)} renderMode={c.renderMode} " +
                              $"sortingOrder={c.sortingOrder} worldCamera={(c.worldCamera == null ? "null" : c.worldCamera.name)} " +
                              $"active={c.gameObject.activeInHierarchy}");
            }
            sb.AppendLine();
        }

        // ---------- utilities ----------

        private static System.Collections.Generic.IEnumerable<T> SceneObjects<T>() where T : Component
            => Resources.FindObjectsOfTypeAll<T>()
                        .Where(o => o != null && o.gameObject.scene.IsValid())
                        .OrderBy(o => o.name);

        private static void DumpTransform(StringBuilder sb, Transform t, int depth)
        {
            string indent = new string(' ', depth * 2);
            sb.AppendLine($"{indent}- \"{t.name}\" [{ComponentNames(t.gameObject)}]" +
                          (t.gameObject.activeSelf ? "" : "  (inactive)"));
            if (depth >= MaxDepth)
            {
                if (t.childCount > 0) sb.AppendLine($"{indent}  ... {t.childCount} children elided");
                return;
            }
            for (int i = 0; i < t.childCount; i++) DumpTransform(sb, t.GetChild(i), depth + 1);
        }

        private static string ComponentNames(GameObject go)
        {
            var comps = go.GetComponents<Component>()
                          .Where(c => c != null)
                          .Select(c => c.GetType().Name)
                          .Where(n => n != "Transform");
            return string.Join(", ", comps.ToArray());
        }

        private static string PathOf(Transform t)
        {
            var sb = new StringBuilder(t.name);
            var p = t.parent;
            while (p != null) { sb.Insert(0, p.name + "/"); p = p.parent; }
            return sb.ToString();
        }
    }
}
