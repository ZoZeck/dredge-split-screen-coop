using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// A dock slot taken by one player is not available to the other
    /// (project owner's decision, 2026-12-06): they dock at another slot of the same
    /// port.
    ///
    /// In the game DockPOIHandler.OnPressBegin takes the slot nearest to the boat
    /// (VectorUtils.GetClosestIndex over DockPOI.dockSlots) and drives the boat there
    /// on autopilot. Here, after the choice, we check whether the slot is taken by
    /// the partner — their boat is there or they are already docking there. If
    /// taken, the nearest free one is picked and the autopilot target is moved
    /// the same way the game does it. No free slots — docking is cancelled.
    /// </summary>
    [HarmonyPatch(typeof(DockPOIHandler), "OnPressBegin")]
    internal static class CoopDockSlots
    {
        public const float OccupiedRadius = 1.5f;

        private static readonly AccessTools.FieldRef<DockPOIHandler, int> SlotIndex = AccessTools.FieldRefAccess<DockPOIHandler, int>("targetDockSlotIndex");
        private static readonly AccessTools.FieldRef<DockPOIHandler, DockPOI> TargetPoi = AccessTools.FieldRefAccess<DockPOIHandler, DockPOI>("targetDockPOI");
        private static readonly AccessTools.FieldRef<DockPOIHandler, bool> InProgress = AccessTools.FieldRefAccess<DockPOIHandler, bool>("isDockingInProgress");
        private static readonly AccessTools.FieldRef<DockPOIHandler, Vector2> TargetPos = AccessTools.FieldRefAccess<DockPOIHandler, Vector2>("targetDockPos");
        private static readonly AccessTools.FieldRef<DockPOIHandler, Vector3> TargetRot = AccessTools.FieldRefAccess<DockPOIHandler, Vector3>("targetDockRotation");
        private static readonly System.Action<DockPOIHandler> Cancel =
            AccessTools.MethodDelegate<System.Action<DockPOIHandler>>(AccessTools.Method(typeof(DockPOIHandler), "CancelDockingAttempt"));

        /// <summary>For tests: the slot each player is docking / docked at.</summary>
        public static readonly int[] LastSlot = { -1, -1 };

        private static void Postfix(DockPOIHandler __instance)
        {
            if (!CoopBoat.IsActive) return;
            var poi = TargetPoi(__instance);
            int idx = SlotIndex(__instance);
            if (poi == null || poi.dockSlots == null || idx < 0) return;

            var me = OwnerOf(__instance);
            var mate = me == Seat.P1 ? CoopBoat.Secondary : CoopBoat.Primary;
            var myBoat = me == Seat.P1 ? CoopBoat.Primary : CoopBoat.Secondary;
            if (mate == null || myBoat == null) return;

            var slots = new System.Collections.Generic.List<(float x, float z)>();
            var occupied = new System.Collections.Generic.List<bool>();
            for (int i = 0; i < poi.dockSlots.Length; i++)
            {
                var t = poi.dockSlots[i];
                slots.Add(t == null ? (float.MaxValue, float.MaxValue) : (t.position.x, t.position.z));
                occupied.Add(Occupied(poi, i, mate));
            }
            int best = CoopRules.DockSlot(idx, slots, occupied, myBoat.transform.position.x, myBoat.transform.position.z);
            if (best == idx) { LastSlot[(int)me] = idx; return; }

            if (best < 0)
            {
                for (int i = 0; i < poi.dockSlots.Length; i++)
                {
                    var sp = poi.dockSlots[i].position; var dd = mate.transform.position - sp; dd.y = 0f;
                    var mh = mate.GetComponentInChildren<DockPOIHandler>(true);
                    WinchCore.Log.Info($"[SplitScreen] dock:   slot {i} @({sp.x:F1},{sp.z:F1}) mateDist={dd.magnitude:F1} mateDocked={mate.IsDocked} mateHandler={(mh == null ? "none" : $"{InProgress(mh)}/{(TargetPoi(mh) == poi)}/{SlotIndex(mh)}")} mate={mate.name}@{CoopContext.OwnerOf(mate)}");
                }
                WinchCore.Log.Info($"[SplitScreen] dock: {me} — all {poi.dockSlots.Length} slots of {poi.name} taken by partner, docking cancelled");
                Cancel(__instance);
                LastSlot[(int)me] = -1;
                return;
            }

            // Same as what OnPressBegin does for the chosen slot.
            var slot = poi.dockSlots[best];
            SlotIndex(__instance) = best;
            TargetPos(__instance) = new Vector2(slot.position.x, slot.position.z);
            var rot = __instance.transform.rotation;
            bool forward = Quaternion.Angle(rot, Quaternion.LookRotation(slot.forward)) < Quaternion.Angle(rot, Quaternion.LookRotation(slot.forward * -1f));
            TargetRot(__instance) = forward ? slot.forward : slot.forward * -1f;
            myBoat.Controller.SetAutoMoveTarget(slot);
            myBoat.Controller.SetAutoRotateTarget(TargetRot(__instance));
            LastSlot[(int)me] = best;
            WinchCore.Log.Info($"[SplitScreen] dock: {me} slot {idx} of {poi.name} is taken by partner -> slot {best}");
        }

        private static Seat OwnerOf(DockPOIHandler h) =>
            CoopContext.OwnerOf(h) ?? (h.GetComponentInParent<Player>() == CoopBoat.Secondary ? Seat.P2 : Seat.P1);

        /// <summary>The slot is taken by the partner: their boat is there or they are docking there.</summary>
        private static bool Occupied(DockPOI poi, int i, Player mate)
        {
            var slot = poi.dockSlots[i];
            if (slot == null) return true;
            var h = mate.GetComponentInChildren<DockPOIHandler>(true);
            bool docking = h != null && InProgress(h);
            return CoopRules.SlotOccupied(slot.position.x, slot.position.z, mate.IsDocked, mate.transform.position.x, mate.transform.position.z,
                                          docking, docking && TargetPoi(h) == poi && SlotIndex(h) == i, OccupiedRadius);
        }
    }
}
