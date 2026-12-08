using System;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Control prompts in the bottom right ("Undock (B)", "Leave (B)") are per
    /// player.
    ///
    /// The panel (Canvas/ControlPromptPanel, ControlPromptUI) is one per screen and
    /// shows the actions of the active input set. In the bottom-right corner it sat
    /// in P2's half while showing P1's prompts. So:
    ///   * P1's panel moves into P1's "half" (same trick as GameCanvas:
    ///     a virtual screen CoopUi.LayoutWidth wide, scaled down to a half);
    ///   * P2 gets a copy of the panel in their half, woken up on behalf of P2 — it reads
    ///     P2's active set and draws P2's gamepad icons;
    ///   * an action set change (DredgeInputManager.OnPlayerActionSetChanged —
    ///     a plain delegate field, bypassing the event bus) reaches a panel only if
    ///     the set belongs to its player, and is handled on that player's behalf.
    /// </summary>
    internal static class CoopPrompts
    {
        public static GameObject P1Panel { get; private set; }
        public static GameObject P2Panel { get; private set; }

        private static Transform _origParent;
        private static int _origSibling;
        private static RectTransform _halfP1, _halfP2;

        public static void Setup()
        {
            var ui = Object.FindObjectsOfType<ControlPromptUI>(true)
                .FirstOrDefault(c => c != null && c.gameObject.name == "ControlPromptPanel"
                                     && (CoopUi.P1Canvas == null || !c.transform.IsChildOf(CoopUi.P1Canvas.transform))
                                     && (CoopUi.P2Canvas == null || !c.transform.IsChildOf(CoopUi.P2Canvas.transform)));
            if (ui == null) { WinchCore.Log.Warn("[SplitScreen] prompts: ControlPromptPanel not found"); return; }

            // "Action set changed" is a per-player flag: otherwise
            // P2's flag swallowed P1's pass and broadcast P1's set.
            CoopFields.AddSlot("Input._isDirty",
                () => GameManager.Instance.Input == null ? (object)false : InputP2Pass.Dirty(GameManager.Instance.Input),
                v => { if (GameManager.Instance.Input != null && v is bool b) InputP2Pass.Dirty(GameManager.Instance.Input) = b; },
                () => true);

            P1Panel = ui.gameObject;
            _origParent = P1Panel.transform.parent;
            _origSibling = P1Panel.transform.GetSiblingIndex();
            var parentRt = _origParent as RectTransform;
            if (parentRt == null) { WinchCore.Log.Warn("[SplitScreen] prompts: panel parent is not a RectTransform"); P1Panel = null; return; }

            _halfP1 = MakeHalf(parentRt, Seat.P1);
            _halfP2 = MakeHalf(parentRt, Seat.P2);
            P1Panel.transform.SetParent(_halfP1, false);
            CoopContext.SetOwner(ui, Seat.P1);
            CoopContext.AddRoot(_halfP1, Seat.P1);

            var holder = new GameObject("CoopPromptHolder");
            holder.SetActive(false);
            P2Panel = Object.Instantiate(P1Panel, holder.transform, false);
            P2Panel.name = "ControlPromptPanel_P2";
            // The copy inherited the prompt rows as objects, but the
            // controlPrompts list isn't serialized — the copy won't remove them itself
            // (P1's "Undock" showed up for P2). Clear the container before waking it.
            var p2ui = P2Panel.GetComponent<ControlPromptUI>();
            if (p2ui != null && AccessTools.Field(typeof(ControlPromptUI), "controlPromptEntryContainer")?.GetValue(p2ui) is GameObject cont)
                foreach (Transform child in cont.transform) Object.Destroy(child.gameObject);
            CoopContext.AddRoot(P2Panel.transform, Seat.P2);
            CoopContext.AddRoot(_halfP2, Seat.P2);
            using (CoopContext.As(Seat.P2))
                P2Panel.transform.SetParent(_halfP2, false);
            Object.Destroy(holder);

            WinchCore.Log.Info($"[SplitScreen] prompts: control prompt panel split (parent \"{_origParent.name}\")");
        }

        public static void Teardown()
        {
            if (P1Panel != null && _origParent != null)
            {
                P1Panel.transform.SetParent(_origParent, false);
                P1Panel.transform.SetSiblingIndex(_origSibling);
            }
            if (P2Panel != null) Object.Destroy(P2Panel);
            if (_halfP1 != null) Object.Destroy(_halfP1.gameObject);
            if (_halfP2 != null) Object.Destroy(_halfP2.gameObject);
            P1Panel = null; P2Panel = null; _origParent = null; _halfP1 = null; _halfP2 = null;
        }

        private static RectTransform MakeHalf(RectTransform parent, Seat seat)
        {
            var go = new GameObject("CoopPromptHalf_" + seat, typeof(RectTransform));
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            SizeHalf(rt, parent, seat);
            return rt;
        }

        /// <summary>Window size changed — re-layout the prompt panel halves for the new size.</summary>
        public static void Resize()
        {
            if (!(_origParent is RectTransform parent)) return;
            if (_halfP1 != null) SizeHalf(_halfP1, parent, Seat.P1);
            if (_halfP2 != null) SizeHalf(_halfP2, parent, Seat.P2);
        }

        private static void SizeHalf(RectTransform rt, RectTransform parent, Seat seat)
        {
            var r = parent.rect;
            float halfW = r.width * 0.5f;
            float scale = Mathf.Min(1f, halfW / CoopUi.LayoutWidth);
            rt.anchorMin = rt.anchorMax = new Vector2(seat == Seat.P1 ? 0.25f : 0.75f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(halfW / scale, r.height / scale);
            rt.anchoredPosition = Vector2.zero;
            rt.localScale = new Vector3(scale, scale, 1f);
        }

        private static Seat? SeatOfSet(DredgePlayerActionSet set)
        {
            if (set == null) return null;
            foreach (var seat in new[] { Seat.P1, Seat.P2 })
                if (CoopFields.ValueFor("ActionSets", seat) is DredgePlayerActionSet[] sets && Array.IndexOf(sets, set) >= 0)
                    return seat;
            return null;
        }

        [HarmonyPatch(typeof(ControlPromptUI), "OnActivePlayerActionSetChanged")]
        private static class SetChangedPatch
        {
            private static bool Prefix(ControlPromptUI __instance, DredgePlayerActionSet __0, out bool __state)
            {
                __state = false;
                if (!CoopBoat.IsActive || P1Panel == null) return true;
                var owner = CoopContext.OwnerOf(__instance);
                if (owner == null) return true;
                var setSeat = SeatOfSet(__0);
                if (setSeat != null && setSeat != owner) return false;
                if (owner != CoopContext.Current) { CoopContext.Enter(owner); __state = true; }
                return true;
            }

            private static Exception Finalizer(Exception __exception, bool __state)
            {
                if (__state) CoopContext.Exit();
                return __exception;
            }
        }
    }
}
