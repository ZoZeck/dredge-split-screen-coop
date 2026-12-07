using System;
using System.Collections.Generic;
using UnityEngine;

namespace DredgeSplitScreen
{
    internal enum Seat : sbyte
    {
        P1 = 0,
        P2 = 1,
    }

    /// <summary>
    /// Этап 3: «от чьего имени сейчас выполняется код».
    ///
    /// GameManager.Player / PlayerCamera — синглтоны, к которым игра обращается
    /// в 334 и десятках мест. Править места вызова нельзя, поэтому
    /// контекстно-зависимыми делаются сами геттеры (Patches.cs): в контексте P2
    /// они отдают вторую лодку и её камеру.
    ///
    /// Откуда берётся контекст, в порядке приоритета:
    ///   1. Явная область — Enter/Exit. Её ставят:
    ///      * патчи жизненного цикла (CoopOwnership) — по владельцу компонента:
    ///        компонент в иерархии лодки P2 работает как P2, лодки P1 — как P1;
    ///      * патчи Update действий ввода — по набору биндингов: действие
    ///        второго геймпада выполняет свои обработчики как P2;
    ///      * активация клона — его Awake/OnEnable идут как P2.
    ///   2. Значение по умолчанию — тот, кто держит общий полноэкранный UI:
    ///      пока сетку добычи или радиаль открыл второй игрок, всё ничьё
    ///      (общий UI, мир) работает как P2. В остальное время — P1.
    ///
    /// Значение по умолчанию P1 принципиально: любой код, до которого контекст
    /// не дотянулся, ведёт себя ровно как в ванили, а не падает.
    ///
    /// Всё однопоточное: Unity зовёт игровой код из главного потока.
    /// </summary>
    internal static class CoopContext
    {
        // null — «явной области нет, бери значение по умолчанию».
        private static Seat? _current;
        private static readonly Stack<Seat?> Saved = new Stack<Seat?>(64);

        public static Seat Default => CoopInput.P2HasFocus ? Seat.P2 : Seat.P1;

        public static Seat Current => _current ?? Default;

        public static bool IsP2 => CoopBoat.IsActive && Current == Seat.P2;

        /// <summary>Открыта ли явная область (а не значение по умолчанию).</summary>
        public static bool IsExplicit => _current.HasValue;

        /// <summary>
        /// Открыть область. seat == null — область без смены контекста (нужна,
        /// чтобы Exit всегда был парным, даже когда владелец не определён).
        /// </summary>
        public static void Enter(Seat? seat)
        {
            Saved.Push(_current);
            if (seat.HasValue) _current = seat;
            CoopFields.Reapply();
            if (seat == Seat.P2) Stats.EnteredP2++;
            else if (seat == Seat.P1) Stats.EnteredP1++;
            else Stats.EnteredNone++;
        }

        public static void Exit()
        {
            // Несбалансированный Exit — ошибка в патчах. Не роняем игру, а
            // сбрасываем к умолчанию и считаем.
            if (Saved.Count == 0) { _current = null; Stats.Unbalanced++; CoopFields.Reapply(); return; }
            _current = Saved.Pop();
            CoopFields.Reapply();
        }

        /// <summary>using (CoopContext.As(Seat.P2)) { ... }</summary>
        public static Scope As(Seat seat)
        {
            Enter(seat);
            return new Scope();
        }

        public readonly struct Scope : IDisposable
        {
            public void Dispose() => Exit();
        }

        /// <summary>Сброс — при выключении co-op и на случай утечки областей.</summary>
        public static void Reset()
        {
            Saved.Clear();
            _current = null;
            Owners.Clear();
            CoopFields.Reapply();
        }

        // ------------------------------------------------------- владельцы

        // instanceID компонента -> владелец (-1 — ничей). Кэш: IsChildOf идёт
        // по родителям, а вызывается на каждом Update каждого компонента лодки.
        private static readonly Dictionary<int, sbyte> Owners = new Dictionary<int, sbyte>(1024);

        private static readonly List<Transform> RootsP1 = new List<Transform>();
        private static readonly List<Transform> RootsP2 = new List<Transform>();

        // Корни, добавленные по одному (AddRoot): холсты подсказки, окон каюты,
        // рамки выбора и т.п. Живут до ClearRoots — SetRoots их не трогает.
        // Раньше SetRoots (установка владельцев при запуске коопа) стирал их, и
        // окна каюты P2 оставались «ничьими».
        private static readonly List<Transform> ExtraP1 = new List<Transform>();
        private static readonly List<Transform> ExtraP2 = new List<Transform>();

