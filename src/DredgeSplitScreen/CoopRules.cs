using System;
using System.Collections.Generic;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Co-op rules without Unity: just numbers and flags. Fast code tests check them
    /// (tests/unit, seconds, no game); the mod calls these same functions.
    /// Seats: 0 = P1, 1 = P2.
    /// </summary>
    internal static class CoopRules
    {
        // ------------------------------------------------ threats

        /// <summary>Event family: different kinds of one threat count as one.</summary>
        public static string ThreatFamily(string eventName)
        {
            if (eventName == null) return null;
            foreach (var p in new[] { "GhostBoat", "Waterspout", "MonsterRay", "Leviathan" })
                if (eventName.StartsWith(p, StringComparison.Ordinal)) return p;
            if (eventName.Contains("Whale")) return "Whale";
            return eventName;
        }

        /// <summary>
        /// Whether a player may roll a random event. Nearby boats share one event:
        /// if the partner has one running, don't roll; if both are free, P1 rolls for both.
        /// </summary>
        public static bool MayRollEvent(int me, bool boatsNear, bool otherHasEvent, bool p1CanRoll)
        {
            if (!boatsNear) return true;
            if (otherHasEvent) return false;
            if (me == 1 && p1CanRoll) return false;
            return true;
        }

        /// <summary>A random event is allowed: the same family isn't running for the partner; "Eyes" only for P1.</summary>
        public static bool RandomEventAllowed(int me, string family, string otherFamily, bool isEyeParticles)
        {
            if (me == 1 && isEyeParticles) return false;
            return otherFamily == null || otherFamily != family;
        }

        /// <summary>Direct start (world edge, story): near — one for both, apart — each their own.</summary>
        public static bool DirectEventAllowed(bool boatsNear, string family, string otherFamily)
        {
            if (!boatsNear) return true;
            return otherFamily == null || otherFamily != family;
        }

        /// <summary>Whom a location monster follows: the nearest boat; the target switches with a margin.</summary>
        public static int NearestSeat(int? previous, float d1, float d2, float hysteresis)
        {
            if (previous == null) return d2 < d1 ? 1 : 0;
            if (previous == 0 && d2 < d1 - hysteresis) return 1;
            if (previous == 1 && d1 < d2 - hysteresis) return 0;
            return previous.Value;
        }

        // ------------------------------------------------ rocks

        public enum RockAction { Keep, Show, Hide }

        /// <summary>
        /// Ghost rock: needed if needed by at least one (panic below threshold and
        /// no farther than max); appears only if both boats are at least min away (not
        /// in plain sight); disappears when nobody needs it and no camera sees it.
        /// </summary>
        public static RockAction GhostRock(bool showing, bool night, float sanity1, float sanity2, float threshold,
                                           float d1, float d2, float minDist, float maxDist, bool visibleToAnyCamera)
        {
            bool needed1 = sanity1 <= threshold && d1 <= maxDist;
            bool needed2 = sanity2 <= threshold && d2 <= maxDist;
            bool wanted = night && (needed1 || needed2);
            if (!showing && wanted && d1 >= minDist && d2 >= minDist) return RockAction.Show;
            if (showing && !wanted && !visibleToAnyCamera) return RockAction.Hide;
            return RockAction.Keep;
        }

        /// <summary>Glowing rocks: apart — by each player's own panic, near — for both if at least one needs it.</summary>
        public static (bool p1, bool p2) LoreGlow(bool want1, bool want2, bool boatsNear)
        {
            if (boatsNear) { bool any = want1 || want2; return (any, any); }
            return (want1, want2);
        }

        // ------------------------------------------------ weather

        /// <summary>World weather stays while it is possible for at least one player.</summary>
        public static bool WorldWeatherMayStay(bool permittedP1, bool permittedP2) => permittedP1 || permittedP2;

        // ------------------------------------------------ dock

        /// <summary>
        /// Dock slot: the one the game chose (nearest) if it is free; otherwise the
        /// free one nearest to the boat; no free slots — -1.
        /// </summary>
        public static int DockSlot(int chosen, IList<(float x, float z)> slots, IList<bool> occupied, float boatX, float boatZ)
        {
            if (chosen >= 0 && chosen < slots.Count && !occupied[chosen]) return chosen;
            int best = -1; float bestD = float.MaxValue;
            for (int i = 0; i < slots.Count; i++)
            {
                if (occupied[i]) continue;
                float d = Dist(slots[i].x, slots[i].z, boatX, boatZ);
                if (d < bestD) { bestD = d; best = i; }
            }
            return best;
        }

        /// <summary>Slot taken by the partner: their boat is in it (docked) or they are docking into it.</summary>
        public static bool SlotOccupied(float slotX, float slotZ, bool mateDocked, float mateX, float mateZ,
                                        bool mateDocking, bool mateTargetsThisSlot, float radius)
        {
            if (mateDocked && Dist(slotX, slotZ, mateX, mateZ) < radius) return true;
            return mateDocking && mateTargetsThisSlot;
        }

        /// <summary>
        /// Start at the dock (F10): P1's slot is the nearest to P1's boat; P2's is the one
        /// nearest to P1's slot among the rest. No other slot — -1.
        /// </summary>
        public static (int p1Slot, int p2Slot) StartDockSlots(IList<(float x, float z)> slots, float p1X, float p1Z)
        {
            int p1 = -1; float best = float.MaxValue;
            for (int i = 0; i < slots.Count; i++)
            {
                float d = Dist(slots[i].x, slots[i].z, p1X, p1Z);
                if (d < best) { best = d; p1 = i; }
            }
            if (p1 < 0) return (-1, -1);
            int p2 = -1; best = float.MaxValue;
            for (int i = 0; i < slots.Count; i++)
            {
                if (i == p1) continue;
                float d = Dist(slots[i].x, slots[i].z, slots[p1].x, slots[p1].z);
                if (d < best) { best = d; p2 = i; }
            }
            return (p1, p2);
        }

        // ------------------------------------------------ sleep

        /// <summary>
        /// A player chose to rest. Sleep happens only if the partner is already waiting and both
        /// are docked; otherwise the player starts waiting. Returns whether sleep happens.
        /// </summary>
        public static bool SleepRequest(int me, bool[] wants, bool meDocked, bool otherDocked)
        {
            int other = 1 - me;
            if (wants[other] && meDocked && otherDocked)
            {
                wants[0] = wants[1] = false;
                return true;
            }
            wants[me] = true;
            return false;
        }

        /// <summary>A pending sleep request is cleared if the waiting player left the dock.</summary>
        public static void SleepTick(bool[] wants, bool p1Docked, bool p2Docked)
        {
            if (wants[0] && !p1Docked) wants[0] = false;
            if (wants[1] && !p2Docked) wants[1] = false;
        }

        // ------------------------------------------------ UI

        /// <summary>
        /// Tooltip side: the game compares the cursor with Screen.width * 0.5; in co-op
        /// the screen width is replaced by twice the middle of the player's area (the middle
        /// of the half). Tooltip goes right if the cursor is left of the half's middle.
        /// </summary>
        public static float TooltipSplitWidth(float areaXMin, float areaXMax) => areaXMin + areaXMax;

        public static bool TooltipGoesRight(float cursorX, float areaXMin, float areaXMax) =>
            cursorX < TooltipSplitWidth(areaXMin, areaXMax) * 0.5f;

        /// <summary>Equal values are not rewritten when switching players (CoopFields).</summary>
        public static bool SameValue(object a, object b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            var t = a.GetType();
            return (t.IsValueType || a is string) && t == b.GetType() && a.Equals(b);
        }

        private static float Dist(float ax, float az, float bx, float bz)
        {
            float dx = ax - bx, dz = az - bz;
            return (float)Math.Sqrt(dx * dx + dz * dz);
        }
        // ------------------------------------------------------------ teleport

        /// <summary>The partner is closer than minGap to the teleport arrival point — the boat must be placed nearby.</summary>
        public static bool TeleportNeedsShift(float tx, float tz, float mateX, float mateZ, float minGap)
        {
            float dx = tx - mateX, dz = tz - mateZ;
            return dx * dx + dz * dz < minGap * minGap;
        }
        // ------------------------------------------------------------ saves

        /// <summary>Slot folder: single-player — saves/, co-op — saves-coop/ (next to it).</summary>
        public static string SaveDir(string root, bool coop) => root.TrimEnd('/', (char)92) + (coop ? "/saves-coop/" : "/saves/");

        /// <summary>Backup folder as the game builds it: "saves" → "backup-saves".</summary>
        public static string BackupDir(string saveDir) => saveDir.Replace("saves", "backup-saves");

        /// <summary>Boat 2 data file next to the co-op slot.</summary>
        public static string P2FileName(int slot) => $"dredge-save{slot}-p2.bin";

        /// <summary>DREDGE versions the mod is tested on. A new game version — co-op is off until the mod is updated.</summary>
        public static readonly string[] SupportedGameVersions = { "1.5.3" };

        public static bool GameVersionSupported(string version) =>
            version != null && System.Array.IndexOf(SupportedGameVersions, version.Trim()) >= 0;

        /// <summary>
        /// Boat 2 file format version. The file is an array: [0] version, [1] hold, [2] trawl,
        /// [3] upgrades, [4] boat variables; since version 2 — [5] dock, [6] slot.
        /// Rule for the future: new fields are only appended, the meaning of old ones
        /// never changes — then any mod version reads what it knows.
        /// </summary>
        public const int P2FormatVersion = 2;

        public enum P2File { Ok, Newer, Unreadable }

        /// <summary>
        /// Whether a boat 2 file with this version and field count can be read. A file newer than the mod
        /// (the player rolled the mod back) is read: fields this mod doesn't know are skipped.
        /// </summary>
        public static P2File P2FileStatus(object version, int fields)
        {
            if (!(version is int v) || v < 1 || fields < 5) return P2File.Unreadable;
            if (v >= 2 && fields < 7) return P2File.Unreadable;
            return v > P2FormatVersion ? P2File.Newer : P2File.Ok;
        }

        /// <summary>Whether the file has boat 2's dock and slot (since version 2).</summary>
        public static bool P2FileHasDock(object version, int fields) => version is int v && v >= 2 && fields >= 7;

        /// <summary>
        /// Copy of the boat 2 file next to it (why: unreadable — failed to read, the boat will be
        /// recreated; newer — from a newer mod version): the next save overwrites the file,
        /// and the boat's data must not be lost.
        /// </summary>
        public static string P2KeptCopyName(string p2File, string why, string stamp) =>
            p2File.EndsWith("-p2.bin") ? p2File.Substring(0, p2File.Length - 4) + $".{why}-{stamp}.bin" : p2File + $".{why}-{stamp}";

        /// <summary>
        /// Whether a co-op save may be written: with two players — only when both boats are
        /// docked; while there is no second boat (playing alone) — when your own is docked.
        /// </summary>
        public static bool CoopSaveAllowed(bool twoBoats, bool p1Docked, bool p2Docked) =>
            twoBoats ? p1Docked && p2Docked : p1Docked;

        /// <summary>Which boats are at sea — for the quit dialog.</summary>
        public static string BoatsAtSeaText(bool p1Docked, bool p2Docked, bool ru)
        {
            if (!p1Docked && !p2Docked) return ru ? "Обе лодки в море" : "Both boats are at sea";
            if (!p1Docked) return ru ? "Лодка 1 в море" : "Boat 1 is at sea";
            if (!p2Docked) return ru ? "Лодка 2 в море" : "Boat 2 is at sea";
            return ru ? "Обе лодки у причала" : "Both boats are docked";
        }

        /// <summary>The palette colour most different from the chosen one (boat 2 doesn't look like boat 1).</summary>
        public static int DistinctColour(List<(float r, float g, float b)> palette, int exclude)
        {
            if (palette == null || palette.Count == 0) return 0;
            var x = palette[Math.Max(0, Math.Min(exclude, palette.Count - 1))];
            int best = exclude == 0 && palette.Count > 1 ? 1 : 0; float bestD = -1f;
            for (int i = 0; i < palette.Count; i++)
            {
                if (i == exclude) continue;
                var c = palette[i];
                float d = (c.r - x.r) * (c.r - x.r) + (c.g - x.g) * (c.g - x.g) + (c.b - x.b) * (c.b - x.b);
                if (d > bestD) { bestD = d; best = i; }
            }
            return best;
        }

        // ------------------------------------------------ whose code (owners, events)

        /// <summary>How to deliver an event to a component subscriber.</summary>
        public enum Route { AsIs = 0, AsOwner = 1, Skip = -1 }

        /// <summary>
        /// Delivering an event to a subscriber (CoopEvents): owner — the subscriber's owner
        /// (null — nobody's: the world, shared UI), local — a player event, ctx — the
        /// explicit scope the event was raised in (null — "nobody's").
        /// A player event raised explicitly is not heard by the other player; everything else
        /// is heard by everyone, and a player component's handler runs as its owner.
        /// </summary>
        public static Route EventRoute(int? owner, bool local, int? ctx, bool sharedUi = false, int sharedSeat = 0)
        {
            if (owner == null) return Route.AsIs;
            // prompt of a shared menu (settings, pause — they have no owner): only for whoever is driving it
            if (ctx == null && sharedUi && owner != sharedSeat) return Route.Skip;
            if (ctx != null)
            {
                if (local && owner != ctx) return Route.Skip;
                if (owner == ctx) return Route.AsIs;
            }
            return Route.AsOwner;
        }

        /// <summary>
        /// Whose coroutine / async method / closure: the owner of the component in the
        /// this field; if there is none — whoever started it (owner of the component that
        /// called StartCoroutine), otherwise the explicit scope at start; otherwise nobody's.
        /// </summary>
        public static int? CoroutineSeat(int? thisOwner, int? starterOwner, int? ctxAtStart) =>
            thisOwner ?? starterOwner ?? ctxAtStart;

        // ------------------------------------------------ pause and shared UI

        /// <summary>Whether a player's actions (their input set) are processed: while paused — only P1's (the vanilla set, which also unpauses).</summary>
        public static bool PlayerInputRuns(int seat, bool paused) => seat == 0 || !paused;

        /// <summary>Whether a player's own selection system runs: not for P2 while the game is paused or the shared UI is handed to P2 (P1's system drives it).</summary>
        public static bool OwnEventSystemRuns(int seat, bool paused, bool p2HasFocus) => seat == 0 || !(paused || p2HasFocus);

        /// <summary>Whose gamepad drives the shared UI (P1's selection system): the one who has focus.</summary>
        public static int SharedUiPad(bool p2HasFocus) => p2HasFocus ? 1 : 0;

        // ------------------------------------------------ windows in a half

        /// <summary>
        /// Tutorial window offset from a step (full-screen canvas units) into the half:
        /// the same fraction of the half. Half width in its units is W/(2s), height H/s.
        /// </summary>
        public static (float x, float y) TutorialOffsetInHalf(float px, float py, float halfScale) =>
            halfScale <= 0f ? (px, py) : (px / (2f * halfScale), py / halfScale);

        /// <summary>
        /// Whether the player's dock screen may be rebuilt: the player is docked,
        /// the dock screen is open with no other windows, no conversation, and no show is pending.
        /// </summary>
        public static bool DockRebuildAllowed(bool docked, bool hasDock, bool onlyDockWindow, bool talking, bool showPending) =>
            docked && hasDock && onlyDockWindow && !talking && !showPending;

        /// <summary>
        /// Centre of the player's half on the shared full-screen canvas (game banners), in canvas
        /// units from its centre: P1 — the left quarter, P2 — the right.
        /// </summary>
        public static float BannerX(int seat, float canvasWidth) => (seat == 1 ? 1f : -1f) * canvasWidth / 4f;

        /// <summary>How far to shift the segment [a0, a1] so it fits entirely in [h0 + pad, h1 − pad]; doesn't fit — 0.</summary>
        public static float ClampShift(float a0, float a1, float h0, float h1, float pad)
        {
            if (a1 - a0 >= h1 - h0 - 2 * pad) return 0f;
            if (a0 < h0 + pad) return h0 + pad - a0;
            if (a1 > h1 - pad) return h1 - pad - a1;
            return 0f;
        }

        // ------------------------------------------------ co-op start

        /// <summary>
        /// Whether co-op can be assembled: the intro cutscene is over, cameras aren't blending,
        /// no conversation, buttons have appeared at the dock (they're missing until the intro
        /// conversation ends). At a dock without buttons, wait no longer than dockWaitLimit seconds.
        /// </summary>
        public static bool CoopStartReady(bool introPlayed, bool introPlaying, bool cameraBlending, bool dialogueRunning,
                                          bool docked, bool dockShowPending, int dockButtons, float playingFor, float dockWaitLimit = 8f)
        {
            if (!introPlayed || introPlaying || cameraBlending || dialogueRunning) return false;
            if (docked && playingFor < dockWaitLimit && (dockShowPending || dockButtons == 0)) return false;
            return true;
        }

        /// <summary>Show P2's top panel (compass, eye): visible for P1, not for P2, and P2 has no window open.</summary>
        public static bool TopPanelNeedsShow(bool p1Visible, bool p2Visible, bool p2WindowOpen) => p1Visible && !p2Visible && !p2WindowOpen;

        // ------------------------------------------------ world culling

        /// <summary>
        /// An object's distance band (like CullingGroup.GetDistance): index of the first
        /// threshold the object is closer than; beyond all of them — bounds.Length.
        /// Distance is from the nearest boat to the surface of the object's sphere: around each
        /// boat the world is as in single-player, however far apart the boats are.
        /// </summary>
        public static int CullBand(float distToBoat1, float distToBoat2, float radius, IList<float> bounds)
        {
            float d = Math.Max(0f, Math.Min(distToBoat1, distToBoat2) - radius);
            for (int i = 0; i < bounds.Count; i++)
                if (d < bounds[i]) return i;
            return bounds.Count;
        }

        // ------------------------------------------------ boat 2

        public enum Boat2Source { Saved = 0, CopyOfBoat1 = 1, NewBoat = 2 }

        /// <summary>Where boat 2 comes from: a boat 2 file exists — from it; otherwise, if "From single-player" was chosen with the "new boat" mark — a new one, otherwise a copy of boat 1.</summary>
        public static Boat2Source Boat2From(bool savedFileLoads, bool newBoatMark) =>
            savedFileLoads ? Boat2Source.Saved : newBoatMark ? Boat2Source.NewBoat : Boat2Source.CopyOfBoat1;
    }

    /// <summary>
    /// Queue with expiry: the notification player for asynchronous line
    /// completion (CoopNotifications). Entries older than maxAge are dropped.
    /// </summary>
    internal sealed class ExpiringQueue<T>
    {
        private readonly Queue<(T value, float at)> _q = new Queue<(T, float)>();
        private readonly float _maxAge;
        public ExpiringQueue(float maxAge) { _maxAge = maxAge; }
        public int Count => _q.Count;
        public void Enqueue(T value, float now) => _q.Enqueue((value, now));

        public bool TryDequeue(float now, out T value)
        {
            while (_q.Count > 0 && now - _q.Peek().at > _maxAge) _q.Dequeue();
            if (_q.Count == 0) { value = default; return false; }
            value = _q.Dequeue().value;
            return true;
        }
    }
}
