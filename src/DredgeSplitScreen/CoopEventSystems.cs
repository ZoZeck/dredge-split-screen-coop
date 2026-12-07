using System;
using System.Reflection;
using HarmonyLib;
using InControl;
using UnityEngine;
using UnityEngine.EventSystems;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Свой EventSystem у каждого игрока — навигация по интерфейсу.
    ///
    /// Сетка инвентаря и прочие окна ходят по выбранному объекту EventSystem
    /// (GridCell.OnSelectUpdate -> SetSelectedGameObject), а ввод в него подаёт
    /// InControlInputModule. Игра не задаёт модулю ни устройство, ни действия —
    /// он читает InputManager.ActiveDevice, последний геймпад, которым что-то
    /// нажали. P2 трогал стик — его геймпад становился активным и вёл курсор в
    /// инвентаре P1.
    ///
    /// Что делается:
    ///   * у каждого модуля свой набор действий навигации (CoopUiActions),
    ///     привязанный к устройствам своего игрока: P1 — клавиатура и все
    ///     геймпады, кроме второго; P2 — только второй геймпад;
    ///   * второй EventSystem со своим модулем — на объекте под UIController_P2,
    ///     то есть во владении P2;
    ///   * EventSystem.current подменяется по местам (CoopFields): код интерфейса
    ///     P2 видит свой EventSystem и свой выбранный объект;
    ///   * EventSystem.Update выполняется от имени владельца (патч ниже), так что
    ///     второй EventSystem в свой Update сам становится текущим и обрабатывает
    ///     ввод; первый работает как в ванили.
    /// </summary>
    internal static class CoopEventSystems
    {
        public static EventSystem P1 { get; private set; }
        public static EventSystem P2 { get; private set; }

        private static InControlInputModule _m1;
        private static CoopUiActions _a1, _a2;
        private static GameObject _p2Object;
        private static bool _patched;

        public static void Setup(Transform p2Parent)
        {
            P1 = EventSystem.current != null ? EventSystem.current : Object.FindObjectOfType<EventSystem>();
            if (P1 == null) { WinchCore.Log.Warn("[SplitScreen] eventsystems: no EventSystem in scene"); return; }
            _m1 = P1.GetComponent<InControlInputModule>();
            if (_m1 == null) { WinchCore.Log.Warn($"[SplitScreen] eventsystems: \"{P1.name}\" has no InControlInputModule"); return; }

            PatchOnce();

            // P1: всё, кроме второго геймпада, плюс клавиатура
            _a1 = new CoopUiActions(keyboard: true);
            if (CoopInput.Player2Device != null) _a1.ExcludeDevices.Add(CoopInput.Player2Device);
            Apply(_m1, _a1);

            // P2: только второй геймпад
            _a2 = new CoopUiActions(keyboard: false);
            if (CoopInput.Player2Device != null) { _a2.IncludeDevices.Clear(); _a2.IncludeDevices.Add(CoopInput.Player2Device); }

            _p2Object = new GameObject("EventSystem_P2");
            _p2Object.SetActive(false);
            _p2Object.transform.SetParent(p2Parent, false);
            P2 = _p2Object.AddComponent<EventSystem>();
            P2.sendNavigationEvents = P1.sendNavigationEvents;
            P2.pixelDragThreshold = P1.pixelDragThreshold;
            var m2 = _p2Object.AddComponent<InControlInputModule>();
            m2.analogMoveThreshold = _m1.analogMoveThreshold;
            m2.moveRepeatFirstDuration = _m1.moveRepeatFirstDuration;
            m2.moveRepeatDelayDuration = _m1.moveRepeatDelayDuration;
            m2.allowMouseInput = false;      // мышь — у первого игрока
            m2.allowTouchInput = false;
            m2.focusOnMouseHover = false;
            m2.forceModuleActive = true;
            Apply(m2, _a2);
            _p2Object.SetActive(true);

            // EventSystem.current — по местам
            CoopFields.AddSlot("EventSystem.current",
                () => EventSystem.current,
                v => { if (v is EventSystem es && es != null && es.isActiveAndEnabled) EventSystem.current = es; },
                () => P2);

            WinchCore.Log.Info($"[SplitScreen] eventsystems: P1 \"{P1.name}\" navigation bound to P1 devices, P2 EventSystem created");
        }

        private static void Apply(InControlInputModule m, CoopUiActions a)
        {
            m.MoveAction = a.Move;
            m.SubmitAction = a.Submit;
            m.CancelAction = a.Cancel;
        }

        public static void Teardown()
        {
            if (_m1 != null) { _m1.MoveAction = null; _m1.SubmitAction = null; _m1.CancelAction = null; }
            if (P1 != null && P1.isActiveAndEnabled) EventSystem.current = P1;
            if (_p2Object != null) Object.Destroy(_p2Object);
            _a1?.Destroy(); _a2?.Destroy();
            _a1 = null; _a2 = null; _m1 = null; _p2Object = null; P1 = null; P2 = null;
        }

        // ------------------------------------------------------------ патч

        private static void PatchOnce()
        {
            if (_patched) return;
            _patched = true;
            var m = AccessTools.Method(typeof(EventSystem), "Update");
            if (m == null) { WinchCore.Log.Warn("[SplitScreen] eventsystems: EventSystem.Update not found"); return; }
            Loader.HarmonyInstance.Patch(m,
                prefix: new HarmonyMethod(typeof(CoopEventSystems), nameof(UpdatePrefix)),
                finalizer: new HarmonyMethod(typeof(CoopEventSystems), nameof(UpdateFinalizer)));
        }

        /// <summary>
        /// Общий интерфейс (меню паузы) листает только тот, кто его открыл
        /// (замечание владельца 2026-12-07: второй геймпад тоже ходил по меню паузы
        /// P1 — вторая рамка выбора и вторая подсказка; а пока паузу держал P2,
        /// меню слушало и геймпад P1). Пока фокус у P2, система событий P1 (она
        /// ведёт общий интерфейс) слушает геймпад P2; пока игра на паузе, своя
        /// система событий P2 не работает.
        /// </summary>
        public static void OnFocusChanged()
        {
            if (_m1 == null || _a1 == null || _a2 == null) return;
            Apply(_m1, CoopRules.SharedUiPad(CoopInput.P2HasFocus) == 1 ? _a2 : _a1);
        }

        private static bool SharedUiOwnedElsewhere(EventSystem es)
        {
            if (!ReferenceEquals(es, P2)) return false;
            var gm = GameManager.Instance;
            // экран настроек общий и без паузы — как на паузе (CoopPause.SettingsShown)
            return !CoopRules.OwnEventSystemRuns(1, gm != null && (gm.IsPaused || CoopPause.SettingsShown), CoopInput.P2HasFocus);
        }

        private static bool UpdatePrefix(EventSystem __instance)
        {
            bool skip = CoopBoat.IsActive && SharedUiOwnedElsewhere(__instance);
            UpdatePrefixScope(__instance);
            return !skip;
        }

        private static void UpdatePrefixScope(EventSystem __instance)
        {
            // Система событий каждого игрока — явно от его имени. Раньше у P1 область
            // была неявной: окна, открытые кнопками интерфейса P1 (карта, журнал…),
            // поднимали «ничьи» события, они доходили до P2 — у P2 пропадал интерфейс
            // и запирался ввод, пока окно P1 открыто (найдено автотестом 2026-12-06).
            // Общий интерфейс, отданный P2 (пауза), листает P2 — тогда от его имени.
            Seat? seat = null;
            if (CoopBoat.IsActive)
            {
                if (ReferenceEquals(__instance, P2)) seat = Seat.P2;
                else if (ReferenceEquals(__instance, P1)) seat = CoopInput.P2HasFocus ? Seat.P2 : Seat.P1;
            }
            CoopContext.Enter(seat);
        }

        private static Exception UpdateFinalizer(Exception __exception)
        {
            CoopContext.Exit();
            return __exception;
        }
    }

    /// <summary>
    /// Действия навигации по интерфейсу для одного игрока: крестовина и левый
    /// стик геймпада, для P1 ещё стрелки и WASD; подтвердить — A / Enter,
    /// отмена — B / Escape. Устройства игрока задаются IncludeDevices /
    /// ExcludeDevices набора.
    /// </summary>
    internal class CoopUiActions : PlayerActionSet
    {
        public readonly PlayerAction Left, Right, Up, Down, Submit, Cancel;
        public readonly PlayerTwoAxisAction Move;

        public CoopUiActions(bool keyboard)
        {
            Left = CreatePlayerAction("CoopUiLeft");
            Right = CreatePlayerAction("CoopUiRight");
            Up = CreatePlayerAction("CoopUiUp");
            Down = CreatePlayerAction("CoopUiDown");
            Submit = CreatePlayerAction("CoopUiSubmit");
            Cancel = CreatePlayerAction("CoopUiCancel");
            Move = CreateTwoAxisPlayerAction(Left, Right, Down, Up);

            Left.AddDefaultBinding(InputControlType.DPadLeft);   Left.AddDefaultBinding(InputControlType.LeftStickLeft);
            Right.AddDefaultBinding(InputControlType.DPadRight); Right.AddDefaultBinding(InputControlType.LeftStickRight);
            Up.AddDefaultBinding(InputControlType.DPadUp);       Up.AddDefaultBinding(InputControlType.LeftStickUp);
            Down.AddDefaultBinding(InputControlType.DPadDown);   Down.AddDefaultBinding(InputControlType.LeftStickDown);
            Submit.AddDefaultBinding(InputControlType.Action1);
            Cancel.AddDefaultBinding(InputControlType.Action2);

            if (keyboard)
            {
                Left.AddDefaultBinding(Key.LeftArrow);   Left.AddDefaultBinding(Key.A);
                Right.AddDefaultBinding(Key.RightArrow); Right.AddDefaultBinding(Key.D);
                Up.AddDefaultBinding(Key.UpArrow);       Up.AddDefaultBinding(Key.W);
                Down.AddDefaultBinding(Key.DownArrow);   Down.AddDefaultBinding(Key.S);
                Submit.AddDefaultBinding(Key.Return);
                Cancel.AddDefaultBinding(Key.Escape);
            }
        }
    }
}