        public static void SetRoots(IEnumerable<Transform> p1, IEnumerable<Transform> p2)
        {
            RootsP1.Clear();
            RootsP2.Clear();
            foreach (var t in p1) if (t != null) RootsP1.Add(t);
            foreach (var t in p2) if (t != null) RootsP2.Add(t);
            Owners.Clear();
        }

        public static void ClearRoots()
        {
            RootsP1.Clear();
            RootsP2.Clear();
            ExtraP1.Clear();
            ExtraP2.Clear();
            Owners.Clear();
            Fixed.Clear();
        }

        /// <summary>
        /// Владелец, заданный явно, — для компонентов, которые не лежат под
        /// корнями игрока. UIController P1 висит на общем корне GameCanvases,
        /// рядом с копией P2: без этого он был «ничей» и получал события окон
        /// P2, теряя DOCK из своего списка окон.
        /// </summary>
        private static readonly Dictionary<int, Seat> Fixed = new Dictionary<int, Seat>();

        public static void SetOwner(Component c, Seat seat)
        {
            if (c == null) return;
            Fixed[c.GetInstanceID()] = seat;
            Owners.Remove(c.GetInstanceID());
        }

        /// <summary>Добавить корень игрока, не сбрасывая остальные (ранняя регистрация при запуске коопа).</summary>
        public static void AddRoot(Transform t, Seat seat)
        {
            if (t == null) return;
            (seat == Seat.P1 ? ExtraP1 : ExtraP2).Add(t);
            Owners.Clear();
        }

        /// <summary>Все корни игроков (основные и добавленные по одному).</summary>
        public static IEnumerable<Transform> AllRoots()
        {
            foreach (var l in new[] { RootsP1, RootsP2, ExtraP1, ExtraP2 })
                foreach (var t in l) if (t != null) yield return t;
        }

        private static bool Under(Transform t, List<Transform> roots)
        {
            for (int i = 0; i < roots.Count; i++)
                if (roots[i] != null && t.IsChildOf(roots[i])) return true;
            return false;
        }

        /// <summary>Чей компонент: P1, P2 или null — ничей.</summary>
        public static Seat? OwnerOf(Component c)
        {
            if (c == null) return null;
            int id = c.GetInstanceID();
            if (Fixed.TryGetValue(id, out var fixedSeat)) return fixedSeat;
            if (Owners.TryGetValue(id, out var cached)) return cached < 0 ? (Seat?)null : (Seat)cached;

            sbyte owner = -1;
            var t = c.transform;
            if (Under(t, RootsP2) || Under(t, ExtraP2)) owner = (sbyte)Seat.P2;
            else if (Under(t, RootsP1) || Under(t, ExtraP1)) owner = (sbyte)Seat.P1;

            Owners[id] = owner;
            return owner < 0 ? (Seat?)null : (Seat)owner;
        }

        // --------------------------------------------------------- счётчики

        /// <summary>
        /// Счётчики за окно наблюдения. Главное назначение — доказать, что
        /// подмена геттеров вообще срабатывает из игрового кода: на Mono
        /// крошечные геттеры авто-свойств могут встроиться в вызывающий метод,
        /// и тогда префикс молча обходится. Если в контексте P2 идут вызовы,
        /// а RedirectedPlayer стоит на нуле — значит, встраивание нас обошло.
        /// </summary>
        internal static class Stats
        {
            public static long EnteredP1, EnteredP2, EnteredNone, Unbalanced;
            public static long PlayerCallsP2, RedirectedPlayer;
            public static long CameraCallsP2, RedirectedCamera;
            public static long RedirectedControls, RedirectedAbilities;

            public static string Snapshot()
            {
                return $"scopes P1={EnteredP1} P2={EnteredP2} none={EnteredNone} unbalanced={Unbalanced} | " +
                       $"{CoopFields.Snapshot()} | " +
                       $"depth={Saved.Count} current={Current} default={Default}";
            }

            public static void Clear()
            {
                EnteredP1 = EnteredP2 = EnteredNone = Unbalanced = 0;
                PlayerCallsP2 = RedirectedPlayer = 0;
                CameraCallsP2 = RedirectedCamera = 0;
                RedirectedControls = RedirectedAbilities = 0;
            }
        }
    }
}
