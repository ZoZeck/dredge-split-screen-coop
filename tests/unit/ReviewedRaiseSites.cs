namespace DredgeSplitScreen
{
    internal static partial class Program
    {
        /// <summary>Разобранные места подъёма событий игрока вне компонентов (см. docs/ru/ownership.md).</summary>
        private static string[] ReviewedRaiseSites() => new string[]
        {
            // Обработчик ремонта предмета (не компонент): зовётся из нажатия игрока
            // (действие ввода -> контекст игрока, CoopOwnership.ActionPrefix).
            "RepairActionHandler::RepairFocusedItem -> OnItemHoveredChanged",
            "RepairActionHandler::RepairFocusedItem -> OnPlayerDamageChanged",
            // Покупка улучшения: зовётся из окна улучшений игрока (кнопка -> его система выбора).
            "SaveData::SetUpgradeOwned -> OnUpgradesChanged",
            // Быстрый перенос в хранилище: действие ввода игрока.
            "StorageModeActionHandler::OnQuickTransferPressed -> OnItemQuickMoved",
            "StorageModeActionHandler::OnQuickTransferPressed -> OnNotificationTriggered",
            // «Продать всё» у торговца: действие ввода игрока — уведомление «продано» ему.
            "SellModeActionHandler::OnSellAllPressed -> OnNotificationTriggered",
            // Ошибка записи сохранения: пишет сохранение мод от имени P1 (оно общее) —
            // уведомление об ошибке у P1.
            "WindowsSaveStrategy::SaveData -> OnNotificationTriggered",
        };
    }
}
