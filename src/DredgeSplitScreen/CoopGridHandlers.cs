using System;
using HarmonyLib;

namespace DredgeSplitScreen
{
    /// <summary>
    /// The grid action handler is created on behalf of the GridManager's owner: the handler
    /// subscribes to events on creation, and the event bus records the current seat
    /// as its owner (CoopEvents.AddPrefix).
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
