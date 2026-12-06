using System;
using UnityEngine;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Рамка выбора кнопки (уголки, UIFocusObject) — своя у каждого игрока.
    ///
    /// В игре одна рамка на холсте «Canvas»; кнопки (UISelectable.OnSelect /
    /// OnSubmit / OnDeselect…) двигают ту, что записана в
    /// GameManager.UIFocusObject. Два игрока на разных причалах перетягивали её
    /// друг у друга, а подсказки кнопок (TooltipUI.get_Cursor) цеплялись к ней же.
    ///
    /// У P2 своя копия рамки, а поле GameManager.UIFocusObject подменяется по
    /// местам (CoopFields): кнопки P2 работают от имени P2 (их EventSystem
    /// выполняется от его имени) и двигают его рамку. Размер рамки в половине
    /// поправлен в CoopUiScale (по экранным углам цели) — для любой копии.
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
                copy.SetActive(false);                // проснётся ниже, от имени P2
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
