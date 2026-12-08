using UnityEngine;
using HarmonyLib;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Player.Awake assigns itself to GameManager.Player. For the clone that would mean
    /// hijacking the singleton, so the writes are blocked (see GameManagerSingletonPatches).
    /// This is diagnostics only.
    /// Method names are strings: Awake/OnEnable are private.
    /// </summary>
    [HarmonyPatch(typeof(Player), "Awake")]
    internal static class PlayerAwakePatch
    {
        private static void Postfix(Player __instance)
        {
            WinchCore.Log.Info($"[SplitScreen] Player.Awake -> GameObject \"{__instance.name}\"");

#if COOPTEST
            // The clone wakes inside Instantiate — no dump is needed then.
            if (!CoopBoat.SuppressSingletonWrites)
                SplitScreenBehaviour.RequestDump("Player.Awake", 2f);
#endif
        }
    }

    [HarmonyPatch(typeof(PlayerCamera), "OnEnable")]
    internal static class PlayerCameraEnablePatch
    {
        private static void Postfix(PlayerCamera __instance)
        {
            WinchCore.Log.Info($"[SplitScreen] PlayerCamera.OnEnable -> GameObject \"{__instance.name}\"");
        }
    }

    /// <summary>
    /// Singleton guard: the second boat and its camera must not replace
    /// GameManager.Player / GameManager.PlayerCamera.
    /// </summary>
    [HarmonyPatch(typeof(GameManager), "set_Player")]
    internal static class GameManagerSetPlayerPatch
    {
        private static bool Prefix(Player value)
        {
            if (CoopBoat.SuppressSingletonWrites)
            {
                WinchCore.Log.Info($"[SplitScreen] blocked GameManager.Player <- \"{(value == null ? "null" : value.name)}\" (cloning)");
                return false;
            }
            if (CoopBoat.IsActive && value != CoopBoat.Primary)
            {
                WinchCore.Log.Info($"[SplitScreen] blocked GameManager.Player <- \"{(value == null ? "null" : value.name)}\" (coop active)");
                return false;
            }
            return true;
        }
    }

    /// <summary>
    /// Culling: ProcessCullable(cullable, isVisible, distanceIndex) turns an object off
    /// via GameObject.SetActive, and isVisible comes from CullingGroup.IsVisible,
    /// i.e. from the frustum of ONE camera — the first. In split screen this turns the world
    /// off for the second player whenever the first one looks away.
    ///
    /// While co-op is active, isVisible uses the frustums of both cameras, and the distance band
    /// distanceIndex is measured from the nearest boat with the game's original thresholds
    /// (CoopCulling.DistanceBand, CoopRules.CullBand): around each boat the world is
    /// as in single-player, however far apart the boats are.
    /// Nulling targetCamera instead is NOT an option — IsVisible would then return false
    /// for everything and the whole world would go dark.
    ///
    /// Positional name __1: ProcessCullable is private, signature
    /// Void(Cullable, Boolean, Int32).
    /// </summary>
    [HarmonyPatch(typeof(CullingBrain), "ProcessCullable")]
    internal static class CullingBrainProcessCullablePatch
    {
        private static void Prefix(Cullable __0, ref bool __1, ref int __2)
        {
            if (!CoopCulling.ForceVisible) return;
            __1 = CoopCulling.IsVisibleToEither(__0, __1);
            __2 = CoopCulling.DistanceBand(__0, __2);
        }
    }

    /// <summary>
    /// PlayerCamera.OnEnable writes itself to GameManager.PlayerCamera. For the clone
    /// OnEnable fires inside Instantiate (where SuppressSingletonWrites applies),
    /// but the object may also be enabled later — on the first such enable the
    /// singleton would move to the second camera, and everything that goes through
    /// GameManager.PlayerCamera (recentring, docking mode, boost FOV,
    /// motion-sickness smoothing) would apply to the second player's rig,
    /// while the first player's camera would lose it — exactly the symptom
    /// "P2's camera is right, P1's camera is broken".
    /// </summary>
    [HarmonyPatch(typeof(GameManager), "set_PlayerCamera")]
    internal static class GameManagerSetPlayerCameraPatch
    {
        private static bool Prefix(PlayerCamera value)
        {
            if (CoopBoat.SuppressSingletonWrites)
            {
                WinchCore.Log.Info($"[SplitScreen] blocked GameManager.PlayerCamera <- \"{(value == null ? "null" : value.name)}\" (cloning)");
                return false;
            }
            if (CoopBoat.IsActive && value != null && value != CoopBoat.PrimaryCamera)
            {
                WinchCore.Log.Info($"[SplitScreen] blocked GameManager.PlayerCamera <- \"{value.name}\" (coop active)");
                return false;
            }
            return true;
        }
    }

    // There are no more prefixes on the getters GameManager.Player / PlayerCamera / PlayerAbilities
    // and DredgeInputManager.Controls: Mono inlines such getters
    // past Harmony. Instead the fields themselves are swapped when the seat changes
    // (CoopFields).

    /// <summary>
    /// Ability selection is the global event GameEvents.OnPlayerAbilitySelected,
    /// heard by the manager, the panel and every ability of BOTH boats. Without routing,
    /// one player's selection would switch the ability for the other too.
    ///
    /// P2's manager sits on an inactive object and isn't subscribed to the event, so
    /// an event raised in P2's context is forwarded to it by P1's manager.
    /// </summary>
    [HarmonyPatch(typeof(PlayerAbilityManager), "OnPlayerAbilitySelected")]
    internal static class PlayerAbilityManagerSelectedPatch
    {
        private static readonly System.Reflection.MethodInfo Self =
            AccessTools.Method(typeof(PlayerAbilityManager), "OnPlayerAbilitySelected");

        private static bool Prefix(PlayerAbilityManager __instance, AbilityData __0)
        {
            if (!CoopBoat.IsActive) return true;
            if (ReferenceEquals(__instance, CoopAbilities.P1Manager) && CoopContext.Current == Seat.P2)
            {
                var p2 = CoopAbilities.P2Manager;
                if (p2 != null) Self.Invoke(p2, new object[] { __0 });
                return false;
            }
            return true;
        }
    }

    /// <summary>
    /// "Radial open" is a per-player flag: the field
    /// UIController.&lt;IsShowingRadialMenu&gt;k__BackingField is swapped when the seat
    /// changes (CoopFields), so the handler and the getter in P2's context
    /// work with P2's flag on their own. This only reads both seats' flags.
    /// </summary>
    internal static class CoopRadialState
    {
        /// <summary>The Time.timeScale value set by an open radial.</summary>
        public static float SlowTimeScale = -1f;

        // Each player has their own UIController (stage 5) — the flag is read from it.
        private static readonly HarmonyLib.AccessTools.FieldRef<UIController, bool> Flag =
            HarmonyLib.AccessTools.FieldRefAccess<UIController, bool>("<IsShowingRadialMenu>k__BackingField");
        public static bool P1Showing => CoopSingletons.RawUiP1 != null && Flag(CoopSingletons.RawUiP1);
        public static bool P2Showing => CoopUi.P2Ui != null && Flag(CoopUi.P2Ui);

        public static void Reset() { SlowTimeScale = -1f; }

        public static void Log(string what, AbilityRadial r)
        {
            var owner = CoopContext.OwnerOf(r);
            var container = HarmonyLib.AccessTools.Field(typeof(AbilityRadial), "container")?.GetValue(r) as GameObject;
            var rt = r.transform as RectTransform;
            CoopTrace.Note("radial",
                $"{what}: owner={(owner?.ToString() ?? "none")} ctx={CoopContext.Current} " +
                $"explicit={CoopContext.IsExplicit} flags P1={P1Showing} P2={P2Showing} " +
                $"container={(container == null ? "?" : container.activeSelf.ToString())} " +
                $"x={(rt == null ? 0f : rt.position.x):F0} timeScale={Time.timeScale:F2}");
        }
    }

    /// <summary>
    /// The slowdown while a radial is open is shared by both, as intended
    /// (project owner's decision). But ShowRadial/HideRadial each set Time.timeScale
    /// on their own: if both radials are open and one closes, its
    /// HideRadial would restore normal speed while the other player is still in the menu.
    /// So after closing, the slowdown is restored while the other player's radial
    /// is open. Every open and close is also logged.
    /// </summary>
    [HarmonyPatch(typeof(AbilityRadial), "ShowRadial")]
    internal static class RadialShowTimePatch
    {
        private static void Postfix(AbilityRadial __instance)
        {
            if (!CoopBoat.IsActive) return;
            if (Time.timeScale > 0f && Time.timeScale < 1f)
                CoopRadialState.SlowTimeScale = Time.timeScale;
            CoopRadialState.Log("show", __instance);
        }
    }

    [HarmonyPatch(typeof(AbilityRadial), "HideRadial")]
    internal static class RadialHideTimePatch
    {
        private static void Postfix(AbilityRadial __instance)
        {
            if (!CoopBoat.IsActive) return;
            CoopRadialState.Log("hide", __instance);
            if (CoopRadialState.SlowTimeScale <= 0f) return;
            bool otherOpen = CoopContext.Current == Seat.P2 ? CoopRadialState.P1Showing : CoopRadialState.P2Showing;
            if (otherOpen && Time.timeScale > CoopRadialState.SlowTimeScale)
                Time.timeScale = CoopRadialState.SlowTimeScale;
        }
    }

    /// <summary>
    /// The game is always saved with the first player's data, plus a companion file for P2's boat.
    ///
    /// SaveData is written whole via BinaryFormatter. If a save happened
    /// while P2's data is swapped in (P2 docked — the game saves from P2's
    /// context), P2's hold would be written to the save as P1's hold. So for the
    /// duration of the save an explicit P1 scope is opened — the swaps return the first
    /// player's values — and after a successful save P2's boat file is written.
    /// SaveGameFile and Save are not tiny methods, Mono doesn't inline them.
    /// </summary>
    [HarmonyPatch]
    internal static class SaveAsP1Patch
    {
        private static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(SaveManager), "SaveGameFile");
            yield return AccessTools.Method(typeof(SaveManager), "Save");
        }

        private static void Prefix(out bool __state)
        {
            __state = CoopBoat.IsActive;
            if (__state) CoopContext.Enter(Seat.P1);
        }

        private static System.Exception Finalizer(System.Exception __exception, bool __state)
        {
            if (!__state) return __exception;
            CoopContext.Exit();
            if (__exception == null) CoopBoatData.SaveSidecar();
            return __exception;
        }
    }

    /// <summary>
    /// Undocking completes on behalf of the boat's owner.
    ///
    /// Player.Undock subscribes OnUndockSaveComplete to SaveManager.OnSaveComplete
    /// and saves the game; SaveManager calls subscribers synchronously, from inside
    /// the save — and the mod runs the save as P1 (SaveAsP1Patch). So
    /// the "undocked" event (GameEvents.TogglePlayerDocked(null)) raised by P2's boat
    /// would reach P1's components: P2's controller wouldn't lift the physics freeze from
    /// the dock — the boat wouldn't fully pull out and would get stuck, and P1 at the dock
    /// would get a false "undocked".
    /// </summary>
    [HarmonyPatch(typeof(Player), "OnUndockSaveComplete")]
    internal static class UndockAsOwnerPatch
    {
        private static void Prefix(Player __instance, out bool __state)
        {
            __state = CoopBoat.IsActive;
            if (!__state) return;
            var seat = CoopContext.OwnerOf(__instance) ?? (__instance == CoopBoat.Secondary ? Seat.P2 : Seat.P1);
            CoopContext.Enter(seat);
        }

        private static System.Exception Finalizer(System.Exception __exception, bool __state)
        {
            if (__state) CoopContext.Exit();
            return __exception;
        }
    }

    /// <summary>
    /// P2's action sets are updated in a separate pass.
    ///
    /// DredgeInputManager.Update / LateUpdate update THREE sets:
    /// the permanent SYSTEM and PERSISTENT — always, plus the active layer's set.
    /// The fields playerActionSets and activeActionLayer are swapped per seat
    /// (CoopFields), so the vanilla pass is P1's pass. Right after it
    /// the same sets from P2's array are updated in P2's context. P1's actions
    /// are not updated twice: they are in another array.
    ///
    /// PERSISTENT matters too: e.g. the inventory button is registered in the persistent layer.
    /// </summary>
    internal static class InputP2Pass
    {
        private static readonly HarmonyLib.AccessTools.FieldRef<DredgeInputManager, DredgePlayerActionSet[]> Sets =
            HarmonyLib.AccessTools.FieldRefAccess<DredgeInputManager, DredgePlayerActionSet[]>("playerActionSets");

        private static bool _inside;

        internal static readonly HarmonyLib.AccessTools.FieldRef<DredgeInputManager, bool> Dirty =
            HarmonyLib.AccessTools.FieldRefAccess<DredgeInputManager, bool>("_isDirty");
        private static readonly HarmonyLib.AccessTools.FieldRef<DredgeInputManager, System.Action<DredgePlayerActionSet>> Changed =
            HarmonyLib.AccessTools.FieldRefAccess<DredgeInputManager, System.Action<DredgePlayerActionSet>>("OnPlayerActionSetChanged");

        public static void Run(DredgeInputManager im, bool late)
        {
            if (!CoopBoat.IsActive || _inside || im == null) return;
            // Pause (shared menu) — P2's actions are not processed: otherwise P2's D-pad
            // opened the map and encyclopedia behind the menu instead of navigating it
            // (reported by the project owner, 2026-12-07). Pause is lifted by whoever set it —
            // through the vanilla set (CoopPause), which doesn't take part here.
            if (!CoopRules.PlayerInputRuns(1, GameManager.Instance != null && (GameManager.Instance.IsPaused || CoopPause.SettingsShown))) return;
            _inside = true;
            try
            {
                using (CoopContext.As(Seat.P2))
                {
                    var sets = Sets(im);
                    if (sets == null) return;
                    int active = (int)im.GetActiveActionLayer();
                    Step(sets, (int)ActionLayer.SYSTEM, late);
                    Step(sets, (int)ActionLayer.PERSISTENT, late);
                    if (active != (int)ActionLayer.SYSTEM && active != (int)ActionLayer.PERSISTENT)
                        Step(sets, active, late);

                    // As at the end of DredgeInputManager.Update: P2's set changed —
                    // notify subscribers (P2's prompt panel). The _isDirty flag
                    // is per seat (a CoopFields slot, set by CoopPrompts).
                    if (!late && Dirty(im))
                    {
                        Dirty(im) = false;
                        Changed(im)?.Invoke(im.GetActiveActionSet());
                    }
                }
            }
            finally { _inside = false; }
        }

        private static void Step(DredgePlayerActionSet[] sets, int i, bool late)
        {
            if (i < 0 || i >= sets.Length || sets[i] == null) return;
            if (late) sets[i].LateUpdate(); else sets[i].Update();
        }
    }

    [HarmonyPatch(typeof(DredgeInputManager), "Update")]
    internal static class InputUpdateP2Patch
    {
        private static void Postfix(DredgeInputManager __instance) => InputP2Pass.Run(__instance, false);
    }

    [HarmonyPatch(typeof(DredgeInputManager), "LateUpdate")]
    internal static class InputLateUpdateP2Patch
    {
        private static void Postfix(DredgeInputManager __instance) => InputP2Pass.Run(__instance, true);
    }
}
