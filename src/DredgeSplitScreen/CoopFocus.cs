using System;
using UnityEngine;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Button selection frame (the corners, UIFocusObject) — one per player.
    ///
    /// The game has a single frame on the "Canvas" canvas; buttons (UISelectable.OnSelect /
    /// OnSubmit / OnDeselect…) move the one stored in
    /// GameManager.UIFocusObject. Two players at different docks pulled it
    /// back and forth, and button tooltips (TooltipUI.get_Cursor) attached to it too.
    ///
    /// P2 has its own copy of the frame, and the GameManager.UIFocusObject field is
    /// swapped per seat (CoopFields): P2's buttons act as P2 (their EventSystem
    /// runs as P2) and move P2's frame. The frame size within a half is
    /// corrected in CoopUiScale (from the target's screen corners) — for any copy.
    /// </summary>
    internal static class CoopFocus
    {
        public static UIFocusObject P1 { get; private set; }
        public static UIFocusObject P2 { get; private set; }

        public static void Setup()
        {
            try
            {
                P1 = GameManager.Instance != null ? GameManager.Instance.UIFocusObject : null;
                if (P1 == null) P1 = Object.FindObjectOfType<UIFocusObject>();
                if (P1 == null) { WinchCore.Log.Warn("[SplitScreen] focus: no UIFocusObject"); return; }

                var copy = Object.Instantiate(P1.gameObject, P1.transform.parent, false);
                copy.SetActive(false);                // woken up below, as P2
                copy.name = P1.gameObject.name + "_P2";
                P2 = copy.GetComponent<UIFocusObject>();

                CoopContext.SetOwner(P1, Seat.P1);
                CoopContext.AddRoot(P1.transform, Seat.P1);
                CoopContext.SetOwner(P2, Seat.P2);
                CoopContext.AddRoot(copy.transform, Seat.P2);

                CoopFields.AddField<GameManager, UIFocusObject>("UIFocusObject",
                    () => GameManager.Instance, "<UIFocusObject>k__BackingField", () => P2);

                using (CoopContext.As(Seat.P2))
                    copy.SetActive(true);
                WinchCore.Log.Info($"[SplitScreen] focus: P2 frame \"{copy.name}\"");
            }
            catch (Exception e) { WinchCore.Log.Error($"[SplitScreen] focus setup failed: {e}"); }
        }

        public static void Teardown()
        {
            if (P2 != null) Object.Destroy(P2.gameObject);
            P1 = null; P2 = null;
        }
    }
}
