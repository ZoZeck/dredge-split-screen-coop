using HarmonyLib;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Осмотр места (буй у Большой Соли и т.п.) показывает сценку только
    /// осмотревшему (замечание владельца 2026-12-06).
    ///
    /// InspectPOIHandler.StartDialogue включает виртуальную камеру самого места
    /// (ConversationPOI.vCam, объект мира). Мир на общем слое — её подхватывали
    /// CinemachineBrain обеих камер, и второго игрока тоже уводило к бую.
    /// Камеры игроков различают виртуальные камеры по слою (CoopBoat.VcamLayer):
    /// перед включением камера места переводится на слой того, кто осматривает.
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
