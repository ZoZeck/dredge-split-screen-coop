using System;
using System.Collections.Generic;
using HarmonyLib;
using InControl;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Подмена полей синглтонов при смене места — основной механизм контекста.
    ///
    /// Почему не префиксы на геттерах. Геттеры авто-свойств (три инструкции IL)
    /// Mono встраивает в вызывающий код мимо Harmony — не везде, но
    /// непредсказуемо. Последний случай: AbilityRadial.Awake прочитал
    /// GameManager.Input.Controls встроенно, и радиаль P2 получила кнопки
    /// ПЕРВОГО геймпада — открывалась от LB первого игрока и зависала.
    /// До этого так же обошли нас сеттеры set_Player / set_PlayerCamera и
    /// триггер TriggerGameUnloaded.
    ///
    /// Встроенный геттер читает ПОЛЕ. Значит, надёжно — подменять само поле:
    /// при переходе P1 -> P2 поля получают значения второго игрока, при обратном —
    /// возвращают значения первого. Переход отслеживает CoopContext: каждый
    /// Enter/Exit вызывает Reapply, а поля трогаются только при реальной смене
    /// места, не на каждую область.
    ///
    /// Подмена двусторонняя: уходя с места, текущее значение поля запоминается
    /// как значение этого места. Если код P2 что-то записал в поле (клон в Awake
    /// пишет себя в GameManager.Player встроенным сеттером), запись остаётся у
    /// P2 и не протекает к P1.
    ///
    /// Значение P2 берётся лениво из поставщика при первом переходе: интерфейс
    /// бинокля P2, например, появляется позже лодки. Пока поставщик отдаёт null,
    /// поле не подменяется.
    /// </summary>
    internal static class CoopFields
    {
        private sealed class Slot
        {
            public string Name;
            public Func<object> Get;
            public Action<object> Set;
            public Func<object> P2Provider;
            public object P1, P2;
            public bool P2Ready, Swapped;
            public string Key;   // "Тип.поле" — для поиска дублей
        }

        private static readonly List<Slot> Slots = new List<Slot>();
        private static Seat _applied = Seat.P1;
        private static bool _active;

        public static long Transitions { get; private set; }
        public static Seat Applied => _applied;
        public static bool Active => _active;

        // ------------------------------------------------------------ install

        public static void Install()
        {
            Uninstall();

            Add<GameManager, Player>("Player", () => GameManager.Instance, "<Player>k__BackingField",
                () => CoopBoat.Secondary);
            Add<GameManager, PlayerCamera>("PlayerCamera", () => GameManager.Instance, "<PlayerCamera>k__BackingField",
                () => CoopBoat.SecondaryCamera);
            Add<GameManager, PlayerAbilityManager>("PlayerAbilities", () => GameManager.Instance, "<PlayerAbilities>k__BackingField",
                () => CoopAbilities.P2Manager);
            // Свой пересчёт скорости, света и прочего — из своего инвентаря.
            Add<GameManager, PlayerStats>("PlayerStats", () => GameManager.Instance, "<PlayerStats>k__BackingField",
                () => CoopBoatData.P2Stats);
            Add<DredgeInputManager, DredgeControlBindings>("Controls", () => GameManager.Instance?.Input, "controls",
                () => CoopInput.Player2Bindings);
            // Иконки подсказок: у P2 всегда геймпад, его собственного стиля.
            AddValue<DredgeInputManager, BindingSourceType>("InputType", () => GameManager.Instance?.Input, "prevInputControlType",
                () => BindingSourceType.DeviceBindingSource);
            AddValue<DredgeInputManager, InputDeviceStyle>("DeviceStyle", () => GameManager.Instance?.Input, "prevInputDeviceStyle",
                () => CoopInput.Player2Device?.DeviceStyle ?? InputDeviceStyle.XboxOne);
            // Слой ввода и наборы действий — у каждого свои. DredgeInputManager.Update
            // обновляет только набор активного слоя: при общем слое P1, открыв
            // инвентарь, останавливал лодку P2. У P2 свой массив наборов (все
            // действия, созданные от его имени, регистрируются в нём) и свой слой;
            // его набор обновляет отдельный проход (Patches: InputUpdateP2Patch).
            // P2 при включении не у причала — его слой BASE.
            Add<DredgeInputManager, DredgePlayerActionSet[]>("ActionSets", () => GameManager.Instance?.Input, "playerActionSets",
                NewActionSets);
            AddValue<DredgeInputManager, ActionLayer>("ActionLayer", () => GameManager.Instance?.Input, "activeActionLayer",
                () => ActionLayer.BASE);
            AddValue<DredgeInputManager, ActionLayer>("CachedActionLayer", () => GameManager.Instance?.Input, "cachedActionLayer",
                () => ActionLayer.BASE);

            _applied = Seat.P1;
            _active = true;
            Transitions = 0;
            WinchCore.Log.Info($"[SplitScreen] fields: {Slots.Count} singleton fields swap per seat");
        }

        /// <summary>Вернуть поля первому игроку и забыть всё.</summary>
        public static void Uninstall()
        {
            if (_active && _applied == Seat.P2) Switch(Seat.P1);
            Slots.Clear();
            _active = false;
            _applied = Seat.P1;
            _p2Sets = null;
        }

        // ----------------------------------------------- страховка по полям

        /// <summary>Снимок всех полей объекта — до пробуждения копии интерфейса.</summary>
        public static Dictionary<System.Reflection.FieldInfo, object> Snapshot(object o)
        {
            var d = new Dictionary<System.Reflection.FieldInfo, object>();
            if (o == null) return d;
            for (var t = o.GetType(); t != null && t != typeof(UnityEngine.MonoBehaviour) && t != typeof(object); t = t.BaseType)
                foreach (var f in t.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public |
                                              System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly))
                {
                    try { d[f] = f.GetValue(o); } catch { }
                }
            return d;
        }

        /// <summary>
        /// Поля, которые пробуждение копии изменило, а подмены для них нет,
        /// становятся подменяемыми: значение P1 — что было до, P2 — что стало.
        /// Звать изнутри области P2 (подмены сейчас на месте P2).
        /// </summary>
        public static void AdoptChanges(object o, Dictionary<System.Reflection.FieldInfo, object> before, string reason)
        {
            if (o == null || before == null) return;
            foreach (var kv in before)
            {
                var f = kv.Key;
                object now;
                try { now = f.GetValue(o); } catch { continue; }
                bool same = f.FieldType.IsValueType ? Equals(now, kv.Value) : ReferenceEquals(now, kv.Value);
                if (same) continue;
                if (typeof(Delegate).IsAssignableFrom(f.FieldType)) continue;   // подписки на события — не состояние места
                string key = f.DeclaringType.Name + "." + f.Name;
                if (Slots.Exists(x => x.Key == key)) continue;

                var owner = o;
                var field = f;
                Slots.Add(new Slot
                {
                    Key = key,
                    Name = "Adopted." + key,
                    Get = () => field.GetValue(owner),
                    Set = v => field.SetValue(owner, v),
                    P2Provider = () => now,
                    P1 = kv.Value,
                    P2 = now,
                    P2Ready = true,
                    Swapped = _applied == Seat.P2,
                });
                WinchCore.Log.Info($"[SplitScreen] fields: adopted {key} ({reason}): P1={Describe(kv.Value)} P2={Describe(now)}");
            }
        }

        private static string Describe(object v)
        {
            if (v == null) return "null";
            if (v is UnityEngine.Object uo) return uo == null ? "destroyed" : uo.GetType().Name + " \"" + uo.name + "\"";
            return v.ToString();
        }

        /// <summary>
        /// Внешняя подмена: произвольные Get/Set — запись словаря SaveData,
        /// список улучшений и т.п. (CoopBoatData). Регистрировать после Install
        /// и до первого перехода в P2.
        /// </summary>
        public static void AddSlot(string name, Func<object> get, Action<object> set, Func<object> p2)
        {
            Slots.Add(new Slot { Name = name, Get = get, Set = set, P2Provider = p2 });
        }

        private static DredgePlayerActionSet[] _p2Sets;

        private static DredgePlayerActionSet[] NewActionSets()
        {
            if (_p2Sets != null) return _p2Sets;
            var p1 = GameManager.Instance?.Input == null ? null
                : AccessTools.FieldRefAccess<DredgeInputManager, DredgePlayerActionSet[]>("playerActionSets")(GameManager.Instance.Input);
            int n = p1?.Length ?? (int)ActionLayer.COUNT;
            _p2Sets = new DredgePlayerActionSet[n];
            for (int i = 0; i < n; i++) _p2Sets[i] = new DredgePlayerActionSet();
            return _p2Sets;
        }

        /// <summary>Поле-ссылка, регистрируемое после Install (этап 5: UI, GridManager).</summary>
        public static void AddField<TOwner, TField>(string name, Func<TOwner> owner, string field, Func<TField> p2)
            where TOwner : class where TField : class => Add(name, owner, field, p2);

        private static void Add<TOwner, TField>(string name, Func<TOwner> owner, string field, Func<TField> p2)
            where TOwner : class where TField : class
        {
            var r = AccessTools.FieldRefAccess<TOwner, TField>(field);
            Slots.Add(new Slot
            {
                Key = typeof(TOwner).Name + "." + field,
                Name = name,
                Get = () => { var o = owner(); return o == null ? null : r(o); },
                Set = v => { var o = owner(); if (o != null) r(o) = v as TField; },
                P2Provider = () => p2(),
            });
        }

        private static bool Same(object a, object b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            // Значимые типы и строки — по значению; ссылки на объекты — только тот же объект.
            var t = a.GetType();
            return (t.IsValueType || a is string) && t == b.GetType() && a.Equals(b);
        }

        /// <summary>Поле значимого типа (float, bool, int) — через скомпилированный доступ.</summary>
        public static void AddValueField<TOwner, TField>(string name, Func<TOwner> owner, string field, Func<TField> p2)
            where TOwner : class where TField : struct => AddValue(name, owner, field, p2);

        private static void AddValue<TOwner, TField>(string name, Func<TOwner> owner, string field, Func<TField> p2)
            where TOwner : class where TField : struct
        {
            var r = AccessTools.FieldRefAccess<TOwner, TField>(field);
            Slots.Add(new Slot
            {
                Key = typeof(TOwner).Name + "." + field,
                Name = name,
                Get = () => { var o = owner(); return o == null ? (object)null : r(o); },
                Set = v => { var o = owner(); if (o != null && v is TField t) r(o) = t; },
                P2Provider = () => p2(),
            });
        }

        // ---------------------------------------------------------- переходы

        /// <summary>Привести поля к текущему месту. Дёшево, если место не менялось.</summary>
        public static void Reapply()
        {
            if (!_active) return;
            var want = CoopContext.Current;
            if (want != _applied) Switch(want);
        }

        /// <summary>Сколько тиков Stopwatch ушло на переключения (для замера производительности).</summary>
        public static long SwitchTicks;

        private static void Switch(Seat to)
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            try { SwitchCore(to); }
            finally { SwitchTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0; }
        }

        private static void SwitchCore(Seat to)
        {
            foreach (var s in Slots)
            {
                try
                {
                    if (to == Seat.P2)
                    {
                        if (!s.P2Ready)
                        {
                            var v = s.P2Provider();
                            if (v == null || (v is UnityEngine.Object uo && uo == null)) continue;
                            s.P2 = v;
                            s.P2Ready = true;
                        }
                        s.P1 = s.Get();
                        // Одинаковые значения не переписываем: запись дороже сравнения.
                        if (!Same(s.P1, s.P2)) s.Set(s.P2);
                        s.Swapped = true;
                    }
                    else if (s.Swapped)
                    {
                        s.P2 = s.Get();
                        if (!Same(s.P2, s.P1)) s.Set(s.P1);
                        s.Swapped = false;
                    }
                }
                catch (Exception e)
                {
                    WinchCore.Log.Warn($"[SplitScreen] fields: swap {s.Name} failed: {e.Message}");
                }
            }
            _applied = to;
            Transitions++;
        }

        /// <summary>Значение поля у данного места — не трогая поля.</summary>
        public static object ValueFor(string name, Seat seat)
        {
            foreach (var s in Slots)
            {
                if (s.Name != name) continue;
                if (seat == _applied) return s.Get();
                return seat == Seat.P1 ? (s.Swapped ? s.P1 : s.Get()) : (s.P2Ready ? s.P2 : null);
            }
            return null;
        }

        public static string Snapshot()
        {
            int ready = 0;
            foreach (var s in Slots) if (s.P2Ready) ready++;
            return $"fields: applied={_applied} transitions={Transitions} p2Ready={ready}/{Slots.Count}";
        }
    }
}
