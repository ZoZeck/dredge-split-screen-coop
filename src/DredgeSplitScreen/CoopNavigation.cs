using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Gamepad navigation does not jump into the other player's UI.
    ///
    /// Unity's automatic navigation (Selectable.FindSelectable) looks for the nearest
    /// button in the given direction among ALL active buttons in the scene. With both
    /// docked, P1 pressing "right" on a dock button could move the selection frame to P2's
    /// dock button.
    ///
    /// If the button found belongs to the other player, the search is repeated with the same
    /// Unity algorithm, but only among the player's own buttons.
    /// </summary>
    [HarmonyPatch(typeof(Selectable), nameof(Selectable.FindSelectable))]
    internal static class CoopNavigation
    {
        private static void Postfix(Selectable __instance, Vector3 dir, ref Selectable __result)
        {
            if (!CoopBoat.IsActive || __result == null || __instance == null) return;
            var mine = CoopContext.OwnerOf(__instance);
            if (mine == null) return;
            var theirs = CoopContext.OwnerOf(__result);
            if (theirs == null || theirs == mine) return;
            __result = FindOwn(__instance, dir, mine.Value);
        }

        /// <summary>Selectable.FindSelectable (Unity 2021) with a per-player filter.</summary>
        private static Selectable FindOwn(Selectable self, Vector3 dir, Seat seat)
        {
            dir = dir.normalized;
            Vector3 localDir = Quaternion.Inverse(self.transform.rotation) * dir;
            Vector3 pos = self.transform.TransformPoint(PointOnRectEdge(self.transform as RectTransform, localDir));
            float maxScore = Mathf.NegativeInfinity;
            Selectable best = null;
            foreach (var sel in Selectable.allSelectablesArray)
            {
                if (sel == null || sel == self) continue;
                if (!sel.IsInteractable() || sel.navigation.mode == Navigation.Mode.None) continue;
                if (CoopContext.OwnerOf(sel) != seat) continue;
                var selRect = sel.transform as RectTransform;
                Vector3 selCenter = selRect != null ? (Vector3)selRect.rect.center : Vector3.zero;
                Vector3 v = sel.transform.TransformPoint(selCenter) - pos;
                float dot = Vector3.Dot(dir, v);
                if (dot <= 0f) continue;
                float score = dot / v.sqrMagnitude;
                if (score > maxScore) { maxScore = score; best = sel; }
            }
            return best;
        }

        private static Vector3 PointOnRectEdge(RectTransform rect, Vector2 dir)
        {
            if (rect == null) return Vector3.zero;
            if (dir != Vector2.zero) dir /= Mathf.Max(Mathf.Abs(dir.x), Mathf.Abs(dir.y));
            return rect.rect.center + Vector2.Scale(rect.rect.size, dir * 0.5f);
        }
    }
}
