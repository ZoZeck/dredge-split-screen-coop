using System;
using System.Collections.Generic;
using System.Linq;
using Cinemachine;
using HarmonyLib;
using UnityEngine;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// The second boat and the split screen.
    ///
    /// Scene layout (from scene-dump.txt):
    ///   PlayerContainer(Clone)
    ///     Atrophy VCam
    ///     Player VCam   [PlayerCamera, CinemachineFreeLook, CinemachineFreeLookInputProvider, ...]
    ///     Player        [Player, PlayerController, PlayerSanity, Rigidbody, ...]
    ///       HarvestClearShot VCam
    ///       Boat1       [BoatModelProxy, ...]
    ///   Main Camera     [Camera, UniversalAdditionalCameraData, CinemachineBrain, AudioListener, ...]
    ///
    /// The player camera lives inside the container, so cloning the container
    /// gives a boat together with its own camera rig.
    ///
    /// Cinemachine is split the standard 2.x way: each player's virtual cameras
    /// move to their own layer, and each Camera's cullingMask lets only its own
    /// through. CinemachineBrain.TopCameraFromPriorityQueue filters candidates
    /// by exactly that cullingMask.
    /// </summary>
    internal static class CoopBoat
    {
        public static Player Primary { get; private set; }
        public static Player Secondary { get; private set; }
        public static Camera Cam1 { get; private set; }
        public static Camera Cam2 { get; private set; }

        /// <summary>The first player's PlayerCamera: the only one allowed in
        /// GameManager.PlayerCamera while co-op is active.</summary>
        public static PlayerCamera PrimaryCamera { get; private set; }

        /// <summary>The second boat's PlayerCamera, returned by get_PlayerCamera in P2's context.</summary>
        public static PlayerCamera SecondaryCamera { get; private set; }

        /// <summary>Whether the component is in the second boat's hierarchy.</summary>
        public static bool BelongsToSecondary(Component c)
        {
            if (c == null || _cloneRoot == null) return false;
            return c.transform.IsChildOf(_cloneRoot.transform);
        }

        /// <summary>While true, writes to GameManager.Player / PlayerCamera are ignored.</summary>
        public static bool SuppressSingletonWrites { get; private set; }

        public static bool IsActive => Secondary != null;

        /// <summary>
        /// Co-op was started and not yet stopped, even if its objects were already
        /// destroyed by a scene change. A destroyed Unity object == null, but the
        /// C# reference remains, hence the ReferenceEquals check.
        /// </summary>
        private static bool HasState => !ReferenceEquals(Secondary, null);

        // First boat's vcam layers before the split, restored on teardown.
        private static readonly List<KeyValuePair<GameObject, int>> P1VcamLayers =
            new List<KeyValuePair<GameObject, int>>();

        private static GameObject _cloneRoot;
        private static GameObject _cam2Object;
        private static int _layerP1 = -1, _layerP2 = -1;

        /// <summary>The player's vcam layer (seen only by their Cinemachine brain).</summary>
        public static int VcamLayer(Seat seat) => seat == Seat.P2 ? _layerP2 : _layerP1;
        private static int _wireAtFrame = -1;
        private static CinemachineFreeLook _p1Rig, _p2Rig;
        private static int _cam1MaskBackup;
        private static Rect _cam1RectBackup;

        private static readonly List<DredgePlayerActionBase> OwnedActions = new List<DredgePlayerActionBase>();

        // ---------------------------------------------------------------- setup

        public static bool TrySetup()
        {
            if (IsActive) { WinchCore.Log.Info("[SplitScreen] coop already active"); return true; }
            if (!CoopVersionGate.Allow()) return false;

            if (!CoopInput.IsReady)
            {
                WinchCore.Log.Warn("[SplitScreen] coop setup: input split not ready (need 2 gamepads)");
                return false;
            }

            var primary = GameManager.Instance?.Player;
            if (primary == null)
            {
                WinchCore.Log.Warn("[SplitScreen] coop setup: no Player — load a save first");
                return false;
            }

            var container = primary.transform.parent;
            if (container == null)
            {
                WinchCore.Log.Error("[SplitScreen] coop setup: Player has no parent container");
                return false;
            }

            var mainCam = Camera.main;
            if (mainCam == null)
            {
                WinchCore.Log.Error("[SplitScreen] coop setup: Camera.main is null");
                return false;
            }

            CoopContext.Stats.Clear();
            Primary = primary;
            Cam1 = mainCam;
            // Remember BEFORE cloning: afterwards GameManager.PlayerCamera may be
            // taken over by the clone, making the singleton guard pointless.
            PrimaryCamera = GameManager.Instance.PlayerCamera;
            _cam1MaskBackup = mainCam.cullingMask;
            _cam1RectBackup = mainCam.rect;

            if (!TryFindFreeLayers(_cam1MaskBackup, out _layerP1, out _layerP2))
            {
                WinchCore.Log.Error("[SplitScreen] coop setup: no two usable layers for vcam separation");
                Primary = null;
                Cam1 = null;
                PrimaryCamera = null;
                return false;
            }

            WinchCore.Log.Info(
                $"[SplitScreen] coop setup: container=\"{container.name}\", " +
                $"vcam layers P1={_layerP1} P2={_layerP2}");

            try
            {
                // Capture the first player's singletons BEFORE cloning: Mono inlines
                // the setters, so the clone's writes can't be intercepted, only
                // reverted afterwards (CoopSingletons).
                CoopSingletons.Capture();

                // P2's ability manager, also before the clone: the clone's abilities,
                // waking up as P2, register themselves in it.
                CoopAbilities.CreateManager();

                // Per-seat singleton field swapping, before the clone: its Awake
                // runs in P2's context and must see P2's fields.
                CoopFields.Install();

                // P2's own boat data (hold, trawl, hull, upgrades, paint), also
                // before the clone so it wakes up with its own hull.
                CoopBoatData.Prepare();

                CloneContainer(container);
                CoopSingletons.Enforce("after clone");

                // Player roots right away, before P2's dock reset and UI: events
                // raised on P2's behalf during startup must not reach P1's boat
                // and UI. CoopOwnership.Install sets the full list.
                CoopContext.ClearRoots();
                CoopContext.AddRoot(container, Seat.P1);
                CoopContext.AddRoot(mainCam.transform, Seat.P1);
                CoopContext.AddRoot(_cloneRoot.transform, Seat.P2);

                ResetCloneDockState(_cloneRoot);
                MakeAudioAudibleForP2(_cloneRoot);

                P1VcamLayers.Clear();
                foreach (var vcam in container.GetComponentsInChildren<CinemachineVirtualCameraBase>(true))
                    P1VcamLayers.Add(new KeyValuePair<GameObject, int>(vcam.gameObject, vcam.gameObject.layer));
                SeparateVcamLayers(container.gameObject, _layerP1);
                SeparateVcamLayers(_cloneRoot, _layerP2);
                CoopVcams.Setup();
                BuildSecondCamera(mainCam);
                ApplyViewports();

                // Per-camera post-processing (spyglass, boost, the player camera's
                // regular post-processing via CinemachineVolumeSettings).
                CoopVolumes.Setup(mainCam, _layerP1, container.gameObject, Cam2, _layerP2, _cloneRoot);

                // P2's own UI: a copy of GameCanvas, its own UIController and
                // GridManager, laid out per half. Ability bar, radial, spyglass,
                // inventory and the fishing minigame are inside.
                CoopUi.Setup(_cloneRoot);

                // P2's own EventSystem: each player navigates their UI with their own gamepad.
                CoopEventSystems.Setup(CoopUi.P2Logic.transform);

                // Control prompts (bottom right), each in their own half.
                CoopPrompts.Setup();

                // Item tooltip, per player, in their own half.
                CoopTooltip.Setup();

                // Button selection frame, per player.
                CoopFocus.Setup();

                // Cabin windows (map, journal...), per player, in their own half, without pausing.
                CoopPopups.Setup();
                // D-pad shortcuts (map, journal...) for P2.
                CoopShortcuts.Setup();
                // Interaction point icon, per player, seen only by their own camera.
                CoopInteractPoint.Setup();
                CoopHits.Install();
                CoopWorldEvents.Setup();
                CoopBoundary.Setup();
                CoopNearest.Install();
                CoopEnvironment.Setup();
                CoopNotifications.Install();
                CoopWeather.Setup();
                CoopLoreRocks.Setup();
                CoopBoatCollision.Setup();

                CoopGamepadOnly.Kick();

                // P2's own dialogue runner (story variables are shared).
                CoopDialogue.Setup();

                // P2's boat stats, recomputed from its own inventory.
                var p2Stats = CoopBoatData.CreateStats();
                CoopVibration.Setup();

                // Owners and lifecycle patches. Installed in the same frame as
                // the clone, before its Start, which runs next frame.
                var p1Roots = new List<GameObject> { container.gameObject, mainCam.gameObject };
                var p2Roots = new List<GameObject> { _cloneRoot, _cam2Object };
                if (CoopUi.P1Canvas != null) p1Roots.Add(CoopUi.P1Canvas);
                if (CoopUi.P2Canvas != null) p2Roots.Add(CoopUi.P2Canvas);
                if (CoopUi.P2Logic != null) p2Roots.Add(CoopUi.P2Logic);
                if (CoopPrompts.P1Panel != null) p1Roots.Add(CoopPrompts.P1Panel);
                if (CoopPrompts.P2Panel != null) p2Roots.Add(CoopPrompts.P2Panel);
                if (CoopDialogue.P1Runner != null) p1Roots.Add(CoopDialogue.P1Runner.gameObject);
                if (CoopDialogue.P2Runner != null) p2Roots.Add(CoopDialogue.P2Runner.gameObject);
                if (p2Stats != null) p2Roots.Add(p2Stats);
                CoopOwnership.Install(p1Roots, p2Roots);

                CoopAbilities.RegisterCloneAbilities(_cloneRoot);
                CoopSingletons.Enforce("after setup");
                SubscribeGameEnd();
                // Input wiring is deferred: the clone's Start() hasn't run yet,
                // and it overwrites moveAction and Cinemachine's static delegate.
                _wireAtFrame = Time.frameCount + 2;
                CoopCulling.Enable();
            }
            catch (Exception e)
            {
                WinchCore.Log.Error($"[SplitScreen] coop setup failed: {e}");
                Teardown();
                return false;
            }

            WinchCore.Log.Info(
                $"[SplitScreen] coop active\n" +
                $"    P1 boat \"{Primary.name}\" cam \"{Cam1.name}\" rect={Cam1.rect} mask=0x{Cam1.cullingMask:X8}\n" +
                $"    P2 boat \"{Secondary.name}\" cam \"{Cam2.name}\" rect={Cam2.rect} mask=0x{Cam2.cullingMask:X8}");
            return true;
        }

        /// <summary>
        /// Cloning in two steps.
        ///
        /// 1. Instantiate under an INACTIVE holder. The copy is created with
        ///    activeInHierarchy = false, so no Awake/OnEnable has run yet, and
        ///    the original isn't touched at all (unlike "disable the original,
        ///    copy, re-enable": TrawlResetter.OnDisable would fire on it and
        ///    reset the first boat's trawl).
        /// 2. While the copy sleeps, find its Player, fix shared assets, and only
        ///    then detach it from the holder inside CoopContext.As(P2). The clone's
        ///    Awake and OnEnable run at that moment, so everything they take from
        ///    GameManager.Player / PlayerCamera gets the second boat, not the
        ///    first.
        ///
        /// Without step 2, components that cache the player in Awake would
        /// remember the first boat forever.
        /// </summary>
        private static void CloneContainer(Transform container)
        {
            var holder = new GameObject("CoopCloneHolder");
            holder.SetActive(false);
            try
            {
                _cloneRoot = Object.Instantiate(container.gameObject, holder.transform);
                _cloneRoot.transform.SetPositionAndRotation(FindSpawn(container), container.rotation);
                _cloneRoot.name = "PlayerContainer_P2";

                Secondary = _cloneRoot.GetComponentInChildren<Player>(true);
                if (Secondary == null) throw new Exception("clone has no Player component");
                SecondaryCamera = _cloneRoot.GetComponentInChildren<PlayerCamera>(true);

                UnshareAssets(_cloneRoot);

                // Wake up on behalf of the second player. Singleton writes are
                // still blocked: Player.Awake and PlayerCamera.OnEnable write
                // themselves into GameManager unconditionally.
                SuppressSingletonWrites = true;
                try
                {
                    using (CoopContext.As(Seat.P2))
                        _cloneRoot.transform.SetParent(null, true);
                }
                finally
                {
                    SuppressSingletonWrites = false;
                }
            }
            finally
            {
                Object.Destroy(holder);
            }

            WinchCore.Log.Info(
                $"[SplitScreen] cloned boat: \"{Secondary.name}\" at {Secondary.transform.position}, " +
                $"camera={(SecondaryCamera == null ? "null" : SecondaryCamera.name)}, woke as P2");
        }

        /// <summary>
        /// Where to place the second boat: in open water near the first.
        ///
        /// A save loads at a dock, so a blind fixed offset could put the clone
        /// inside pier structures, with P2's camera stuck in planks and the boat
        /// crawling through the piles.
        ///
        /// Points around P1's boat are tried (8 directions, 15/25/35 m); a point
        /// is fine if there are no solid colliders within 6 m (other than P1's
        /// boat itself) and a ray from above doesn't hit land above the water.
        /// </summary>
        private static Vector3 FindSpawn(Transform container)
        {
            Vector3 origin = Primary.transform.position;
            float water = origin.y;
            var dirs = new[] { -container.forward, container.right, -container.right, container.forward,
                               (-container.forward + container.right).normalized, (-container.forward - container.right).normalized,
                               (container.forward + container.right).normalized, (container.forward - container.right).normalized };
            foreach (float dist in new[] { 15f, 25f, 35f, 50f })
            {
                foreach (var d in dirs)
                {
                    var p = origin + new Vector3(d.x, 0f, d.z).normalized * dist;
                    p.y = water;
                    if (!IsOpenWater(p, water)) continue;
                    // the container shifts by the same amount the boat should
                    var shift = p - origin;
                    WinchCore.Log.Info($"[SplitScreen] P2 spawn: {dist:F0} m, dir ({d.x:F2},{d.z:F2}) -> ({p.x:F1},{p.z:F1})");
                    return container.position + shift;
                }
            }
            WinchCore.Log.Warn("[SplitScreen] P2 spawn: no open water found nearby, falling back to 15 m right");
            return container.position + container.right * 15f;
        }

        private static int _spawnLogged;

        /// <summary>
        /// Only colliders on layers the boat actually collides with count
        /// (physics collision matrix): water, zone triggers and anything else
        /// that doesn't stop the boat are ignored.
        /// </summary>
        private static bool IsOpenWater(Vector3 p, float water)
        {
            int boatLayer = Primary.gameObject.layer;
            foreach (var c in Physics.OverlapSphere(p, 6f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (c == null) continue;
                if (Physics.GetIgnoreLayerCollision(boatLayer, c.gameObject.layer)) continue;
                if (Primary != null && c.transform.IsChildOf(Primary.transform.parent)) continue;
                if (_spawnLogged++ < 12)
                    WinchCore.Log.Info($"[SplitScreen] P2 spawn: ({p.x:F0},{p.z:F0}) blocked by \"{c.name}\" layer={LayerMask.LayerToName(c.gameObject.layer)}({c.gameObject.layer})");
                return false;
            }
            // Ray from high above: a ray starting inside a tall rock doesn't see it
            // (back faces), and a point inside an island would count as water.
            foreach (var hit in Physics.RaycastAll(p + Vector3.up * 500f, Vector3.down, 520f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (hit.point.y <= water + 0.3f || Physics.GetIgnoreLayerCollision(boatLayer, hit.collider.gameObject.layer)) continue;
                if (Primary != null && hit.collider.transform.IsChildOf(Primary.transform.parent)) continue;
                if (_spawnLogged++ < 12)
                    WinchCore.Log.Info($"[SplitScreen] P2 spawn: ({p.x:F0},{p.z:F0}) land \"{hit.collider.name}\" at y={hit.point.y:F1}");
                return false;
            }
            // Nothing stands between P1's boat and the point over water, so P2
            // won't end up behind a wall, inside an island or across the shore.
            var from = Primary.transform.position + Vector3.up * 1.5f;
            var to = new Vector3(p.x, water + 1.5f, p.z);
            foreach (var hit in Physics.RaycastAll(from, (to - from).normalized, Vector3.Distance(from, to), ~0, QueryTriggerInteraction.Ignore))
            {
                if (Physics.GetIgnoreLayerCollision(boatLayer, hit.collider.gameObject.layer)) continue;
                if (Primary != null && hit.collider.transform.IsChildOf(Primary.transform.parent)) continue;
                if (_spawnLogged++ < 12)
                    WinchCore.Log.Info($"[SplitScreen] P2 spawn: ({p.x:F0},{p.z:F0}) behind \"{hit.collider.name}\" from P1");
                return false;
            }
            return true;
        }

        /// <summary>
        /// The second boat always starts NOT docked.
        ///
        /// Instantiate copies component properties, including Rigidbody
        /// constraints. If co-op starts while P1's boat is docked (saves load
        /// at a dock), the clone gets constraints = FreezePositionX |
        /// FreezePositionZ, which PlayerController sets when docking, and can't
        /// move even at full throttle.
        ///
        /// Fix: on P2's behalf, call OnPlayerDockedToggled(null) ("undocked") on
        /// all of the clone's components. This unfreezes the body, restores drag,
        /// releases PlayerFreezePositionHack and the dock camera mode. Only for
        /// the second boat: the event itself isn't raised.
        /// </summary>
        private static readonly AccessTools.FieldRef<PlayerController, float> DefaultDrag =
            AccessTools.FieldRefAccess<PlayerController, float>("defaultDrag");

        private static void ResetCloneDockState(GameObject root)
        {
            int n = 0;
            using (CoopContext.As(Seat.P2))
            {
                foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (mb == null) continue;
                    var m = mb.GetType().GetMethod("OnPlayerDockedToggled",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic,
                        null, new[] { typeof(Dock) }, null);
                    if (m == null) continue;
                    try { m.Invoke(mb, new object[] { null }); n++; }
                    catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] undock reset {mb.GetType().Name} failed: {e.InnerException?.Message ?? e.Message}"); }
                }
            }
            var rb = Secondary == null ? null : Secondary.GetComponent<Rigidbody>();

            // PlayerController.Awake stores rb.drag as the "normal" drag
            // (defaultDrag). The clone wakes up as a copy of P1's docked boat with
            // drag=3 (dock window open) and would store 3, making P2's boat three
            // times as sluggish. Take P1's value and release the brake.
            var c2 = Secondary == null ? null : Secondary.Controller;
            var c1 = Primary == null ? null : Primary.Controller;
            if (c1 != null && c2 != null)
            {
                DefaultDrag(c2) = DefaultDrag(c1);
                if (rb != null) rb.drag = DefaultDrag(c1);
            }
            WinchCore.Log.Info($"[SplitScreen] P2 boat set undocked: {n} handlers, constraints={(rb == null ? "?" : rb.constraints.ToString())}, drag={(rb == null ? -1f : rb.drag)}");
        }

        /// <summary>
        /// The second boat's sound.
        ///
        /// There is one AudioListener in the scene, on the first player's camera
        /// (Unity doesn't allow two; it's removed from the second camera). All 3D
        /// sources of P2's boat (foghorn: FoghornAbility.foghornMidSource /
        /// foghornEndSource, engine, impacts) sound as if the listener is at P1,
        /// and fade to zero with distance, so P2's foghorn would be silent.
        ///
        /// P2's boat sources become 2D (spatialBlend = 0) and are panned right,
        /// toward their half of the screen. P1's boat stays as in vanilla: its
        /// sounds are already near the listener.
        ///
        /// Not covered: sounds created at runtime on new objects (e.g. the
        /// advanced foghorn ping from Addressables) and world sounds around P2
        /// (monsters, waves): they are still heard relative to P1.
        /// </summary>
        private const float P2Pan = 0.35f;

        private static void MakeAudioAudibleForP2(GameObject root)
        {
            int n = 0;
            foreach (var src in root.GetComponentsInChildren<AudioSource>(true))
            {
                if (src == null) continue;
                src.spatialBlend = 0f;
                src.panStereo = P2Pan;
                n++;
            }
            WinchCore.Log.Info($"[SplitScreen] audio: {n} P2 boat sources made 2D, pan={P2Pan}");
        }

        /// <summary>
        /// Instantiate copies components but NOT the assets they reference:
        /// the material and RuntimeAnimatorController stay shared with the
        /// original, so the two boats fight over the same state.
        ///
        /// Both cases come from the Cosmic Horror Fishing Buddies mod (xen-42),
        /// where the same issue showed up on remote boats:
        ///   * SmokeColumn holds one material for all, so smoke flickers and
        ///     stretches between boats;
        ///   * Animator shares the RuntimeAnimatorController (the trawl, maybe
        ///     more), so one boat's animation plays on the other.
        /// </summary>
        private static void UnshareAssets(GameObject root)
        {
            int materials = 0, animators = 0;

            foreach (var smoke in root.GetComponentsInChildren<SmokeColumn>(true))
            {
                if (smoke == null || smoke.line == null) continue;
                var mat = new Material(smoke.line.material);
                smoke.line.material = mat;
                smoke.smokeMaterial = mat;
                materials++;
            }

            foreach (var animator in root.GetComponentsInChildren<Animator>(true))
            {
                if (animator == null || animator.runtimeAnimatorController == null) continue;
                animator.runtimeAnimatorController = Object.Instantiate(animator.runtimeAnimatorController);
                animators++;
            }

            WinchCore.Log.Info(
                $"[SplitScreen] unshared assets on clone: {materials} smoke materials, {animators} animator controllers");
        }

        /// <summary>
        /// Moves objects with virtual cameras to a separate layer.
        /// The layer changes ONLY on the camera objects themselves, otherwise the
        /// boat's render layers would move too (Boat1 etc. share the hierarchy).
        /// </summary>
        private static void SeparateVcamLayers(GameObject root, int layer)
        {
            int n = 0;
            foreach (var vcam in root.GetComponentsInChildren<CinemachineVirtualCameraBase>(true))
            {
                vcam.gameObject.layer = layer;
                n++;
            }
            WinchCore.Log.Info($"[SplitScreen] moved {n} vcams of \"{root.name}\" to layer {layer}");
        }

        private static void BuildSecondCamera(Camera mainCam)
        {
            _cam2Object = Object.Instantiate(mainCam.gameObject);
            _cam2Object.name = "Main Camera P2";
            // Otherwise Camera.main becomes ambiguous.
            _cam2Object.tag = "Untagged";

            Cam2 = _cam2Object.GetComponent<Camera>();
            if (Cam2 == null) throw new Exception("second camera has no Camera component");

            // Two AudioListeners in a scene is a Unity error and breaks sound.
            var listener = _cam2Object.GetComponent<AudioListener>();
            if (listener != null) Object.Destroy(listener);

            int baseMask = _cam1MaskBackup;
            Cam1.cullingMask = (baseMask | (1 << _layerP1)) & ~(1 << _layerP2);
            Cam2.cullingMask = (baseMask | (1 << _layerP2)) & ~(1 << _layerP1);
        }

        private static void ApplyViewports()
        {
            Cam1.rect = new Rect(0f, 0f, 0.5f, 1f);
            Cam2.rect = new Rect(0.5f, 0f, 0.5f, 1f);
        }

        /// <summary>Called every frame from SplitScreenBehaviour.</summary>
        public static void Tick()
        {
            CoopSingletons.Tick();

            // Backup for GameUnloadedPatch: if the first boat's scene is already
            // gone (exit to menu by any path), co-op shuts down.
            if (HasState && (Primary == null || Secondary == null || Cam1 == null))
            {
                WinchCore.Log.Info("[SplitScreen] co-op objects destroyed (scene changed) — tearing co-op down");
                Teardown();
                return;
            }

            CoopCulling.Tick();
            if (_wireAtFrame < 0 || Time.frameCount < _wireAtFrame) return;
            _wireAtFrame = -1;
            try { WireSecondPlayerInput(); }
            catch (Exception e) { WinchCore.Log.Error($"[SplitScreen] wiring failed: {e}"); }
            // If P1 is docked, P2 docks at the same dock (CoopStartDock).
            try { CoopStartDock.TryDockSecondary(); }
            catch (Exception e) { WinchCore.Log.Error($"[SplitScreen] start dock failed: {e}"); }
        }

        /// <summary>
        /// Runs a couple of frames after cloning, once the clone's Start() has run
        /// and overwritten everything it creates itself.
        /// </summary>
        private static void WireSecondPlayerInput()
        {
            var bindings = CoopInput.Player2Bindings;
            if (bindings == null) throw new Exception("P2 bindings gone");

            // --- movement ---
            // PlayerController.Start creates moveAction from GameManager.Input.Controls,
            // so it can only be replaced after Start.
            var controller = Secondary.Controller;
            if (controller == null) throw new Exception("clone has no PlayerController");

            // General rebind: in each of the clone's wrappers, point the inner
            // action at the second set. The wrappers stay the same objects, so
            // component subscriptions, actionLayer and registration in
            // DredgeInputManager are all kept.
            var vanilla = CoopInput.Vanilla;
            int rebound = CoopRebind.RebindHierarchy(_cloneRoot, vanilla, bindings);

            // Second pass: actions created as local variables that live only
            // in DredgeInputManager (see the comment there).
            rebound += CoopRebind.RebindRegistered(_cloneRoot, vanilla, bindings);

            var moveField = AccessTools.Field(typeof(PlayerController), "moveAction");
            var moveAction = moveField.GetValue(controller) as DredgePlayerActionBase;
            var inner = AccessTools.Field(typeof(DredgePlayerActionBase), "playerAction").GetValue(moveAction);
            bool moveOk = ReferenceEquals(inner, bindings.Move);

            // --- camera ---
            // Split by axis names, not by providers: CoopCameraRouter explains
            // why SetInputAxisProvider doesn't stick on the clone. Both providers
            // stay enabled; the second one's cameraMoveAction was already
            // rebound to its gamepad above, in CoopRebind.
            var p1Provider = Primary.transform.parent
                                    .GetComponentInChildren<CinemachineFreeLookInputProvider>(true);
            var p2Provider = _cloneRoot.GetComponentInChildren<CinemachineFreeLookInputProvider>(true);

            _p1Rig = Primary.transform.parent.GetComponentInChildren<CinemachineFreeLook>(true);
            _p2Rig = _cloneRoot.GetComponentInChildren<CinemachineFreeLook>(true);

            CoopCameraRouter.Install(p1Provider, p2Provider, _cloneRoot);

            WinchCore.Log.Info(
                $"[SplitScreen] P2 input wired: rebound={rebound} move={moveOk} " +
                $"routedAxes={CoopCameraRouter.RenamedAxes} " +
                $"p1Provider={(p1Provider != null)} p2Provider={(p2Provider != null)}");
            WinchCore.Log.Info("[SplitScreen] " + CoopCameraRouter.Describe(_p1Rig, _p2Rig));

            CoopAbilities.InitP2Bar();
            LogContextSelfTest();
        }

        // ------------------------------------------------------- game end

        /// <summary>
        /// Exit to menu and boat death go through GameManager.EndGame, which
        /// invokes the GameManager.OnGameEnded delegate while the scene is still
        /// alive; ApplicationEvents.OnGameUnloaded is the fallback. Subscribing
        /// to the delegate itself is reliable: a delegate call can't be inlined,
        /// unlike the tiny TriggerGameUnloaded trigger method, which Mono
        /// inlines past a patch.
        /// </summary>
        private static Action _onGameEnd;

        private static void SubscribeGameEnd()
        {
            UnsubscribeGameEnd();
            _onGameEnd = () =>
            {
                // death -> "Load last save" loads the game directly, without the menu:
                // co-op must start up again
                CoopSession.AutoStarted = false;
                if (!HasState) return;
                WinchCore.Log.Info("[SplitScreen] game ending — tearing co-op down");
                Teardown();
            };
            if (GameManager.Instance != null) GameManager.Instance.OnGameEnded += _onGameEnd;
            if (ApplicationEvents.Instance != null) ApplicationEvents.Instance.OnGameUnloaded += _onGameEnd;
        }

        private static void UnsubscribeGameEnd()
        {
            if (_onGameEnd == null) return;
            if (GameManager.Instance != null) GameManager.Instance.OnGameEnded -= _onGameEnd;
            if (ApplicationEvents.Instance != null) ApplicationEvents.Instance.OnGameUnloaded -= _onGameEnd;
            _onGameEnd = null;
        }

        // ------------------------------------------------------------- teardown

        public static void Teardown()
        {
            CoopSaveRules.MarkTeardown();
            try { CoopNearest.BeforeTeardown(); } catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] nearest teardown: {e.Message}"); }
            UnsubscribeGameEnd();
            foreach (var kv in P1VcamLayers)
                if (kv.Key != null) kv.Key.layer = kv.Value;
            P1VcamLayers.Clear();
            CoopCameraRouter.Uninstall();
            CoopEventSystems.Teardown();
            CoopPrompts.Teardown();
            CoopTooltip.Teardown();
            CoopFocus.Teardown();
            CoopInteractPoint.Teardown();
            CoopShortcuts.Teardown();
            CoopPopups.Teardown();
            CoopEnvironment.Teardown();
            CoopPause.Reset();
            CoopWeather.Teardown();
            CoopLoreRocks.Teardown();
            CoopBoatCollision.Teardown();
            CoopSleep.Reset();
            CoopDialogue.Teardown();
            CoopVolumes.Teardown();
            CoopVcams.Teardown();
            CoopCulling.Disable();
            CoopOwnership.Uninstall();
            CoopBoatData.SyncFromSlots();
            CoopFields.Uninstall();
            CoopBoatData.Teardown();
            CoopVibration.Teardown();
            CoopAbilities.Teardown();
            CoopUi.Teardown();
            CoopRadialState.Reset();
            CoopInput.ReleaseFocus("teardown");
            if (Cam1 != null)
            {
                Cam1.cullingMask = _cam1MaskBackup;
                Cam1.rect = _cam1RectBackup;
            }
            if (_cam2Object != null) Object.Destroy(_cam2Object);
            if (_cloneRoot != null) Object.Destroy(_cloneRoot);
            // The clone being destroyed may touch the singletons again in OnDisable,
            // so keep watching for a couple of frames.
            CoopSingletons.ReleaseAfter(3);

            foreach (var a in OwnedActions)
            {
                try { a.Disable(true); } catch { /* not critical */ }
            }
            OwnedActions.Clear();

            _wireAtFrame = -1;
            _p1Rig = null;
            _p2Rig = null;
            _cam2Object = null;
            _cloneRoot = null;
            Cam2 = null;
            Cam1 = null;
            PrimaryCamera = null;
            SecondaryCamera = null;
            Secondary = null;
            Primary = null;
            SuppressSingletonWrites = false;

            WinchCore.Log.Info("[SplitScreen] coop torn down");
        }

        // -------------------------------------------------------------- helpers

        /// <summary>
        /// Finds two layers for the virtual cameras.
        ///
        /// Layer names don't matter: DREDGE has named almost all 32, but vcams have
        /// no renderers, so the layer only affects filtering in CinemachineBrain.
        /// A layer fits if (a) it's not in the main camera's cullingMask, otherwise
        /// excluding it from the second camera would hide part of the world,
        /// and (b) no scene object is on it, otherwise an object deliberately
        /// hidden from the main camera would suddenly become visible.
        /// </summary>
        private static bool TryFindFreeLayers(int baseMask, out int a, out int b)
        {
            var occupied = new bool[32];
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
            {
                if (t == null || !t.gameObject.scene.IsValid()) continue;
                occupied[t.gameObject.layer] = true;
            }

            var candidates = new List<int>();
            var renderedButEmpty = new List<int>();
            for (int i = 31; i >= 0; i--)
            {
                bool rendered = (baseMask & (1 << i)) != 0;
                if (!rendered && !occupied[i]) candidates.Add(i);
                else if (!rendered) renderedButEmpty.Add(i);
            }

            WinchCore.Log.Info(
                $"[SplitScreen] layer scan: baseMask=0x{baseMask:X8}, " +
                $"unrendered+empty={string.Join(",", candidates.Select(x => x.ToString()).ToArray())}, " +
                $"unrendered+occupied={string.Join(",", renderedButEmpty.Select(x => x.ToString()).ToArray())}");

            if (candidates.Count >= 2)
            {
                a = candidates[0];
                b = candidates[1];
                return true;
            }

            // Fallback: layers outside cullingMask, even if something lives on them.
            // Rendering doesn't change: we only add them to the mask, never remove.
            var fallback = candidates.Concat(renderedButEmpty).ToList();
            if (fallback.Count >= 2)
            {
                a = fallback[0];
                b = fallback[1];
                WinchCore.Log.Warn($"[SplitScreen] using occupied-but-unrendered layers {a} and {b}");
                return true;
            }

            a = b = -1;
            return false;
        }

        /// <summary>
        /// Copies the original action's service fields to the wrapper.
        /// The key one is actionLayer: with ActionLayer.NONE the input manager
        /// returns zero regardless of the actual stick position.
        /// Returns the layer to register the action with.
        /// </summary>
        private static ActionLayer CopyActionMetadata(DredgePlayerActionBase from, DredgePlayerActionBase to)
        {
            if (from == null)
            {
                WinchCore.Log.Warn("[SplitScreen] no original action to copy metadata from; defaulting to BASE");
                AccessTools.Field(typeof(DredgePlayerActionBase), "actionLayer")
                           .SetValue(to, ActionLayer.BASE);
                return ActionLayer.BASE;
            }

            string[] names =
            {
                "actionLayer", "evaluateWhenPaused", "allowPreholding",
                "priority", "showInControlArea", "showInTooltip"
            };
            foreach (var n in names)
            {
                var f = AccessTools.Field(typeof(DredgePlayerActionBase), n);
                if (f == null) { WinchCore.Log.Warn($"[SplitScreen] field {n} not found"); continue; }
                f.SetValue(to, f.GetValue(from));
            }

            var layer = (ActionLayer)AccessTools.Field(typeof(DredgePlayerActionBase), "actionLayer").GetValue(to);
            WinchCore.Log.Info($"[SplitScreen] copied action metadata, layer={layer}");
            return layer;
        }

        /// <summary>The second player's full input path, from stick to physics.</summary>
        public static string DiagnoseP2()
        {
            if (!IsActive) return "coop inactive";
            try
            {
                var gm = GameManager.Instance;
                var controller = Secondary.Controller;
                var action = AccessTools.Field(typeof(PlayerController), "moveAction")
                                        .GetValue(controller) as DredgePlayerActionTwoAxis;
                var rb = controller.GetComponent<Rigidbody>();

                Vector2 raw = CoopInput.Player2Bindings.Move.Value;
                Vector2 viaAction = action?.Value ?? Vector2.zero;
                Vector2 viaManager = action == null ? Vector2.zero : gm.Input.GetValue(action);
                var actionLayer = action == null
                    ? "null"
                    : AccessTools.Field(typeof(DredgePlayerActionBase), "actionLayer").GetValue(action).ToString();

                return $"raw={raw:F2} action={viaAction:F2} manager={viaManager:F2} | " +
                       $"layer={actionLayer} active={gm.Input.GetActiveActionLayer()} | " +
                       $"isPlaying={gm.IsPlaying} alive={Secondary.IsAlive} " +
                       $"moveAllowed={controller.IsMovementAllowed} mag={controller.InputMagnitude:F2} | " +
                       $"rb kinematic={(rb == null ? "?" : rb.isKinematic.ToString())} " +
                       $"vel={(rb == null ? 0f : rb.velocity.magnitude):F2}";
            }
            catch (Exception e)
            {
                return "diagnose failed: " + e.Message;
            }
        }

        /// <summary>
        /// P2's input path as fields for a CoopTrace record; same data as
        /// DiagnoseP2.
        /// </summary>
        public static IEnumerable<KeyValuePair<string, string>> TraceP2()
        {
            var r = new List<KeyValuePair<string, string>>();
            if (!IsActive) return r;
            try
            {
                var gm = GameManager.Instance;
                var controller = Secondary.Controller;
                var action = MoveActionField.GetValue(controller) as DredgePlayerActionTwoAxis;
                var rb = controller.GetComponent<Rigidbody>();
                string V(Vector2 v) => v.x.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "," +
                                       v.y.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
                void F(string k, string v) => r.Add(new KeyValuePair<string, string>(k, v));
                F("p2raw", V(CoopInput.Player2Bindings.Move.Value));
                F("p2act", V(action?.Value ?? Vector2.zero));
                F("p2mgr", V(action == null ? Vector2.zero : gm.Input.GetValue(action)));
                F("p2layer", action == null ? "null" : ActionLayerField.GetValue(action).ToString());
                F("layer", gm.Input.GetActiveActionLayer().ToString());
                F("play", gm.IsPlaying ? "1" : "0");
                F("alive2", Secondary.IsAlive ? "1" : "0");
                F("move2", controller.IsMovementAllowed ? "1" : "0");
                F("mag2", controller.InputMagnitude.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                F("kin2", rb == null ? "?" : rb.isKinematic ? "1" : "0");
            }
            catch (Exception e)
            {
                r.Add(new KeyValuePair<string, string>("p2err", e.Message.Replace(' ', '_')));
            }
            return r;
        }

        private static readonly System.Reflection.FieldInfo MoveActionField = AccessTools.Field(typeof(PlayerController), "moveAction");
        private static readonly System.Reflection.FieldInfo ActionLayerField = AccessTools.Field(typeof(DredgePlayerActionBase), "actionLayer");

        /// <summary>
        /// Context self-check: what the singletons return in each context, and
        /// what the clone remembered about itself in Awake. Called from our code,
        /// so it only proves the getter patch works; the CoopContext.Stats
        /// counters show how it works from game code.
        /// </summary>
        private static void LogContextSelfTest()
        {
            var gm = GameManager.Instance;
            Player asP1, asP2;
            PlayerCamera camP1, camP2;
            using (CoopContext.As(Seat.P1)) { asP1 = gm.Player; camP1 = gm.PlayerCamera; }
            using (CoopContext.As(Seat.P2)) { asP2 = gm.Player; camP2 = gm.PlayerCamera; }

            // The clone's PlayerController.PlayerRef, set in its Awake/Start.
            var refP2 = Secondary.Controller == null ? null : Secondary.Controller.PlayerRef;

            PlayerAbilityManager abP1, abP2;
            DredgeControlBindings ctlP1, ctlP2;
            using (CoopContext.As(Seat.P1)) { abP1 = gm.PlayerAbilities; ctlP1 = gm.Input.Controls; }
            using (CoopContext.As(Seat.P2)) { abP2 = gm.PlayerAbilities; ctlP2 = gm.Input.Controls; }
            string raw = $"raw fields: Player={(CoopSingletons.RawPlayer == Primary ? "P1" : "NOT P1")} " +
                         $"Camera={(CoopSingletons.RawCamera == PrimaryCamera ? "P1" : "NOT P1")} " +
                         $"Abilities={(CoopSingletons.RawAbilities == CoopAbilities.P1Manager ? "P1" : "NOT P1")} " +
                         $"corrections={CoopSingletons.Corrections}";
            string abil = $"abilities: as P1={(abP1 == CoopAbilities.P1Manager ? "P1" : "?")} " +
                          $"as P2={(abP2 == CoopAbilities.P2Manager ? "P2" : "?")} " +
                          $"map P1={CoopAbilities.MapCount(CoopAbilities.P1Manager)} P2={CoopAbilities.MapCount(CoopAbilities.P2Manager)}";
            string ctl = $"Controls: as P1={(ctlP1 == CoopInput.Vanilla ? "vanilla" : "?")} " +
                         $"as P2={(ctlP2 == CoopInput.Player2Bindings ? "P2 set" : "?")}";

            WinchCore.Log.Info(
                "[SplitScreen] context self-test:\n" +
                $"    as P1: Player={(asP1 == Primary ? "P1" : asP1 == Secondary ? "P2" : "?")} " +
                $"Camera={(camP1 == PrimaryCamera ? "P1" : camP1 == SecondaryCamera ? "P2" : "?")}\n" +
                $"    as P2: Player={(asP2 == Secondary ? "P2" : asP2 == Primary ? "P1" : "?")} " +
                $"Camera={(camP2 == SecondaryCamera ? "P2" : camP2 == PrimaryCamera ? "P1" : "?")}\n" +
                $"    clone PlayerController.PlayerRef={(refP2 == Secondary ? "P2 (own)" : refP2 == Primary ? "P1 (WRONG)" : "null")}\n" +
                "    " + raw + "\n" +
                "    " + abil + "\n" +
                "    " + ctl + "\n" +
                $"    {CoopContext.Stats.Snapshot()}");
        }

        /// <summary>
        /// Compares the two boats by every multiplier PlayerController.FixedUpdate
        /// builds thrust from. Values shared by both (PlayerStats, GameConfigData)
        /// are printed once: a difference can only come from what's on the
        /// instance itself.
        /// </summary>
        public static string CompareBoats()
        {
            if (!IsActive) return "coop inactive";
            try
            {
                var gm = GameManager.Instance;
                var stats = gm.PlayerStats;
                string shared =
                    $"shared: baseSpeed={gm.GameConfigData.BasePlayerSpeed:F2} " +
                    $"moveMod={stats.MovementSpeedModifier:F3} " +
                    $"monsterFactor={stats.AttachedMonsterMovementSpeedFactor:F3} " +
                    $"reverseGadget={stats.ReverseSpeedGadgetModifier:F3} " +
                    $"turnGadget={stats.TurningSpeedGadgetModifier:F3} " +
                    $"waveSteepness={gm.WaveController.Steepness:F3}";

                return shared + "\n    P1 " + DescribeBoat(Primary) + "\n    P2 " + DescribeBoat(Secondary);
            }
            catch (Exception e)
            {
                return "compare failed: " + e.Message;
            }
        }

        private static string DescribeBoat(Player p)
        {
            if (p == null) return "null";
            var c = p.Controller;
            if (c == null) return "no controller";
            var rb = c.GetComponent<Rigidbody>();

            float Field(string name)
            {
                var f = AccessTools.Field(typeof(PlayerController), name);
                return f == null ? float.NaN : Convert.ToSingle(f.GetValue(c));
            }

            return $"mag={c.InputMagnitude:F2} abilityMod={c.AbilitySpeedModifier:F3} " +
                   $"moveAllowed={c.IsMovementAllowed} autoMoving={c.IsAutoMoving} " +
                   $"baseMove={Field("_baseMovementModifier"):F3} baseReverse={Field("_baseReverseModifier"):F3} " +
                   $"baseTurn={Field("_baseTurnSpeed"):F3} defaultDrag={Field("defaultDrag"):F3} " +
                   $"deadzoneX={Field("deadzoneX"):F3} | " +
                   $"rb mass={(rb == null ? 0f : rb.mass):F2} drag={(rb == null ? 0f : rb.drag):F3} " +
                   $"angDrag={(rb == null ? 0f : rb.angularDrag):F3} " +
                   $"kinematic={(rb == null ? "?" : rb.isKinematic.ToString())} " +
                   $"vel={(rb == null ? 0f : rb.velocity.magnitude):F2} " +
                   $"scale={p.transform.lossyScale.x:F2}";
        }

        /// <summary>Diagnostics: what both Cinemachine rigs currently see.</summary>
        public static string DescribeRigs() => CoopCameraRouter.Describe(_p1Rig, _p2Rig);

        /// <summary>Diagnostics: what the singletons currently hold.</summary>
        public static string Describe()
        {
            var gm = GameManager.Instance;
            return $"GameManager.Player=\"{(gm?.Player == null ? "null" : gm.Player.name)}\" " +
                   $"Primary=\"{(Primary == null ? "null" : Primary.name)}\" " +
                   $"Secondary=\"{(Secondary == null ? "null" : Secondary.name)}\"";
        }
    }
}
