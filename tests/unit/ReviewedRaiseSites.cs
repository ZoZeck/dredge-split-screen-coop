namespace DredgeSplitScreen
{
    internal static partial class Program
    {
        /// <summary>Reviewed places outside components that raise player events (see docs/en/ownership.md).</summary>
        private static string[] ReviewedRaiseSites() => new string[]
        {
            // Item repair handler (not a component): called from a player's button press
            // (input action -> player context, CoopOwnership.ActionPrefix).
            "RepairActionHandler::RepairFocusedItem -> OnItemHoveredChanged",
            "RepairActionHandler::RepairFocusedItem -> OnPlayerDamageChanged",
            // Upgrade purchase: called from the player's upgrade window (button -> their event system).
            "SaveData::SetUpgradeOwned -> OnUpgradesChanged",
            // Quick transfer to storage: player input action.
            "StorageModeActionHandler::OnQuickTransferPressed -> OnItemQuickMoved",
            "StorageModeActionHandler::OnQuickTransferPressed -> OnNotificationTriggered",
            // "Sell all" at a merchant: player input action; the "sold" notification goes to them.
            "SellModeActionHandler::OnSellAllPressed -> OnNotificationTriggered",
            // Save write error: the mod writes the save on behalf of P1 (it is shared),
            // so the error notification goes to P1.
            "WindowsSaveStrategy::SaveData -> OnNotificationTriggered",
        };
    }
}
