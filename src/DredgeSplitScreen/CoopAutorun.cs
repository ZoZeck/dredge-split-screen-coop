using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Autorun for testing without a player at the gamepad.
    ///
    /// Enabled by an autorun.txt file in the mod folder; the mod deletes it right at
    /// startup, so the next normal launch runs as usual. The file's lines are
    /// extra checks: "inventory" (open and close the inventory),
    /// "spyglass" (turn on the spyglass first for P1, then for P2).
    ///
    /// Scenario: press "Continue" on the title screen (ContinueOrNewButton
    /// loads the save and scene itself), wait for the boat and the second gamepad, enable
    /// co-op, write a UI dump (UiDump), run the checks with a dump
    /// after each. Saves nothing.
    /// </summary>
    internal static class CoopAutorun
    {
        private static bool _on;
        private static int _stage;
        private static float _at;
        private static HashSet<string> _cmds = new HashSet<string>();

        public static void Init()
        {
            try
            {
                string path = Path.Combine(Path.GetDirectoryName(typeof(CoopAutorun).Assembly.Location) ?? ".", "autorun.txt");
                if (!File.Exists(path)) return;
                _cmds = new HashSet<string>(File.ReadAllLines(path).Select(l => l.Trim().ToLowerInvariant()).Where(l => l.Length > 0));
                File.Delete(path);
                _on = true;
                WinchCore.Log.Info($"[SplitScreen] autorun: on, checks: {string.Join(", ", _cmds.ToArray())}");
            }
            catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] autorun init failed: {e.Message}"); }
        }

        private static float Now => Time.unscaledTime;

        private static bool Wait(float sec)
        {
            if (_at <= 0f) { _at = Now + sec; return false; }
            if (Now < _at) return false;
            _at = 0f;
            return true;
        }

        public static void Tick()
        {
            if (!_on) return;
            try { Step(); }
            catch (Exception e)
            {
                WinchCore.Log.Error($"[SplitScreen] autorun stage {_stage} failed: {e}");
                _on = false;
            }
        }

        private static void Step()
        {
            var gm = GameManager.Instance;
            switch (_stage)
            {
                case 0: // title screen
                {
                    if (gm != null && gm.Player != null) { _stage = 1; _at = 0f; break; }
                    var btn = Object.FindObjectOfType<ContinueOrNewButton>();
                    if (btn == null || !btn.isActiveAndEnabled) { _at = 0f; break; }
                    if (!Wait(4f)) break;
                    WinchCore.Log.Info("[SplitScreen] autorun: pressing Continue");
                    AccessTools.Method(typeof(ContinueOrNewButton), "OnClick")?.Invoke(btn, null);
                    _stage = 1;
                    break;
                }
                case 1: // game loaded, second gamepad present
                    if (gm == null || gm.Player == null || !gm.IsPlaying || !CoopInput.IsReady) { _at = 0f; break; }
                    if (!Wait(6f)) break;
                    WinchCore.Log.Info("[SplitScreen] autorun: enabling co-op");
                    CoopBoat.TrySetup();
                    _stage = 2;
                    break;
                case 2:
                    if (!Wait(5f)) break;
                    UiDump.Write("autorun: after co-op setup", true);
                    if (_cmds.Contains("refs"))
                        UiDump.WriteReferrers("Cover / PhotoModeCanvas", "GameCanvases/Cover", "GameCanvases/PhotoModeCanvas");
                    if (_cmds.Contains("barprobe")) BarProbe();
                    if (_cmds.Contains("invprobe")) InvProbe();
                    _stage = _cmds.Contains("inventory") ? 3 : 6;
                    break;

                case 3: // P1 opens the inventory — via the real tab
                    if (!Wait(1f)) break;
                    InventoryTab(Seat.P1, true);
                    _stage = 4;
                    break;
                case 4:
                    if (!Wait(3f)) break;
                    UiDump.Write("autorun: P1 inventory OPEN", false);
                    InventoryTab(Seat.P1, false);
                    _stage = 41;
                    break;
                case 41: // P2 opens the inventory
                    if (!Wait(3f)) break;
                    InventoryTab(Seat.P2, true);
                    _stage = 42;
                    break;
                case 42:
                    if (!Wait(3f)) break;
                    UiDump.Write("autorun: P2 inventory OPEN", false);
                    InventoryTab(Seat.P2, false);
                    _stage = 5;
                    break;
                case 5:
                    if (!Wait(3f)) break;
                    UiDump.Write("autorun: inventories CLOSED", false);
                    _stage = 6;
                    break;

                case 6: // P1 spyglass
                    if (!_cmds.Contains("spyglass")) { _stage = 99; break; }
                    if (!Wait(1f)) break;
                    Spyglass(Seat.P1, true);
                    _stage = 7;
                    break;
                case 7:
                    if (!Wait(2.5f)) break;
                    UiDump.Write("autorun: P1 spyglass ON", false);
                    Spyglass(Seat.P1, false);
                    _stage = 8;
                    break;
                case 8: // P2 spyglass
                    if (!Wait(2f)) break;
                    Spyglass(Seat.P2, true);
                    _stage = 9;
                    break;
                case 9:
                    if (!Wait(2.5f)) break;
                    UiDump.Write("autorun: P2 spyglass ON", false);
                    Spyglass(Seat.P2, false);
                    _stage = 99;
                    break;

                case 99:
                    WinchCore.Log.Info("[SplitScreen] autorun: done");
                    _on = false;
                    break;
            }
        }

        /// <summary>
        /// Which handler turns on the ability bar container. Every handler that can
        /// SetActive it is called in turn — as the bar's owner — and the
        /// container state is logged after each.
        /// </summary>
        private static void BarProbe()
        {
            var layer = GameManager.Instance.Input.GetActiveActionLayer();
            WinchCore.Log.Info($"[SplitScreen] barprobe: active layer={layer}");
            var baseLayer = (ActionLayer)Enum.Parse(typeof(ActionLayer), "BASE");

            foreach (var bar in Object.FindObjectsOfType<AbilityBarUI>(true))
            {
                var seat = CoopContext.OwnerOf(bar) ?? Seat.P1;
                var container = bar.transform.Find("Container");
                string State() => container == null ? "?" : container.gameObject.activeSelf.ToString();
                void Call(string name, params object[] args)
                {
                    try
                    {
                        using (CoopContext.As(seat))
                            AccessTools.Method(typeof(AbilityBarUI), name)?.Invoke(bar, args);
                        WinchCore.Log.Info($"[SplitScreen] barprobe {seat}: after {name}({string.Join(",", args.Select(a => a?.ToString() ?? "null").ToArray())}) container={State()}");
                    }
                    catch (Exception e)
                    {
                        WinchCore.Log.Info($"[SplitScreen] barprobe {seat}: {name} threw {e.InnerException?.Message ?? e.Message}");
                    }
                }

                WinchCore.Log.Info($"[SplitScreen] barprobe {seat}: start container={State()}");
                Call("OnInputActionLayerChanged", layer);
                Call("OnInputActionLayerChanged", baseLayer);
                Call("OnRadialMenuShowingToggled", false);
                Call("RefreshAbilityAvailability");
                Call("Init");
            }
        }

        private static void InventoryTab(Seat seat, bool open)
        {
            var canvas = seat == Seat.P1 ? CoopUi.P1Canvas : CoopUi.P2Canvas;
            var tab = canvas == null ? null : canvas.GetComponentInChildren<InventoryPanelTab>(true);
            if (tab == null) { WinchCore.Log.Warn($"[SplitScreen] autorun: no InventoryPanelTab for {seat}"); return; }
            try
            {
                using (CoopContext.As(seat))
                    AccessTools.Method(typeof(InventoryPanelTab), open ? "Open" : "Close")?.Invoke(tab, null);
                var layer = (CoopFields.ValueFor("ActionLayer", seat))?.ToString() ?? "?";
                WinchCore.Log.Info($"[SplitScreen] autorun: {seat} inventory {(open ? "Open" : "Close")} called; {seat} layer={layer}, " +
                                   $"P1 layer={CoopFields.ValueFor("ActionLayer", Seat.P1)}, P2 layer={CoopFields.ValueFor("ActionLayer", Seat.P2)}");
            }
            catch (Exception e)
            {
                WinchCore.Log.Warn($"[SplitScreen] autorun: {seat} inventory {(open ? "Open" : "Close")} threw {e.InnerException?.Message ?? e.Message}");
            }
        }

        /// <summary>
        /// Inventory button chain for each player: whose gamepad drives the tab's
        /// action, and in which set of which array it is registered.
        /// </summary>
        private static void InvProbe()
        {
            var setsField = AccessTools.Field(typeof(DredgeInputManager), "playerActionSets");
            var im = GameManager.Instance.Input;
            DredgePlayerActionSet[] setsP1 = CoopFields.ValueFor("ActionSets", Seat.P1) as DredgePlayerActionSet[];
            DredgePlayerActionSet[] setsP2 = CoopFields.ValueFor("ActionSets", Seat.P2) as DredgePlayerActionSet[];
            var inner = AccessTools.Field(typeof(DredgePlayerActionBase), "playerAction");
            var listField = AccessTools.Field(typeof(DredgePlayerActionSet), "playerActions");

            foreach (var seat in new[] { Seat.P1, Seat.P2 })
            {
                var canvas = seat == Seat.P1 ? CoopUi.P1Canvas : CoopUi.P2Canvas;
                var tab = canvas == null ? null : canvas.GetComponentInChildren<InventoryPanelTab>(true);
                var action = tab == null ? null : AccessTools.Field(typeof(InventoryPanelTab), "toggleAction")?.GetValue(tab) as DredgePlayerActionBase;
                if (action == null) { WinchCore.Log.Info($"[SplitScreen] invprobe {seat}: no toggleAction"); continue; }
                var ctl = inner.GetValue(action);
                bool p2ctl = CoopInput.Player2Bindings != null && typeof(DredgeControlBindings).GetFields()
                    .Any(f => ReferenceEquals(f.GetValue(CoopInput.Player2Bindings), ctl));
                string where = "";
                foreach (var pair in new[] { ("P1sets", setsP1), ("P2sets", setsP2) })
                {
                    if (pair.Item2 == null) continue;
                    for (int i = 0; i < pair.Item2.Length; i++)
                        if (listField.GetValue(pair.Item2[i]) is System.Collections.IList l && l.Contains(action))
                            where += $" {pair.Item1}[{(ActionLayer)i}]";
                }
                WinchCore.Log.Info($"[SplitScreen] invprobe {seat}: toggleAction gamepad={(p2ctl ? "P2" : "P1")} registered in:{(where == "" ? " NOWHERE" : where)}");
            }
        }

        private static void ToggleInventory(bool show)
        {
            WinchCore.Log.Info($"[SplitScreen] autorun: P1 ToggleInventory({show})");
            AccessTools.Method(typeof(UIController), "ToggleInventory", new[] { typeof(bool) })
                       ?.Invoke(CoopSingletons.RawUi, new object[] { show });
        }

        private static void Spyglass(Seat seat, bool on)
        {
            var mgr = seat == Seat.P1 ? CoopAbilities.P1Manager : CoopAbilities.P2Manager;
            if (mgr == null) { WinchCore.Log.Warn($"[SplitScreen] autorun: no ability manager for {seat}"); return; }
            var data = mgr.GetAbilityDataByName("spyglass");
            if (data == null) { WinchCore.Log.Warn("[SplitScreen] autorun: no spyglass data"); return; }
            using (CoopContext.As(seat))
            {
                if (on) WinchCore.Log.Info($"[SplitScreen] autorun: {seat} spyglass activate -> {mgr.ActivateAbility(data)}");
                else { mgr.DeactivateAbility(data); WinchCore.Log.Info($"[SplitScreen] autorun: {seat} spyglass deactivate"); }
            }
        }
    }
}
