using System;
using System.Collections.Generic;
using UnityEngine;

namespace DredgeSplitScreen
{
    internal enum Seat : sbyte
    {
        P1 = 0,
        P2 = 1,
    }

    /// <summary>
    /// Stage 3: "which player the code is currently running as".
    ///
    /// GameManager.Player / PlayerCamera are singletons the game accesses
    /// in 334 and dozens of places respectively. Call sites can't be edited, so
    /// the getters themselves are made context-dependent (Patches.cs): in P2's context
    /// they return the second boat and its camera.
    ///
    /// Where the context comes from, by priority:
    ///   1. An explicit scope — Enter/Exit. It is opened by:
    ///      * lifecycle patches (CoopOwnership) — by component owner:
    ///        a component in P2's boat hierarchy runs as P2, in P1's boat as P1;
    ///      * Update patches of input actions — by binding set: an action of the
    ///        second gamepad runs its handlers as P2;
    ///      * clone activation — its Awake/OnEnable run as P2.
    ///   2. The default — whoever holds the shared full-screen UI:
    ///      while the second player has the catch grid or radial open, everything unowned
    ///      (shared UI, world) runs as P2. Otherwise — P1.
    ///
    /// The P1 default is deliberate: any code the context doesn't reach
    /// behaves exactly as in vanilla instead of failing.
    ///
    /// Everything is single-threaded: Unity calls game code from the main thread.
    /// </summary>
    internal static class CoopContext
    {
        // null — "no explicit scope, use the default".
        private static Seat? _current;
        private static readonly Stack<Seat?> Saved = new Stack<Seat?>(64);

        public static Seat Default => CoopInput.P2HasFocus ? Seat.P2 : Seat.P1;

        public static Seat Current => _current ?? Default;

        public static bool IsP2 => CoopBoat.IsActive && Current == Seat.P2;

        /// <summary>Whether an explicit scope is open (rather than the default).</summary>
        public static bool IsExplicit => _current.HasValue;

        /// <summary>
        /// Open a scope. seat == null — a scope without a context change (needed
        /// so that Exit always has a pair, even when the owner is unknown).
        /// </summary>
        public static void Enter(Seat? seat)
        {
            Saved.Push(_current);
            if (seat.HasValue) _current = seat;
            CoopFields.Reapply();
            if (seat == Seat.P2) Stats.EnteredP2++;
            else if (seat == Seat.P1) Stats.EnteredP1++;
            else Stats.EnteredNone++;
        }

        public static void Exit()
        {
            // An unbalanced Exit is a bug in the patches. Don't crash the game;
            // reset to the default and count it.
            if (Saved.Count == 0) { _current = null; Stats.Unbalanced++; CoopFields.Reapply(); return; }
            _current = Saved.Pop();
            CoopFields.Reapply();
        }

        /// <summary>using (CoopContext.As(Seat.P2)) { ... }</summary>
        public static Scope As(Seat seat)
        {
            Enter(seat);
            return new Scope();
        }

        public readonly struct Scope : IDisposable
        {
            public void Dispose() => Exit();
        }

        /// <summary>Reset — when co-op is turned off, and in case scopes leak.</summary>
        public static void Reset()
        {
            Saved.Clear();
            _current = null;
            Owners.Clear();
            CoopFields.Reapply();
        }

        // ------------------------------------------------------- owners

        // component instanceID -> owner (-1 — unowned). A cache: IsChildOf walks
        // the parents and is called on every Update of every boat component.
        private static readonly Dictionary<int, sbyte> Owners = new Dictionary<int, sbyte>(1024);

        private static readonly List<Transform> RootsP1 = new List<Transform>();
        private static readonly List<Transform> RootsP2 = new List<Transform>();

        // Roots added one at a time (AddRoot): canvases of the tooltip, cabin windows,
        // selection frame, etc. They live until ClearRoots — SetRoots (at co-op start)
        // must leave them alone, or P2's cabin windows end up unowned.
        private static readonly List<Transform> ExtraP1 = new List<Transform>();
        private static readonly List<Transform> ExtraP2 = new List<Transform>();

