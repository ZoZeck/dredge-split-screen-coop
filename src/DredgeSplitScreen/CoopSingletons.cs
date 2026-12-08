using HarmonyLib;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Guards GameManager singletons by writing their fields directly.
    ///
    /// Why not a setter prefix. The clone's Player.Awake and PlayerCamera.OnEnable
    /// write themselves into GameManager.Player / PlayerCamera, yet prefixes on
    /// set_Player / set_PlayerCamera NEVER fired: not one "blocked" line across
    /// all runs. An auto-property setter is two IL instructions, and Mono inlined
    /// it into the caller, bypassing the patch. The context self-check confirmed
    /// it: in P1's context GameManager.Player returned the second boat.
    ///
    /// Getters, unlike setters, do get intercepted: the self-check showed 26 of 26
    /// substitutions from game code. So reads go through getter prefixes
    /// (Patches.cs), and writes are guarded here: after cloning and every frame
    /// while co-op is active, the fields are returned to the first player.
    /// </summary>
    internal static class CoopSingletons
    {
        private static readonly AccessTools.FieldRef<GameManager, Player> PlayerField =
            AccessTools.FieldRefAccess<GameManager, Player>("<Player>k__BackingField");
        private static readonly AccessTools.FieldRef<GameManager, PlayerCamera> CameraField =
            AccessTools.FieldRefAccess<GameManager, PlayerCamera>("<PlayerCamera>k__BackingField");
        private static readonly AccessTools.FieldRef<GameManager, PlayerAbilityManager> AbilitiesField =
            AccessTools.FieldRefAccess<GameManager, PlayerAbilityManager>("<PlayerAbilities>k__BackingField");

        // What the singletons should hold. Outlives co-op: after Teardown we keep
        // watching for a couple of frames in case the clone being destroyed
        // overwrites the fields in its OnDisable.
        private static Player _player;
        private static PlayerCamera _camera;
        private static PlayerAbilityManager _abilities;
        private static int _guardUntilFrame = -1;

        public static int Corrections { get; private set; }

        /// <summary>Raw field values, bypassing the context-aware getters.</summary>
        public static Player RawPlayer => PlayerField(GameManager.Instance);
        public static PlayerCamera RawCamera => CameraField(GameManager.Instance);
        public static PlayerAbilityManager RawAbilities => AbilitiesField(GameManager.Instance);

        private static readonly AccessTools.FieldRef<GameManager, UIController> UiField =
            AccessTools.FieldRefAccess<GameManager, UIController>("<UI>k__BackingField");

        /// <summary>UIController currently in the field (for the current seat).</summary>
        public static UIController RawUi => UiField(GameManager.Instance);

        /// <summary>The first player's UIController, bypassing per-seat swapping.</summary>
        public static UIController RawUiP1 =>
            CoopFields.Active && CoopFields.ValueFor("UI", Seat.P1) is UIController u ? u : RawUi;

        /// <summary>Remember the first player's values. Call BEFORE cloning.</summary>
        public static void Capture()
        {
            var gm = GameManager.Instance;
            _player = PlayerField(gm);
            _camera = CameraField(gm);
            _abilities = AbilitiesField(gm);
            Corrections = 0;
            _guardUntilFrame = int.MaxValue;
        }

        /// <summary>Keep guarding for a few more frames after co-op is turned off.</summary>
        public static void ReleaseAfter(int frames)
        {
            _guardUntilFrame = UnityEngine.Time.frameCount + frames;
        }

        public static void Tick() => Enforce(null);

        /// <summary>Return the fields to the first player. reason != null: log even if nothing was fixed.</summary>
        public static void Enforce(string reason)
        {
            if (_guardUntilFrame < 0) return;
            if (UnityEngine.Time.frameCount > _guardUntilFrame)
            {
                _guardUntilFrame = -1;
                _player = null; _camera = null; _abilities = null;
                return;
            }

            var gm = GameManager.Instance;
            if (gm == null) return;

            // The fields legitimately hold P2's values while swapped in for P2's seat.
            if (CoopFields.Active && CoopFields.Applied != Seat.P1) return;

            int fixedNow = 0;
            string what = "";

            if (_player != null && !ReferenceEquals(PlayerField(gm), _player))
            {
                what += $" Player(was \"{Name(PlayerField(gm))}\")";
                PlayerField(gm) = _player;
                fixedNow++;
            }
            if (_camera != null && !ReferenceEquals(CameraField(gm), _camera))
            {
                what += $" PlayerCamera(was \"{Name(CameraField(gm))}\")";
                CameraField(gm) = _camera;
                fixedNow++;
            }
            if (_abilities != null && !ReferenceEquals(AbilitiesField(gm), _abilities))
            {
                what += $" PlayerAbilities(was \"{Name(AbilitiesField(gm))}\")";
                AbilitiesField(gm) = _abilities;
                fixedNow++;
            }

            if (fixedNow > 0)
            {
                Corrections += fixedNow;
                WinchCore.Log.Info($"[SplitScreen] singletons restored to P1:{what} ({reason ?? "frame guard"})");
            }
            else if (reason != null)
            {
                WinchCore.Log.Info($"[SplitScreen] singletons ok ({reason})");
            }
        }

        private static string Name(UnityEngine.Object o)
        {
            if (ReferenceEquals(o, null)) return "null";
            return o == null ? "destroyed" : o.name;
        }
    }
}
