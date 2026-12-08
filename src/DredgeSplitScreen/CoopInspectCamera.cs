using HarmonyLib;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Inspecting a spot (the buoy near Greater Marrow etc.) shows the scene only
    /// to the player who inspected it (reported by the project owner, 2026-12-06).
    ///
    /// InspectPOIHandler.StartDialogue enables the spot's own virtual camera
    /// (ConversationPOI.vCam, a world object). The world is on the shared layer — it was picked up
    /// by both cameras' CinemachineBrain, and the second player was pulled to the buoy too.
    /// Player cameras tell virtual cameras apart by layer (CoopBoat.VcamLayer):
    /// before enabling, the spot's camera is moved to the inspecting player's layer.
    /// </summary>
    [HarmonyPatch(typeof(InspectPOIHandler), "StartDialogue")]
    internal static class CoopInspectCamera
    {
        private static readonly AccessTools.FieldRef<InspectPOIHandler, IConversationStarter> Starter =
            AccessTools.FieldRefAccess<InspectPOIHandler, IConversationStarter>("conversationStarter");

        private static void Prefix(InspectPOIHandler __instance)
        {
            if (!CoopBoat.IsActive) return;
            var vcam = Starter(__instance)?.VCam;
            if (vcam == null) return;
            var seat = CoopContext.OwnerOf(__instance) ?? CoopContext.Current;
            int layer = CoopBoat.VcamLayer(seat);
            if (layer < 0) return;
            foreach (var t in vcam.GetComponentsInChildren<UnityEngine.Transform>(true)) t.gameObject.layer = layer;
            WinchCore.Log.Info($"[SplitScreen] inspect: camera \"{vcam.name}\" for {seat} (layer {layer})");
        }
    }
}
