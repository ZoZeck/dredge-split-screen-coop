using System;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Шина событий: кто слышит событие и от чьего имени.
    ///
    /// GameEvents (86 событий) и ApplicationEvents (23) — глобальные. Их слушают
    /// и лодки, и UI, и мир. Без разводки каждое событие одного игрока слышали
    /// компоненты обоих: включил фонарь P1 — иконка загорается в полосе P2,
    /// бинокль P1 затемняет обе половины, открыл P1 инвентарь — реагирует
    /// интерфейс P2.
    ///
    /// Правило:
    ///   1. СОБЫТИЕ ИГРОКА (список LocalEvents — причал, умения, окна, слой
    ///      ввода, внешний вид лодки…), поднятое ЯВНО от имени игрока X, —
    ///      компоненты другого игрока его не слышат.
    ///   2. Всё остальное слышат все, но обработчик на компоненте игрока
    ///      выполняется от ИМЕНИ ЕГО ВЛАДЕЛЬЦА. Пример: смену дня поднимает
    ///      ничей TimeController — полоса P2 обрабатывает её как P2 и читает
    ///      свои данные.
    ///   Ничьи подписчики (мир, монстры, общий UI) всегда слышат всех, как в
    ///   ванили: монстр должен реагировать на гудок любой лодки.
    ///
    /// «Явно» — в CoopContext открыта область: жизненный цикл компонента
    /// игрока или его действие ввода. Событие игрока, поднятое неявно (ничьим
    /// кодом), доставляется всем: чьё оно — неизвестно.
    ///
    /// Почему не наоборот (всё фильтровать): сюжетные умения общие, а событие
    /// OnPlayerAbilitiesChanged поднимает действие игрока, сдавшего реликвию.
    /// Под фильтром лодка второго об открытом умении не узнала бы.
    ///
    /// Механика — префиксы на аксессорах add_/remove_ каждого события.
    /// Обработчик, чья цель — компонент, заменяется обёрткой, собранной через
    /// Expression под точный тип делегата. Аксессоры field-like событий
    /// содержат цикл CompareExchange, Mono их не встраивает — перехват
    /// надёжен. В отличие от методов-триггеров вида OnX?.Invoke(): те крошечные
    /// и встраиваются (так провалился первый перехват выхода в меню).
    /// </summary>
    internal static class CoopEvents
    {
        /// <summary>
        /// Подсказки: «ничей» запрос (общее меню без хозяина — настройки, пауза) показывает
        /// только панель того, кто ведёт общее меню (игровой тест 2026-12-07: две подсказки
        /// «Режим игры»).
        /// </summary>
        private static readonly HashSet<string> SharedUiEvents = new HashSet<string> { "OnUITooltipRequested", "OnUITooltipClearRequested" };

        /// <summary>События, которые принадлежат игроку, поднявшему их.</summary>
        private static readonly HashSet<string> LocalEvents = new HashSet<string>
        {
            // окна и режимы — у каждого свои
            "OnGameWindowToggled", "OnPopupWindowToggled", "OnTopUIToggleRequested",
            "OnMaintenanceModeToggled", "OnQuestGridViewChange", "OnDetailPopupShowChange",
            "OnUIWindowToggled", "OnDialogToggled", "OnUITooltipRequested", "OnUITooltipClearRequested",
            "OnInputActionLayerChanged",
            // сетка предметов — у каждого свой курсор и свой инвентарь
            "OnItemPickedUp", "OnItemPlaceComplete", "OnItemQuickMoved", "OnItemHoveredChanged",
            "OnItemRotated", "OnFocusedGridCellChanged", "OnItemRemovedFromCursor",
            "OnCanInstallHoveredItemChanged",
            // лодка и её состояние
            "OnPlayerDockedToggled", "OnHarvestModeToggled", "OnActivelyHarvestingChanged",
            "OnHarvestZoneBecomeActive", "OnPlayerInteractedWithPOI", "OnTeleportBegin", "OnTeleportComplete",
            "OnPlayerHitByMonster", "OnMonsterAttachedToPlayer", "OnPlayerEnteredOoze",
            "OnPlayerStatsChanged", "OnEquipmentDamageChanged", "OnPlayerDamageChanged",
            "OnUpgradesChanged", "OnBoatModelChanged", "OnIcebreakerEquipChanged",
            "OnFoghornStyleChanged", "OnBoatColorsChanged", "OnBoatBuntingChanged", "OnBoatFlagChanged",
            // умения
            "OnPlayerAbilitySelected", "OnPlayerAbilityToggled", "OnAbilityItemCycled",
            "OnRadialMenuShowingToggled",
            // разговор — у каждого свой (цель 6)
            "OnDialogueStarted", "OnDialogueCompleted",
            // маленькие уведомления сбоку — только тому, с кем случилось (решение владельца 2026-12-06)
            "OnNotificationTriggered",
        };

        private sealed class Entry
        {
            public Component Target;
            /// <summary>Владелец обработчика-«не компонента», определённый при подписке.</summary>
            public Seat? PlainOwner;
            public bool Local;
            public string Event;
        }

        // Исходный обработчик -> его обёртки. Стек: один обработчик бывает
        // подписан дважды, если OnEnable сработал без OnDisable.
        private static readonly Dictionary<Delegate, Stack<Delegate>> Wrappers =
            new Dictionary<Delegate, Stack<Delegate>>();

        private static readonly Dictionary<MethodBase, KeyValuePair<string, bool>> AccessorInfo =
            new Dictionary<MethodBase, KeyValuePair<string, bool>>();

        public static long Skipped, RanAsOwner, Wrapped;
        public static int PatchedEvents { get; private set; }

        // ------------------------------------------------------------ install

        public static void Install(Harmony harmony)
        {
            var addGeneric = typeof(CoopEvents).GetMethod(nameof(AddPrefix), BindingFlags.NonPublic | BindingFlags.Static);
            var removeGeneric = typeof(CoopEvents).GetMethod(nameof(RemovePrefix), BindingFlags.NonPublic | BindingFlags.Static);
            int ok = 0, failed = 0;

            foreach (var type in new[] { typeof(GameEvents), typeof(ApplicationEvents) })
            {
                foreach (var ev in type.GetEvents(BindingFlags.Public | BindingFlags.NonPublic |
                                                  BindingFlags.Instance | BindingFlags.Static))
                {
                    var add = ev.GetAddMethod(true);
                    var remove = ev.GetRemoveMethod(true);
                    if (add == null || remove == null) continue;
                    bool local = LocalEvents.Contains(ev.Name);
                    AccessorInfo[add] = new KeyValuePair<string, bool>(ev.Name, local);
                    AccessorInfo[remove] = new KeyValuePair<string, bool>(ev.Name, local);
                    try
                    {
                        var t = ev.EventHandlerType;
                        harmony.Patch(add, prefix: new HarmonyMethod(addGeneric.MakeGenericMethod(t)));
                        harmony.Patch(remove, prefix: new HarmonyMethod(removeGeneric.MakeGenericMethod(t)));
                        ok++;
                    }
                    catch (Exception e)
                    {
                        failed++;
                        WinchCore.Log.Warn($"[SplitScreen] events: {type.Name}.{ev.Name} not patched: {e.Message}");
                    }
                }
            }

            PatchedEvents = ok;
            var unknown = LocalEvents.Where(n => !AccessorInfo.Values.Any(v => v.Key == n)).ToArray();
            WinchCore.Log.Info(
                $"[SplitScreen] events: {ok} events routed ({LocalEvents.Count - unknown.Length} player-local), {failed} failed" +
                (unknown.Length > 0 ? $"; unknown local names: {string.Join(", ", unknown)}" : ""));
        }

        // ------------------------------------------------------------ patches

        // Аргумент аксессора меняется через ref value. Префикс обобщённый и
        // конструируется под тип делегата каждого события (MakeGenericMethod):
        // HarmonyX не пишет изменения __args обратно — это показала
        // самопроверка, поэтому нужен типизированный ref-параметр.
        // __originalMethod говорит, какое это событие.
        private static void AddPrefix<T>(ref T value, MethodBase __originalMethod) where T : class
        {
            if (!(value is Delegate handler) || handler.Target == null) return;
            var c = handler.Target as Component;
            Seat? plainOwner = null;
            if (c == null)
            {
                // Обработчики-классы, принадлежащие игроку: режимы действий
                // сетки (DefaultActionHandler и др.) создаёт GridManager игрока.
                // Без владельца обработчик P2 добавлял свои «Положить / Вращать /
                // Выбросить» в набор действий P1 — подсказки двоились, а геймпад
                // P2 управлял предметом P1.
                if (!(handler.Target is BaseGridModeActionHandler)) return;
                plainOwner = CoopBoat.IsActive ? CoopContext.Current : Seat.P1;
            }
            if (!AccessorInfo.TryGetValue(__originalMethod, out var info)) return;

            var wrapper = MakeWrapper(handler, new Entry { Target = c, PlainOwner = plainOwner, Local = info.Value, Event = info.Key });
            if (!(wrapper is T typed)) return;

            if (!Wrappers.TryGetValue(handler, out var stack))
                Wrappers[handler] = stack = new Stack<Delegate>();
            stack.Push(wrapper);
            value = typed;
            Wrapped++;
        }

        private static void RemovePrefix<T>(ref T value) where T : class
        {
            if (!(value is Delegate handler)) return;
            if (!Wrappers.TryGetValue(handler, out var stack) || stack.Count == 0) return;
            if (stack.Pop() is T typed) value = typed;
            if (stack.Count == 0) Wrappers.Remove(handler);
        }

        // ------------------------------------------------------------ dispatch

        /// <summary>
        /// -1 — не вызывать; 0 — вызвать как есть; 1 — вызвать в контексте
        /// владельца (после вызова — Exit).
        /// </summary>
        private static int Enter(Entry e)
        {
            if (!CoopBoat.IsActive) return 0;
            var owner = e.Target != null ? CoopContext.OwnerOf(e.Target) : e.PlainOwner;
            int? ctx = CoopContext.IsExplicit ? (int?)(int)CoopContext.Current : null;
            switch (CoopRules.EventRoute(owner == null ? (int?)null : (int)owner.Value, e.Local, ctx,
                                         SharedUiEvents.Contains(e.Event), CoopRules.SharedUiPad(CoopInput.P2HasFocus)))
            {
                case CoopRules.Route.Skip: Skipped++; return -1;
                case CoopRules.Route.AsIs: return 0;
            }
            if (ctx == null && e.Local && owner == Seat.P2) ReportImplicit(e.Event);
            CoopContext.Enter(owner);
            RanAsOwner++;
            return 1;
        }

        private static readonly Dictionary<string, int> ImplicitReports = new Dictionary<string, int>();

        /// <summary>
        /// Событие игрока поднято «ничьим» кодом (вне области игрока) — его слышат
        /// оба. Такие места — источник ошибок вида «P2 управляется кодом P1»:
        /// первые три случая на событие пишутся в журнал со стеком, чтобы их было
        /// видно в игре владельца.
        /// </summary>
        private static void ReportImplicit(string ev)
        {
            ImplicitReports.TryGetValue(ev, out int n);
            if (n >= 3) return;
            ImplicitReports[ev] = n + 1;
            var lines = Environment.StackTrace.Split('\n');
            var st = string.Join(" | ", lines.Skip(4).Take(8).Select(l => l.Trim()));
            WinchCore.Log.Warn($"[SplitScreen] events: player event {ev} raised outside any player scope (heard by both): {st}");
        }

        private static void Exit(int token)
        {
            if (token == 1) CoopContext.Exit();
        }

        private static readonly MethodInfo EnterMethod =
            typeof(CoopEvents).GetMethod(nameof(Enter), BindingFlags.NonPublic | BindingFlags.Static);
        private static readonly MethodInfo ExitMethod =
            typeof(CoopEvents).GetMethod(nameof(Exit), BindingFlags.NonPublic | BindingFlags.Static);

        // Фабрика обёрток на каждый тип делегата: компилируется один раз, а
        // подписок при загрузке сцены — тысячи.
        private static readonly Dictionary<Type, Func<Delegate, Entry, Delegate>> Factories =
            new Dictionary<Type, Func<Delegate, Entry, Delegate>>();

        private static Delegate MakeWrapper(Delegate handler, Entry entry)
        {
            try
            {
                var type = handler.GetType();
                if (!Factories.TryGetValue(type, out var factory))
                    Factories[type] = factory = BuildFactory(type);
                return factory(handler, entry);
            }
            catch (Exception e)
            {
                WinchCore.Log.Warn($"[SplitScreen] events: wrapper for {entry.Event} failed: {e.Message}");
                return null;
            }
        }

        /// <summary>
        /// (h, e) => (TDelegate)((a, b, ...) =>
        ///     { var t = Enter(e); if (t >= 0) try { ((TDelegate)h)(a, b, ...); } finally { Exit(t); } })
        /// </summary>
        private static Func<Delegate, Entry, Delegate> BuildFactory(Type type)
        {
            var h = Expression.Parameter(typeof(Delegate), "h");
            var e = Expression.Parameter(typeof(Entry), "e");
            var ps = type.GetMethod("Invoke").GetParameters()
                         .Select(p => Expression.Parameter(p.ParameterType, p.Name)).ToArray();

            var token = Expression.Variable(typeof(int), "t");
            var body = Expression.Block(
                new[] { token },
                Expression.Assign(token, Expression.Call(EnterMethod, e)),
                Expression.IfThen(
                    Expression.GreaterThanOrEqual(token, Expression.Constant(0)),
                    Expression.TryFinally(
                        Expression.Invoke(Expression.Convert(h, type), ps),
                        Expression.Call(ExitMethod, token))));

            var inner = Expression.Lambda(type, body, ps);
            return Expression.Lambda<Func<Delegate, Entry, Delegate>>(
                Expression.Convert(inner, typeof(Delegate)), h, e).Compile();
        }

        // ------------------------------------------------------- самопроверка

        /// <summary>
        /// Работает ли механизм шины: сконструированный обобщённый префикс с
        /// ref-параметром, переписывающий аргумент. Первая версия шины
        /// опиралась на __args, и самопроверка показала, что HarmonyX его
        /// обратно не пишет. Если и этот способ не работает — шина не
        /// ставится, и это видно в логе, а не молча.
        /// </summary>
        public static bool ArgsWriteBackWorks(Harmony harmony)
        {
            try
            {
                var target = typeof(CoopEvents).GetMethod(nameof(Probe), BindingFlags.NonPublic | BindingFlags.Static);
                var prefix = typeof(CoopEvents).GetMethod(nameof(ProbePrefix), BindingFlags.NonPublic | BindingFlags.Static)
                                               .MakeGenericMethod(typeof(string));
                harmony.Patch(target, prefix: new HarmonyMethod(prefix));
                string got = Probe("original");
                WinchCore.Log.Info($"[SplitScreen] events: ref-generic probe returned \"{got}\"");
                return got == "rewritten";
            }
            catch (Exception ex)
            {
                WinchCore.Log.Error($"[SplitScreen] events: ref-generic probe failed: {ex}");
                return false;
            }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static string Probe(string value) => value;

        private static void ProbePrefix<T>(ref T value) where T : class => value = "rewritten" as T;

        public static string Snapshot() =>
            $"events: wrapped={Wrapped} skipped={Skipped} ranAsOwner={RanAsOwner} live={Wrappers.Count}";
    }
}
