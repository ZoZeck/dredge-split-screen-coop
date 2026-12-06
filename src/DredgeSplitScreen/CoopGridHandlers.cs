using System;
using HarmonyLib;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Режим действий сетки создаётся от имени владельца GridManager: обработчик
    /// подписывается на события при создании, и шина событий запоминает его
    /// владельцем текущее место (CoopEvents.AddPrefix).
    /// </summary>
    [HarmonyPatch(typeof(GridManager), "AddGridActionHandler")]
    internal static class CoopGridHandlers
    {
        private static void Prefix(GridManager __instance)
        {
            CoopContext.Enter(CoopBoat.IsActive ? CoopContext.OwnerOf(__instance) : null);
        }

        private static Exception Finalizer(Exception __exception)
        {
            CoopContext.Exit();
            return __exception;
        }
    }
}