        public static void SetRoots(IEnumerable<Transform> p1, IEnumerable<Transform> p2)
        {
            RootsP1.Clear();
            RootsP2.Clear();
            foreach (var t in p1) if (t != null) RootsP1.Add(t);
            foreach (var t in p2) if (t != null) RootsP2.Add(t);
            Owners.Clear();
        }

        public static void ClearRoots()
        {
            RootsP1.Clear();
            RootsP2.Clear();
            ExtraP1.Clear();
            ExtraP2.Clear();
            Owners.Clear();
            Fixed.Clear();
        }

        /// <summary>
        /// An explicitly set owner — for components that aren't under a
        /// player's roots. P1's UIController sits on the shared GameCanvases root
        /// next to P2's copy: without this it was unowned and received P2's
        /// window events, losing DOCK from its window list.
        /// </summary>
        private static readonly Dictionary<int, Seat> Fixed = new Dictionary<int, Seat>();

        public static void SetOwner(Component c, Seat seat)
        {
            if (c == null) return;
            Fixed[c.GetInstanceID()] = seat;
            Owners.Remove(c.GetInstanceID());
        }

        /// <summary>Add a player root without resetting the others (early registration at co-op start).</summary>
        public static void AddRoot(Transform t, Seat seat)
        {
            if (t == null) return;
            (seat == Seat.P1 ? ExtraP1 : ExtraP2).Add(t);
            Owners.Clear();
        }

        /// <summary>All player roots (main ones and those added one at a time).</summary>
        public static IEnumerable<Transform> AllRoots()
        {
            foreach (var l in new[] { RootsP1, RootsP2, ExtraP1, ExtraP2 })
                foreach (var t in l) if (t != null) yield return t;
        }

        private static bool Under(Transform t, List<Transform> roots)
        {
            for (int i = 0; i < roots.Count; i++)
                if (roots[i] != null && t.IsChildOf(roots[i])) return true;
            return false;
        }

        /// <summary>Whose component: P1, P2, or null — unowned.</summary>
        public static Seat? OwnerOf(Component c)
        {
            if (c == null) return null;
            int id = c.GetInstanceID();
            if (Fixed.TryGetValue(id, out var fixedSeat)) return fixedSeat;
            if (Owners.TryGetValue(id, out var cached)) return cached < 0 ? (Seat?)null : (Seat)cached;

            sbyte owner = -1;
            var t = c.transform;
            if (Under(t, RootsP2) || Under(t, ExtraP2)) owner = (sbyte)Seat.P2;
            else if (Under(t, RootsP1) || Under(t, ExtraP1)) owner = (sbyte)Seat.P1;

            Owners[id] = owner;
            return owner < 0 ? (Seat?)null : (Seat)owner;
        }

        // --------------------------------------------------------- counters

        /// <summary>
        /// Counters over an observation window. Main purpose: prove that the
        /// getter redirection fires from game code at all: on Mono tiny
        /// auto-property getters can be inlined into the caller, and then
        /// the prefix is silently skipped. If calls happen in P2's context
        /// but RedirectedPlayer stays at zero, inlining has bypassed us.
        /// </summary>
        internal static class Stats
        {
            public static long EnteredP1, EnteredP2, EnteredNone, Unbalanced;
            public static long PlayerCallsP2, RedirectedPlayer;
            public static long CameraCallsP2, RedirectedCamera;
            public static long RedirectedControls, RedirectedAbilities;

            public static string Snapshot()
            {
                return $"scopes P1={EnteredP1} P2={EnteredP2} none={EnteredNone} unbalanced={Unbalanced} | " +
                       $"{CoopFields.Snapshot()} | " +
                       $"depth={Saved.Count} current={Current} default={Default}";
            }

            public static void Clear()
            {
                EnteredP1 = EnteredP2 = EnteredNone = Unbalanced = 0;
                PlayerCallsP2 = RedirectedPlayer = 0;
                CameraCallsP2 = RedirectedCamera = 0;
                RedirectedControls = RedirectedAbilities = 0;
            }
        }
    }
}
