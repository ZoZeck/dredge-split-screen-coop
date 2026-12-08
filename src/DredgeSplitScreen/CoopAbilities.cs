using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Goal 4: separate abilities for each player.
    ///
    /// How the game does it:
    ///   Ability.Awake                -> PlayerAbilityManager.RegisterAbility
    ///   AbilityBarUI.OnCurrentPress* -> PlayerAbilityManager.Activate/DeactivateAbility
    ///   AbilityRadial (LB)           -> GameEvents.OnPlayerAbilitySelected
    ///
    /// PlayerAbilityManager is a singleton with a single "name -> Ability" dictionary, and
    /// RegisterAbility skips a name that's already taken. So the clone's light was silently
    /// dropped: "light" already held the first boat's light. And the ability
    /// button and LB are read by AbilityBarUI and AbilityRadial from the shared GameCanvas —
    /// only from the first gamepad.
    ///
    /// What is done here:
    ///   1. A second PlayerAbilityManager on an INACTIVE object: Awake doesn't
    ///      run, so it doesn't overwrite the singleton or re-register
    ///      console commands. Its methods still work — they're
    ///      plain methods over the dictionary. GameManager.PlayerAbilities in P2's
    ///      context returns it (Patches.cs), and the clone's abilities, waking as P2,
    ///      register in it.
    ///   2. Copies of AbilityBarUI and AbilityRadial for P2 in the same GameCanvas.
    ///      They wake in P2's context and create their actions from
    ///      GameManager.Input.Controls — which in P2's context returns the second
    ///      gamepad's set (Patches.cs). No rebinding needed.
    ///   3. Layout: all game Canvases are ScreenSpaceOverlay, not tied to a
    ///      camera, so each panel is squeezed along X into its half:
    ///      P1's panel — x/2, P2's panel — W/2 + x/2.
    ///
    /// Ability selection is split by patches in Patches.cs: a selection event is
    /// handled only by the manager, panel and ability of the player who raised it.
    /// </summary>
    [HarmonyPatch]
    internal static class CoopAbilities
    {
        public static PlayerAbilityManager P1Manager { get; private set; }
        public static PlayerAbilityManager P2Manager { get; private set; }

        private static GameObject _p2ManagerObject;

        /// <summary>Original panels — P1's ownership roots.</summary>
        public static readonly List<GameObject> P1UiRoots = new List<GameObject>();
        /// <summary>Panel copies — P2's ownership roots.</summary>
        public static readonly List<GameObject> P2UiRoots = new List<GameObject>();

        private struct SavedRect
        {
            public RectTransform Rt;
            public Vector3 Position;
            public Vector2 AnchorMin, AnchorMax, OffsetMin, OffsetMax, SizeDelta;
        }

        private static readonly List<SavedRect> MovedOriginals = new List<SavedRect>();

        /// <summary>The second player's spyglass UI — returned by UIController.SpyglassUI in P2's context.</summary>
        public static SpyglassUI P2Spyglass { get; private set; }

        private static readonly AccessTools.FieldRef<PlayerAbilityManager, List<AbilityData>> AbilityDatas =
            AccessTools.FieldRefAccess<PlayerAbilityManager, List<AbilityData>>("abilityDatas");
        private static readonly AccessTools.FieldRef<PlayerAbilityManager, Dictionary<string, Ability>> AbilityMap =
            AccessTools.FieldRefAccess<PlayerAbilityManager, Dictionary<string, Ability>>("abilityMap");

        /// <summary>
        /// Whether a component accepts an ability selection event: only if its
        /// owner matches the player the event was raised as. Unowned
        /// components (shared UI) accept everything, as in vanilla.
        /// </summary>
        public static bool AcceptsSelection(Component c)
        {
            if (!CoopBoat.IsActive || c == null) return true;
            var owner = CoopContext.OwnerOf(c);
            return owner == null || owner == CoopContext.Current;
        }

        public static int MapCount(PlayerAbilityManager m) => m == null ? -1 : AbilityMap(m)?.Count ?? -1;

        // ----------------------------------------------------------- manager

        /// <summary>Call BEFORE cloning so the clone's abilities register in it on their own.</summary>
        public static void CreateManager()
        {
            P1Manager = CoopSingletons.RawAbilities;
            if (P1Manager == null) throw new Exception("no PlayerAbilityManager in GameManager");

            _p2ManagerObject = new GameObject("PlayerAbilities_P2");
            _p2ManagerObject.SetActive(false);   // no Awake — see the class comment
            P2Manager = _p2ManagerObject.AddComponent<PlayerAbilityManager>();

            AbilityDatas(P2Manager) = new List<AbilityData>(AbilityDatas(P1Manager) ?? new List<AbilityData>());
            if (AbilityMap(P2Manager) == null) AbilityMap(P2Manager) = new Dictionary<string, Ability>();

            // Set the selected ability right away: Ability.Init (Start of the clone's abilities)
            // reads the selected ability's name from the manager and throws
            // NullReferenceException for every P2 ability if nothing is selected.
            // P2's manager Awake doesn't run (inactive object), so the initial
            // selection is P1's; after that P2 picks in the radial menu.
            AccessTools.Field(typeof(PlayerAbilityManager), "currentlySelectedAbilityData")
                ?.SetValue(P2Manager, P1Manager.CurrentlySelectedAbilityData);

            WinchCore.Log.Info(
                $"[SplitScreen] abilities: P2 manager created, {AbilityDatas(P2Manager).Count} ability datas copied, " +
                $"P1 map={MapCount(P1Manager)}");
        }

        /// <summary>
        /// Safety net: registers in P2's manager any clone abilities that didn't get there
        /// on wake. Returns how many were added.
        /// </summary>
        public static int RegisterCloneAbilities(GameObject cloneRoot)
        {
            if (P2Manager == null || cloneRoot == null) return 0;
            var map = AbilityMap(P2Manager);
            int added = 0;
            var names = new List<string>();

            using (CoopContext.As(Seat.P2))
            {
                foreach (var ability in cloneRoot.GetComponentsInChildren<Ability>(true))
                {
                    var data = ability.AbilityData;
                    if (data == null) continue;
                    string key = data.name.ToLower();
                    names.Add(key);
                    if (map.ContainsKey(key)) continue;
                    P2Manager.RegisterAbility(data, ability);
                    added++;
                }
            }

            WinchCore.Log.Info(
                $"[SplitScreen] abilities: P2 map={map.Count} (added now {added}); clone has: " +
                string.Join(", ", names.ToArray()));
            return added;
        }

        // ------------------------------------------------------------- panels

        public static void DuplicateUi()
        {
            var bar = Object.FindObjectOfType<AbilityBarUI>(true);
            var radial = Object.FindObjectOfType<AbilityRadial>(true);
            if (bar == null || radial == null)
            {
                WinchCore.Log.Warn($"[SplitScreen] abilities: UI not found (bar={bar != null} radial={radial != null})");
                return;
            }

            // If one panel is inside the other, copy only the outer one.
            P1UiRoots.Clear();
            P2UiRoots.Clear();
            MovedOriginals.Clear();
            Clips.Clear();

            var originals = new List<GameObject>();
            if (radial.transform.IsChildOf(bar.transform)) originals.Add(bar.gameObject);
            else if (bar.transform.IsChildOf(radial.transform)) originals.Add(radial.gameObject);
            else { originals.Add(bar.gameObject); originals.Add(radial.gameObject); }

            // The spyglass UI is a full-screen overlay in the shared Canvas. Without
            // its own copy, one player's spyglass darkens both halves.
            var spyglass = CoopSingletons.RawUi == null ? null : CoopSingletons.RawUi.SpyglassUI;
            if (spyglass != null && !originals.Any(o => spyglass.transform.IsChildOf(o.transform)))
                originals.Add(spyglass.gameObject);
            else if (spyglass == null)
                WinchCore.Log.Warn("[SplitScreen] abilities: SpyglassUI not found");

            foreach (var original in originals)
            {
                var copy = CloneAsP2(original);
                P1UiRoots.Add(original);
                P2UiRoots.Add(copy);
                WinchCore.Log.Info($"[SplitScreen] abilities: UI \"{PathOf(original.transform)}\" duplicated for P2");
            }

            // Instantiate doesn't retarget references outside the copied hierarchy:
            // the radial copy would point to the original bar.
            var barCopy = P2UiRoots.Select(g => g.GetComponentInChildren<AbilityBarUI>(true)).FirstOrDefault(x => x != null);
            var radialCopy = P2UiRoots.Select(g => g.GetComponentInChildren<AbilityRadial>(true)).FirstOrDefault(x => x != null);
            var barField = AccessTools.Field(typeof(AbilityRadial), "abilityBarUI");
            if (radialCopy != null && barCopy != null && barField != null &&
                ReferenceEquals(barField.GetValue(radialCopy), bar))
            {
                barField.SetValue(radialCopy, barCopy);
                WinchCore.Log.Info("[SplitScreen] abilities: P2 radial re-pointed to P2 bar");
            }

            P2Spyglass = P2UiRoots.Select(g => g.GetComponentInChildren<SpyglassUI>(true)).FirstOrDefault(x => x != null);

            Layout();
        }

        /// <summary>
        /// Copy under an inactive holder, then wake it in P2's context in the
        /// original's place — the same trick as for the boat clone.
        /// </summary>
        private static GameObject CloneAsP2(GameObject original)
        {
            var holder = new GameObject("CoopUiHolder");
            holder.SetActive(false);
            try
            {
                var copy = Object.Instantiate(original, holder.transform, false);
                copy.name = original.name + "_P2";
                using (CoopContext.As(Seat.P2))
                {
                    copy.transform.SetParent(original.transform.parent, false);
                    copy.transform.SetSiblingIndex(original.transform.GetSiblingIndex() + 1);
                }
                return copy;
            }
            finally
            {
                Object.Destroy(holder);
            }
        }

        /// <summary>
        /// Fit each panel into its half of the screen.
        ///
        /// Width-stretched ones (X anchors 0 to 1 — the full-screen spyglass
        /// overlay) are split by anchors: P1 gets 0..0.5, P2 — 0.5..1. The rest
        /// (ability bar, radial) are squeezed along X: P1 — x/2, P2 — W/2 + x/2.
        /// All game Canvases are ScreenSpaceOverlay, so position is in pixels.
        /// </summary>
        private static void Layout()
        {
            float half = Screen.width * 0.5f;
            MovedOriginals.Clear();

            foreach (var root in P1UiRoots)
            {
                var rt = root.transform as RectTransform;
                if (rt == null) continue;
                MovedOriginals.Add(new SavedRect
                {
                    Rt = rt, Position = rt.position,
                    AnchorMin = rt.anchorMin, AnchorMax = rt.anchorMax,
                    OffsetMin = rt.offsetMin, OffsetMax = rt.offsetMax, SizeDelta = rt.sizeDelta,
                });
                if (IsOverlay(root)) ClipToHalf(rt, Seat.P1, 0f);
                else if (IsStretched(rt)) rt.anchorMax = new Vector2(0.5f, rt.anchorMax.y);
                else rt.position = new Vector3(rt.position.x * 0.5f, rt.position.y, rt.position.z);
            }
            foreach (var root in P2UiRoots)
            {
                var rt = root.transform as RectTransform;
                if (rt == null) continue;
                // The copy took the original's place before it moved: use the original X.
                if (IsOverlay(root)) ClipToHalf(rt, Seat.P2, half);
                else if (IsStretched(rt)) rt.anchorMin = new Vector2(0.5f, rt.anchorMin.y);
                else rt.position = new Vector3(half + rt.position.x * 0.5f, rt.position.y, rt.position.z);
            }

            WinchCore.Log.Info(
                $"[SplitScreen] abilities: UI laid out into halves, screen width={Screen.width}, " +
                $"clipped overlays: {Clips.Count}");
        }

        /// <summary>
        /// Full-screen overlay — the spyglass. Its root is small, and the lenses are
        /// child images with their own size, so neither squeezing the root nor
        /// moving anchors affects it: P1's overlay would stay full
        /// screen and cover P2's half.
        /// </summary>
        private static bool IsOverlay(GameObject root) =>
            root != null && root.GetComponentInChildren<SpyglassUI>(true) != null;

        private struct Clip
        {
            public RectTransform Target, Container;
            public Transform OriginalParent;
            public int SiblingIndex;
        }

        private static readonly List<Clip> Clips = new List<Clip>();

        /// <summary>
        /// Clip the overlay to its half with a mask, without squeezing.
        ///
        /// The spyglass has two full-screen lenses, each already centered in its
        /// half: the left one with a crosshair, the right one without. Clipping gives P1
        /// the left lens with the crosshair exactly centered in their half. P2's copy is first
        /// shifted half a screen to the right — so P2 gets the same lens with the crosshair.
        /// </summary>
        private static void ClipToHalf(RectTransform rt, Seat seat, float shiftPx)
        {
            var parent = rt.parent;
            var go = new GameObject(seat == Seat.P1 ? "CoopClip_P1" : "CoopClip_P2",
                                    typeof(RectTransform), typeof(UnityEngine.UI.RectMask2D));
            var clip = (RectTransform)go.transform;
            clip.SetParent(parent, false);
            clip.SetSiblingIndex(rt.GetSiblingIndex());
            clip.anchorMin = new Vector2(seat == Seat.P1 ? 0f : 0.5f, 0f);
            clip.anchorMax = new Vector2(seat == Seat.P1 ? 0.5f : 1f, 1f);
            clip.pivot = new Vector2(0.5f, 0.5f);
            clip.offsetMin = Vector2.zero;
            clip.offsetMax = Vector2.zero;

            Clips.Add(new Clip { Target = rt, Container = clip, OriginalParent = parent, SiblingIndex = rt.GetSiblingIndex() });

            rt.SetParent(clip, true);
            if (shiftPx != 0f) rt.position = new Vector3(rt.position.x + shiftPx, rt.position.y, rt.position.z);
        }

        private static void RemoveClips()
        {
            for (int i = Clips.Count - 1; i >= 0; i--)
            {
                var c = Clips[i];
                if (c.Target != null && c.OriginalParent != null)
                {
                    c.Target.SetParent(c.OriginalParent, true);
                    c.Target.SetSiblingIndex(c.SiblingIndex);
                }
                if (c.Container != null) Object.Destroy(c.Container.gameObject);
            }
            Clips.Clear();
        }

        private static bool IsStretched(RectTransform rt)
        {
            if (rt == null) return false;
            // P1 may already be split — then anchorMax.x == 0.5 with anchorMin.x == 0.
            return Mathf.Approximately(rt.anchorMin.x, 0f) &&
                   (Mathf.Approximately(rt.anchorMax.x, 1f) || Mathf.Approximately(rt.anchorMax.x, 0.5f)) ||
                   Mathf.Approximately(rt.anchorMin.x, 0.5f) && Mathf.Approximately(rt.anchorMax.x, 1f);
        }

        /// <summary>
        /// The bar picks up the selected ability only in OnEnable (opening the
        /// inventory toggles the shared HUD container off and on, which is
        /// why P2's bar used to appear only after P1 opened the inventory).
        /// When the copy wakes, P2's manager has no selection yet — it appears
        /// later, from the radial's Start.
        /// So repeat exactly what the inventory does: turn P2's bar off and
        /// on once the selection exists.
        /// </summary>
        public static void InitP2Bar()
        {
            var bar = CoopUi.P2Canvas == null ? null : CoopUi.P2Canvas.GetComponentInChildren<AbilityBarUI>(true);
            if (bar == null) { WinchCore.Log.Warn("[SplitScreen] abilities: no P2 bar to init"); return; }

            try
            {
                using (CoopContext.As(Seat.P2))
                {
                    // P2 has its own layer (BASE) — the bar is shown according to it.
                    var layer = GameManager.Instance.Input.GetActiveActionLayer();
                    AccessTools.Method(typeof(AbilityBarUI), "OnInputActionLayerChanged")?.Invoke(bar, new object[] { layer });
                    var go = bar.gameObject;
                    go.SetActive(false);
                    go.SetActive(true);
                }
                var container = bar.transform.Find("Container");
                WinchCore.Log.Info($"[SplitScreen] abilities: P2 bar container active={(container == null ? "?" : container.gameObject.activeSelf.ToString())}");
                WinchCore.Log.Info($"[SplitScreen] abilities: P2 bar re-enabled, selected=" +
                                   $"{(P2Manager?.CurrentlySelectedAbilityData == null ? "none" : P2Manager.CurrentlySelectedAbilityData.name)}, " +
                                   $"active={bar.gameObject.activeInHierarchy}");
            }
            catch (Exception e)
            {
                WinchCore.Log.Warn($"[SplitScreen] abilities: P2 bar init failed: {e.Message}");
            }
        }

        // ----------------------------------------------------------- teardown

        public static void Teardown()
        {
            RemoveClips();
            foreach (var r in MovedOriginals)
            {
                if (r.Rt == null) continue;
                r.Rt.anchorMin = r.AnchorMin;
                r.Rt.anchorMax = r.AnchorMax;
                r.Rt.offsetMin = r.OffsetMin;
                r.Rt.offsetMax = r.OffsetMax;
                r.Rt.sizeDelta = r.SizeDelta;
                r.Rt.position = r.Position;
            }
            MovedOriginals.Clear();
            P2Spyglass = null;

            foreach (var go in P2UiRoots) if (go != null) Object.Destroy(go);
            P2UiRoots.Clear();
            P1UiRoots.Clear();

            if (_p2ManagerObject != null) Object.Destroy(_p2ManagerObject);
            _p2ManagerObject = null;
            P2Manager = null;
            P1Manager = null;
        }

        private static string PathOf(Transform t)
        {
            var parts = new List<string>();
            for (; t != null; t = t.parent) parts.Add(t.name);
            parts.Reverse();
            return string.Join("/", parts.ToArray());
        }

        // ------------------------------------------------ boost chimney smoke

        private static readonly AccessTools.FieldRef<BoostAbility, ParticleSystem.EmissionModule> ChimneyEmission =
            AccessTools.FieldRefAccess<BoostAbility, ParticleSystem.EmissionModule>("chimneyEmission");

        /// <summary>
        /// Boost caches the chimney smoke via GameManager.Player — i.e. the boat of
        /// whichever player's context the model-change event came in. P1's boost could
        /// grab P2's chimney: P1's boost smoke came out of P2's chimney, and after
        /// co-op teardown (death, exit) Update threw every frame on the destroyed
        /// boat's chimney. The chimney must always be
        /// that of the ability owner's boat.
        /// </summary>
        [HarmonyPostfix, HarmonyPatch(typeof(BoostAbility), "OnBoatModelChanged")]
        private static void BoostChimneyPostfix(BoostAbility __instance)
        {
            try
            {
                var boat = __instance == null ? null : __instance.GetComponentInParent<Player>();
                if (boat == null || boat.BoatModelProxy == null || boat.BoatModelProxy.ChimneySmoke == null) return;
                ChimneyEmission(__instance) = boat.BoatModelProxy.ChimneySmoke.emission;
            }
            catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] boost chimney: {e.Message}"); }
        }
    }
}
