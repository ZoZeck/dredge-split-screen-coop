using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// If P1 is docked when co-op turns on (the game loads at a dock,
    /// and F10 is almost always pressed there), P2's boat appears at THE SAME dock in a
    /// free slot, already moored (project owner's decision, 2026-12-06).
    ///
    /// Done the same way the game places the boat when loading a save
    /// (GameSceneInitializer.LoadPlayer): the boat goes to DockPOI.dockSlots[i],
    /// then Player.Dock(dock, i, …) on behalf of P2 — P2's dock UI
    /// comes up. The slot is the free one nearest to P1 (not the one P1
    /// is in). No free slot or P1 isn't docked — fall back to searching open water
    /// nearby (CoopBoat.FindSpawn).
    ///
    /// Runs a few frames after cloning — after the clone's Start
    /// and P2's input binding (CoopBoat.Tick).
    /// </summary>
    internal static class CoopStartDock
    {
        public static int DockedSlot = -1;

        public static void TryDockSecondary()
        {
            DockedSlot = -1;
            var p1 = CoopBoat.Primary; var p2 = CoopBoat.Secondary;
            RefreshColours(p2);
            if (p1 == null || p2 == null) return;

            // The co-op save remembers boat 2's dock — put it there.
            if (CoopBoatData.SavedDockId != null && TryDockAt(p1, p2, CoopBoatData.SavedDockId, CoopBoatData.SavedDockSlot)) return;
            if (!p1.IsDocked || p1.CurrentDock == null) return;

            DockPOI poi = null;
            foreach (var d in Object.FindObjectsOfType<DockPOI>(true))
                if (d.dock == p1.CurrentDock) { poi = d; break; }
            if (poi == null || poi.dockSlots == null || poi.dockSlots.Length == 0)
            {
                WinchCore.Log.Info($"[SplitScreen] start dock: no DockPOI for {p1.CurrentDock.name}");
                return;
            }

            // P1's slot is the nearest to P1's boat; P2's is the nearest to P1 among the rest (CoopRules).
            var slots = new System.Collections.Generic.List<(float x, float z)>();
            foreach (var t0 in poi.dockSlots) slots.Add(t0 == null ? (float.MaxValue, float.MaxValue) : (t0.position.x, t0.position.z));
            var (p1Slot, slot) = CoopRules.StartDockSlots(slots, p1.transform.position.x, p1.transform.position.z);
            if (slot < 0)
            {
                WinchCore.Log.Info($"[SplitScreen] start dock: {poi.name} has no free slot (P1 at {p1Slot}) — P2 stays in open water");
                return;
            }

            var t = poi.dockSlots[slot];
            var pos = new Vector3(t.position.x, p2.transform.position.y, t.position.z);
            // Bow faces like P1's relative to its slot (usually along the dock).
            var rot = Quaternion.LookRotation(Vector3.Dot(p1.transform.forward, poi.dockSlots[p1Slot].forward) >= 0f ? t.forward : -t.forward);
            var rb = p2.GetComponent<Rigidbody>();
            if (rb != null) { rb.velocity = Vector3.zero; rb.angularVelocity = Vector3.zero; rb.position = pos; rb.rotation = rot; }
            p2.transform.SetPositionAndRotation(pos, rot);

            using (CoopContext.As(Seat.P2))
                p2.Dock(poi.dock, slot, true);
            DockedSlot = slot;
            WinchCore.Log.Info($"[SplitScreen] start dock: P2 docked at {poi.name} slot {slot} (P1 at {p1Slot}) ({pos.x:F1},{pos.z:F1})");
        }

        /// <summary>Put boat 2 at its saved dock (if the slot is taken by boat 1 — the nearest free one).</summary>
        private static bool TryDockAt(Player p1, Player p2, string dockId, int wantSlot)
        {
            // include inactive ones too: a dock far from P1 is disabled by world culling
            DockPOI poi = null;
            foreach (var d in Object.FindObjectsOfType<DockPOI>(true))
                if (d.dock != null && d.dock.Data != null && d.dock.Data.Id == dockId) { poi = d; break; }
            if (poi == null || poi.dockSlots == null || poi.dockSlots.Length == 0)
            {
                WinchCore.Log.Warn($"[SplitScreen] start dock: saved P2 dock {dockId} not found");
                return false;
            }
            var slots = new System.Collections.Generic.List<(float x, float z)>();
            var occ = new System.Collections.Generic.List<bool>();
            foreach (var t0 in poi.dockSlots)
            {
                slots.Add(t0 == null ? (float.MaxValue, float.MaxValue) : (t0.position.x, t0.position.z));
                occ.Add(t0 != null && p1.IsDocked && CoopRules.SlotOccupied(t0.position.x, t0.position.z, true, p1.transform.position.x, p1.transform.position.z, false, false, 1.5f));
            }
            int want = wantSlot >= 0 && wantSlot < slots.Count ? wantSlot : 0;
            int slot = CoopRules.DockSlot(want, slots, occ, slots[want].x, slots[want].z);
            if (slot < 0) return false;
            var t = poi.dockSlots[slot];
            var pos = new Vector3(t.position.x, p2.transform.position.y, t.position.z);
            var rot = Quaternion.LookRotation(t.forward);
            var rb = p2.GetComponent<Rigidbody>();
            if (rb != null) { rb.velocity = Vector3.zero; rb.angularVelocity = Vector3.zero; rb.position = pos; rb.rotation = rot; }
            p2.transform.SetPositionAndRotation(pos, rot);
            using (CoopContext.As(Seat.P2)) p2.Dock(poi.dock, slot, true);
            DockedSlot = slot;
            WinchCore.Log.Info($"[SplitScreen] start dock: P2 docked at its saved dock {dockId} slot {slot} (wanted {wantSlot})");
            return true;
        }

        /// <summary>Boat 2's colours from its own data (after the save records are swapped).</summary>
        private static void RefreshColours(Player p2)
        {
            var cust = p2 != null ? p2.GetComponentInChildren<PlayerColorCustomizer>(true) : null;
            if (cust == null) return;
            try { using (CoopContext.As(Seat.P2)) AccessTools.Method(typeof(PlayerColorCustomizer), "RefreshBoatColors").Invoke(cust, null); }
            catch (System.Exception e) { WinchCore.Log.Warn($"[SplitScreen] start dock: P2 colours not refreshed: {e.Message}"); }
        }

    }
}
