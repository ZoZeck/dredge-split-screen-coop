using UnityEngine;
using HarmonyLib;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Player.Awake ставит сам себя в GameManager.Player. Для клона это означало бы
    /// угон синглтона, поэтому записи блокируются (см. GameManagerSingletonPatches).
    /// Здесь — только диагностика.
    /// Имена методов строками: Awake/OnEnable приватные.
    /// </summary>
    [HarmonyPatch(typeof(Player), "Awake")]
    internal static class PlayerAwakePatch
    {
        private static void Postfix(Player __instance)
        {
            WinchCore.Log.Info($"[SplitScreen] Player.Awake -> GameObject \"{__instance.name}\"");

            // Клон пробуждается внутри Instantiate — дамп тогда не нужен.
            if (!CoopBoat.SuppressSingletonWrites)
                SplitScreenBehaviour.RequestDump("Player.Awake", 2f);
        }
    }

    [HarmonyPatch(typeof(PlayerCamera), "OnEnable")]
    internal static class PlayerCameraEnablePatch
    {
        private static void Postfix(PlayerCamera __instance)
        {
            WinchCore.Log.Info($"[SplitScreen] PlayerCamera.OnEnable -> GameObject \"{__instance.name}\"");
        }
    }

    /// <summary>
    /// Защита синглтонов: вторая лодка и её камера не должны подменять
    /// GameManager.Player / GameManager.PlayerCamera.
    /// </summary>
    [HarmonyPatch(typeof(GameManager), "set_Player")]
    internal static class GameManagerSetPlayerPatch
    {
        private static bool Prefix(Player value)
        {
            if (CoopBoat.SuppressSingletonWrites)
            {
                WinchCore.Log.Info($"[SplitScreen] blocked GameManager.Player <- \"{(value == null ? "null" : value.name)}\" (cloning)");
                return false;
            }
            if (CoopBoat.IsActive && value != CoopBoat.Primary)
            {
                WinchCore.Log.Info($"[SplitScreen] blocked GameManager.Player <- \"{(value == null ? "null" : value.name)}\" (coop active)");
                return false;
            }
            return true;
        }
    }

    /// <summary>
    /// Отсечение: ProcessCullable(cullable, isVisible, distanceIndex) гасит объект
    /// через GameObject.SetActive, а isVisible приходит из CullingGroup.IsVisible,
    /// то есть из фрустума ОДНОЙ камеры — первой. В сплит-скрине это гасит мир
    /// второму игроку всякий раз, когда первый отвернулся.
    ///
    /// Пока co-op активен, isVisible — по фрустумам обеих камер, а пояс дальности
    /// distanceIndex — от ближайшей лодки по исходным порогам игры
    /// (CoopCulling.DistanceBand, CoopRules.CullBand): у каждой лодки мир вокруг
    /// как в одиночной игре, сколько бы лодки ни разошлись.
    /// Обнулять targetCamera вместо этого НЕЛЬЗЯ — тогда IsVisible вернёт false
    /// для всего и мир погаснет целиком.
    ///
    /// Позиционное имя __1: ProcessCullable приватный, сигнатура
    /// Void(Cullable, Boolean, Int32).
    /// </summary>
    [HarmonyPatch(typeof(CullingBrain), "ProcessCullable")]
    internal static class CullingBrainProcessCullablePatch
    {
        private static void Prefix(Cullable __0, ref bool __1, ref int __2)
        {
            if (!CoopCulling.ForceVisible) return;
            __1 = CoopCulling.IsVisibleToEither(__0, __1);
            __2 = CoopCulling.DistanceBand(__0, __2);
        }
    }

    /// <summary>
    /// PlayerCamera.OnEnable пишет себя в GameManager.PlayerCamera. У клона
    /// OnEnable срабатывает внутри Instantiate (там работает SuppressSingletonWrites),
    /// но объект может включиться и позже — при первом же таком включении
    /// синглтон уехал бы на вторую камеру, и всё, что ходит через
    /// GameManager.PlayerCamera (рецентровка, режим стыковки, FOV ускорения,
    /// сглаживание укачивания), стало бы применяться к ригу второго игрока,
    /// а камера первого осталась бы без этого — ровно симптом
    /// «камера P2 верная, камера P1 сломана».
    /// </summary>
    [HarmonyPatch(typeof(GameManager), "set_PlayerCamera")]
    internal static class GameManagerSetPlayerCameraPatch
    {
        private static bool Prefix(PlayerCamera value)
        {
            if (CoopBoat.SuppressSingletonWrites)
            {
                WinchCore.Log.Info($"[SplitScreen] blocked GameManager.PlayerCamera <- \"{(value == null ? "null" : value.name)}\" (cloning)");
                return false;
            }
            if (CoopBoat.IsActive && value != null && value != CoopBoat.PrimaryCamera)
            {
                WinchCore.Log.Info($"[SplitScreen] blocked GameManager.PlayerCamera <- \"{value.name}\" (coop active)");
                return false;
            }
            return true;
        }
    }

    // Префиксов на геттерах GameManager.Player / PlayerCamera / PlayerAbilities
    // и DredgeInputManager.Controls больше нет: Mono встраивает такие геттеры
    // мимо Harmony. Вместо них — подмена самих полей при смене места
    // (CoopFields).

    /// <summary>
    /// Выбор умения — глобальное событие GameEvents.OnPlayerAbilitySelected,
    /// его слушают менеджер, панель и каждое умение ОБЕИХ лодок. Без разводки
    /// выбор одного игрока переключал бы умение и у другого.
    ///
    /// Менеджер P2 лежит на неактивном объекте и на событие не подписан, поэтому
    /// событие, поднятое в контексте P2, менеджер P1 переадресует ему.
    /// </summary>
    [HarmonyPatch(typeof(PlayerAbilityManager), "OnPlayerAbilitySelected")]
    internal static class PlayerAbilityManagerSelectedPatch
    {
        private static readonly System.Reflection.MethodInfo Self =
            AccessTools.Method(typeof(PlayerAbilityManager), "OnPlayerAbilitySelected");

        private static bool Prefix(PlayerAbilityManager __instance, AbilityData __0)
        {
            if (!CoopBoat.IsActive) return true;
            if (ReferenceEquals(__instance, CoopAbilities.P1Manager) && CoopContext.Current == Seat.P2)
            {
                var p2 = CoopAbilities.P2Manager;
                if (p2 != null) Self.Invoke(p2, new object[] { __0 });
                return false;
            }
            return true;
        }
    }

    /// <summary>
    /// «Радиаль открыта» — у каждого игрока свой флаг: поле
    /// UIController.&lt;IsShowingRadialMenu&gt;k__BackingField подменяется при смене
    /// места (CoopFields), так что обработчик и геттер в контексте P2 сами
    /// работают с флагом P2. Здесь — только чтение флагов обоих мест.
    ///
    /// Было: один флаг на двоих, а AbilityRadial.HideRadial начинается с его
    /// проверки, — радиаль P2 оставалась на экране без действий.
    /// </summary>
    internal static class CoopRadialState
    {
        /// <summary>Значение Time.timeScale, которое ставит открытая радиаль.</summary>
        public static float SlowTimeScale = -1f;

        // У каждого игрока свой UIController (этап 5) — флаг читается из него.
        private static readonly HarmonyLib.AccessTools.FieldRef<UIController, bool> Flag =
            HarmonyLib.AccessTools.FieldRefAccess<UIController, bool>("<IsShowingRadialMenu>k__BackingField");
        public static bool P1Showing => CoopSingletons.RawUiP1 != null && Flag(CoopSingletons.RawUiP1);
        public static bool P2Showing => CoopUi.P2Ui != null && Flag(CoopUi.P2Ui);

        public static void Reset() { SlowTimeScale = -1f; }

        public static void Log(string what, AbilityRadial r)
        {
            var owner = CoopContext.OwnerOf(r);
            var container = HarmonyLib.AccessTools.Field(typeof(AbilityRadial), "container")?.GetValue(r) as GameObject;
            var rt = r.transform as RectTransform;
            Winch.Core.WinchCore.Log.Info(
                $"[SplitScreen] radial {what}: owner={(owner?.ToString() ?? "none")} ctx={CoopContext.Current} " +
                $"explicit={CoopContext.IsExplicit} flags P1={P1Showing} P2={P2Showing} " +
                $"container={(container == null ? "?" : container.activeSelf.ToString())} " +
                $"x={(rt == null ? 0f : rt.position.x):F0} timeScale={Time.timeScale:F2}");
        }
    }

    /// <summary>
    /// Замедление при открытой радиали — общее для обоих, так и задумано
    /// (решение пользователя). Но ShowRadial/HideRadial ставят Time.timeScale
    /// каждая сама по себе: если открыты обе радиали и одна закрывается, её
    /// HideRadial вернул бы нормальную скорость, хотя второй игрок ещё в меню.
    /// Поэтому после закрытия замедление восстанавливается, пока открыта
    /// радиаль другого игрока. Заодно каждое открытие и закрытие пишется в лог.
    /// </summary>
    [HarmonyPatch(typeof(AbilityRadial), "ShowRadial")]
    internal static class RadialShowTimePatch
    {
        private static void Postfix(AbilityRadial __instance)
        {
            if (!CoopBoat.IsActive) return;
            if (Time.timeScale > 0f && Time.timeScale < 1f)
                CoopRadialState.SlowTimeScale = Time.timeScale;
            CoopRadialState.Log("show", __instance);
        }
    }

    [HarmonyPatch(typeof(AbilityRadial), "HideRadial")]
    internal static class RadialHideTimePatch
    {
        private static void Postfix(AbilityRadial __instance)
        {
            if (!CoopBoat.IsActive) return;
            CoopRadialState.Log("hide", __instance);
            if (CoopRadialState.SlowTimeScale <= 0f) return;
            bool otherOpen = CoopContext.Current == Seat.P2 ? CoopRadialState.P1Showing : CoopRadialState.P2Showing;
            if (otherOpen && Time.timeScale > CoopRadialState.SlowTimeScale)
                Time.timeScale = CoopRadialState.SlowTimeScale;
        }
    }

    /// <summary>
    /// Сохранение игры — всегда данными первого игрока, плюс файл-спутник лодки P2.
    ///
    /// SaveData пишется через BinaryFormatter целиком. Если сохранение случится,
    /// пока подставлены данные P2 (P2 причалил — игра сохраняется из его
    /// контекста), его трюм записался бы в сейв как трюм P1. Поэтому на время
    /// сохранения открывается явная область P1 — подмены возвращают значения
    /// первого игрока, — а после успешного сохранения пишется файл лодки P2.
    /// SaveGameFile и Save — не крошечные методы, Mono их не встраивает.
    /// </summary>
    [HarmonyPatch]
    internal static class SaveAsP1Patch
    {
        private static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(SaveManager), "SaveGameFile");
            yield return AccessTools.Method(typeof(SaveManager), "Save");
        }

        private static void Prefix(out bool __state)
        {
            __state = CoopBoat.IsActive;
            if (__state) CoopContext.Enter(Seat.P1);
        }

        private static System.Exception Finalizer(System.Exception __exception, bool __state)
        {
            if (!__state) return __exception;
            CoopContext.Exit();
            if (__exception == null) CoopBoatData.SaveSidecar();
            return __exception;
        }
    }

    /// <summary>
    /// Отчаливание завершается от имени владельца лодки.
    ///
    /// Player.Undock подписывает OnUndockSaveComplete на SaveManager.OnSaveComplete
    /// и сохраняет игру; SaveManager вызывает подписчиков синхронно, изнутри
    /// сохранения — а сохранение мод выполняет от имени P1 (SaveAsP1Patch). Поэтому
    /// событие «отчалил» (GameEvents.TogglePlayerDocked(null)), поднятое лодкой P2,
    /// уходило компонентам P1: у P2 контроллер не снимал заморозку физики с
    /// причала — лодка «выезжала не полностью» и застревала, а P1 у причала
    /// получал ложное «отчалил». Найдено в игре владельца 2026-12-06.
    /// </summary>
    [HarmonyPatch(typeof(Player), "OnUndockSaveComplete")]
    internal static class UndockAsOwnerPatch
    {
        private static void Prefix(Player __instance, out bool __state)
        {
            __state = CoopBoat.IsActive;
            if (!__state) return;
            var seat = CoopContext.OwnerOf(__instance) ?? (__instance == CoopBoat.Secondary ? Seat.P2 : Seat.P1);
            CoopContext.Enter(seat);
        }

        private static System.Exception Finalizer(System.Exception __exception, bool __state)
        {
            if (__state) CoopContext.Exit();
            return __exception;
        }
    }

    /// <summary>
    /// Наборы действий P2 обновляются отдельным проходом.
    ///
    /// DredgeInputManager.Update / LateUpdate обновляют ТРИ набора:
    /// постоянные SYSTEM и PERSISTENT — всегда, и набор активного слоя.
    /// Поля playerActionSets и activeActionLayer подменяются по местам
    /// (CoopFields), поэтому ванильный проход — это проход P1. Сразу после него
    /// те же наборы из массива P2 обновляются в контексте P2. Действия P1 при этом
    /// не обновляются дважды: они в другом массиве.
    ///
    /// Первая версия обновляла у P2 только активный набор — и кнопка инвентаря
    /// второго игрока не работала: вкладка регистрирует её в постоянном слое.
    /// </summary>
    internal static class InputP2Pass
    {
        private static readonly HarmonyLib.AccessTools.FieldRef<DredgeInputManager, DredgePlayerActionSet[]> Sets =
            HarmonyLib.AccessTools.FieldRefAccess<DredgeInputManager, DredgePlayerActionSet[]>("playerActionSets");

        private static bool _inside;

        internal static readonly HarmonyLib.AccessTools.FieldRef<DredgeInputManager, bool> Dirty =
            HarmonyLib.AccessTools.FieldRefAccess<DredgeInputManager, bool>("_isDirty");
        private static readonly HarmonyLib.AccessTools.FieldRef<DredgeInputManager, System.Action<DredgePlayerActionSet>> Changed =
            HarmonyLib.AccessTools.FieldRefAccess<DredgeInputManager, System.Action<DredgePlayerActionSet>>("OnPlayerActionSetChanged");

        public static void Run(DredgeInputManager im, bool late)
        {
            if (!CoopBoat.IsActive || _inside || im == null) return;
            // Пауза (общее меню) — действия P2 не обрабатываются: иначе его крестовина
            // открывала карту и энциклопедию за меню вместо навигации по нему
            // (замечание владельца 2026-12-07). Паузу снимает тот, кто поставил, —
            // через ванильный набор (CoopPause), он здесь не участвует.
            if (!CoopRules.PlayerInputRuns(1, GameManager.Instance != null && (GameManager.Instance.IsPaused || CoopPause.SettingsShown))) return;
            _inside = true;
            try
            {
                using (CoopContext.As(Seat.P2))
                {
                    var sets = Sets(im);
                    if (sets == null) return;
                    int active = (int)im.GetActiveActionLayer();
                    Step(sets, (int)ActionLayer.SYSTEM, late);
                    Step(sets, (int)ActionLayer.PERSISTENT, late);
                    if (active != (int)ActionLayer.SYSTEM && active != (int)ActionLayer.PERSISTENT)
                        Step(sets, active, late);

                    // Как в конце DredgeInputManager.Update: набор P2 изменился —
                    // сообщить подписчикам (панель подсказок P2). Флаг _isDirty
                    // у каждого места свой (слот CoopFields, ставит CoopPrompts).
                    if (!late && Dirty(im))
                    {
                        Dirty(im) = false;
                        Changed(im)?.Invoke(im.GetActiveActionSet());
                    }
                }
            }
            finally { _inside = false; }
        }

        private static void Step(DredgePlayerActionSet[] sets, int i, bool late)
        {
            if (i < 0 || i >= sets.Length || sets[i] == null) return;
            if (late) sets[i].LateUpdate(); else sets[i].Update();
        }
    }

    [HarmonyPatch(typeof(DredgeInputManager), "Update")]
    internal static class InputUpdateP2Patch
    {
        private static void Postfix(DredgeInputManager __instance) => InputP2Pass.Run(__instance, false);
    }

    [HarmonyPatch(typeof(DredgeInputManager), "LateUpdate")]
    internal static class InputLateUpdateP2Patch
    {
        private static void Postfix(DredgeInputManager __instance) => InputP2Pass.Run(__instance, true);
    }
}
