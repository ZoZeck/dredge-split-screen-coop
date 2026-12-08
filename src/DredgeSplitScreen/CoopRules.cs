using System;
using System.Collections.Generic;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Правила коопа без Unity: только числа и флаги. Их проверяют быстрые
    /// тесты кодом (tests/unit, секунды, без игры); мод зовёт эти же функции.
    /// Места (Seat) — 0 = P1, 1 = P2.
    /// </summary>
    internal static class CoopRules
    {
        // ------------------------------------------------ угрозы

        /// <summary>Семья события: разные виды одной угрозы считаются одной.</summary>
        public static string ThreatFamily(string eventName)
        {
            if (eventName == null) return null;
            foreach (var p in new[] { "GhostBoat", "Waterspout", "MonsterRay", "Leviathan" })
                if (eventName.StartsWith(p, StringComparison.Ordinal)) return p;
            if (eventName.Contains("Whale")) return "Whale";
            return eventName;
        }

        /// <summary>
        /// Пробовать ли игроку случайное событие. Лодки рядом делят одно событие:
        /// у напарника идёт — не пробуем; оба свободны — пробует P1 за двоих.
        /// </summary>
        public static bool MayRollEvent(int me, bool boatsNear, bool otherHasEvent, bool p1CanRoll)
        {
            if (!boatsNear) return true;
            if (otherHasEvent) return false;
            if (me == 1 && p1CanRoll) return false;
            return true;
        }

        /// <summary>Случайное событие допустимо: та же семья не идёт у напарника; «Глаза» только у P1.</summary>
        public static bool RandomEventAllowed(int me, string family, string otherFamily, bool isEyeParticles)
        {
            if (me == 1 && isEyeParticles) return false;
            return otherFamily == null || otherFamily != family;
        }

        /// <summary>Прямой запуск (край мира, сюжет): рядом — одно на двоих, порознь — у каждого своё.</summary>
        public static bool DirectEventAllowed(bool boatsNear, string family, string otherFamily)
        {
            if (!boatsNear) return true;
            return otherFamily == null || otherFamily != family;
        }

        /// <summary>За кем идёт монстр места: ближайшая лодка, цель меняется с запасом.</summary>
        public static int NearestSeat(int? previous, float d1, float d2, float hysteresis)
        {
            if (previous == null) return d2 < d1 ? 1 : 0;
            if (previous == 0 && d2 < d1 - hysteresis) return 1;
            if (previous == 1 && d1 < d2 - hysteresis) return 0;
            return previous.Value;
        }

        // ------------------------------------------------ камни

        public enum RockAction { Keep, Show, Hide }

        /// <summary>
        /// Камень-призрак: нужен, если нужен хотя бы одному (паника ниже порога и
        /// не дальше max); появляется, только если обе лодки не ближе min (не на
        /// глазах); исчезает, когда не нужен никому и не виден ни одной камере.
        /// </summary>
        public static RockAction GhostRock(bool showing, bool night, float sanity1, float sanity2, float threshold,
                                           float d1, float d2, float minDist, float maxDist, bool visibleToAnyCamera)
        {
            bool needed1 = sanity1 <= threshold && d1 <= maxDist;
            bool needed2 = sanity2 <= threshold && d2 <= maxDist;
            bool wanted = night && (needed1 || needed2);
            if (!showing && wanted && d1 >= minDist && d2 >= minDist) return RockAction.Show;
            if (showing && !wanted && !visibleToAnyCamera) return RockAction.Hide;
            return RockAction.Keep;
        }

        /// <summary>Светящиеся камни: порознь — по своей панике, рядом — у обоих, если нужно хотя бы одному.</summary>
        public static (bool p1, bool p2) LoreGlow(bool want1, bool want2, bool boatsNear)
        {
            if (boatsNear) { bool any = want1 || want2; return (any, any); }
            return (want1, want2);
        }

        // ------------------------------------------------ погода

        /// <summary>Мировая погода остаётся, пока возможна хотя бы у одного.</summary>
        public static bool WorldWeatherMayStay(bool permittedP1, bool permittedP2) => permittedP1 || permittedP2;

        // ------------------------------------------------ причал

        /// <summary>
        /// Место у причала: выбранное игрой (ближайшее), если оно свободно; иначе
        /// ближайшее свободное к лодке; свободных нет — -1.
        /// </summary>
        public static int DockSlot(int chosen, IList<(float x, float z)> slots, IList<bool> occupied, float boatX, float boatZ)
        {
            if (chosen >= 0 && chosen < slots.Count && !occupied[chosen]) return chosen;
            int best = -1; float bestD = float.MaxValue;
            for (int i = 0; i < slots.Count; i++)
            {
                if (occupied[i]) continue;
                float d = Dist(slots[i].x, slots[i].z, boatX, boatZ);
                if (d < bestD) { bestD = d; best = i; }
            }
            return best;
        }

        /// <summary>Место занято напарником: его лодка на месте (у причала) или он туда причаливает.</summary>
        public static bool SlotOccupied(float slotX, float slotZ, bool mateDocked, float mateX, float mateZ,
                                        bool mateDocking, bool mateTargetsThisSlot, float radius)
        {
            if (mateDocked && Dist(slotX, slotZ, mateX, mateZ) < radius) return true;
            return mateDocking && mateTargetsThisSlot;
        }

        /// <summary>
        /// Старт у причала (F10): место P1 — ближайшее к его лодке; P2 — ближайшее
        /// к месту P1 из остальных. Нет другого места — -1.
        /// </summary>
        public static (int p1Slot, int p2Slot) StartDockSlots(IList<(float x, float z)> slots, float p1X, float p1Z)
        {
            int p1 = -1; float best = float.MaxValue;
            for (int i = 0; i < slots.Count; i++)
            {
                float d = Dist(slots[i].x, slots[i].z, p1X, p1Z);
                if (d < best) { best = d; p1 = i; }
            }
            if (p1 < 0) return (-1, -1);
            int p2 = -1; best = float.MaxValue;
            for (int i = 0; i < slots.Count; i++)
            {
                if (i == p1) continue;
                float d = Dist(slots[i].x, slots[i].z, slots[p1].x, slots[p1].z);
                if (d < best) { best = d; p2 = i; }
            }
            return (p1, p2);
        }

        // ------------------------------------------------ сон

        /// <summary>
        /// Игрок выбрал отдых. Сон идёт, только если напарник уже ждёт и оба у
        /// причала; иначе игрок встаёт в ожидание. Возвращает, идёт ли сон.
        /// </summary>
        public static bool SleepRequest(int me, bool[] wants, bool meDocked, bool otherDocked)
        {
            int other = 1 - me;
            if (wants[other] && meDocked && otherDocked)
            {
                wants[0] = wants[1] = false;
                return true;
            }
            wants[me] = true;
            return false;
        }

        /// <summary>Ожидание сна снимается, если ждущий ушёл от причала.</summary>
        public static void SleepTick(bool[] wants, bool p1Docked, bool p2Docked)
        {
            if (wants[0] && !p1Docked) wants[0] = false;
            if (wants[1] && !p2Docked) wants[1] = false;
        }

        // ------------------------------------------------ интерфейс

        /// <summary>
        /// Сторона подсказки: игра сравнивает курсор с Screen.width * 0.5; в коопе
        /// вместо ширины экрана — удвоенная середина области игрока (середина
        /// половины). Подсказка справа, если курсор левее середины половины.
        /// </summary>
        public static float TooltipSplitWidth(float areaXMin, float areaXMax) => areaXMin + areaXMax;

        public static bool TooltipGoesRight(float cursorX, float areaXMin, float areaXMax) =>
            cursorX < TooltipSplitWidth(areaXMin, areaXMax) * 0.5f;

        /// <summary>Одинаковые значения при смене игрока не переписываются (CoopFields).</summary>
        public static bool SameValue(object a, object b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            var t = a.GetType();
            return (t.IsValueType || a is string) && t == b.GetType() && a.Equals(b);
        }

        private static float Dist(float ax, float az, float bx, float bz)
        {
            float dx = ax - bx, dz = az - bz;
            return (float)Math.Sqrt(dx * dx + dz * dz);
        }
        // ------------------------------------------------------------ телепорт

        /// <summary>Напарник ближе minGap к точке прибытия телепорта — лодку нужно поставить рядом.</summary>
        public static bool TeleportNeedsShift(float tx, float tz, float mateX, float mateZ, float minGap)
        {
            float dx = tx - mateX, dz = tz - mateZ;
            return dx * dx + dz * dz < minGap * minGap;
        }
        // ------------------------------------------------------------ сохранения

        /// <summary>Папка слотов: одиночные — saves/, кооп — saves-coop/ (рядом).</summary>
        public static string SaveDir(string root, bool coop) => root.TrimEnd('/', (char)92) + (coop ? "/saves-coop/" : "/saves/");

        /// <summary>Папка резервных копий так, как её строит игра: «saves» → «backup-saves».</summary>
        public static string BackupDir(string saveDir) => saveDir.Replace("saves", "backup-saves");

        /// <summary>Файл данных второй лодки рядом с кооп-слотом.</summary>
        public static string P2FileName(int slot) => $"dredge-save{slot}-p2.bin";

        /// <summary>Версии DREDGE, на которых мод проверен. Новая версия игры — кооп выключен, пока мод не обновят.</summary>
        public static readonly string[] SupportedGameVersions = { "1.5.3" };

        public static bool GameVersionSupported(string version) =>
            version != null && System.Array.IndexOf(SupportedGameVersions, version.Trim()) >= 0;

        /// <summary>
        /// Версия формата файла лодки 2. Файл — массив: [0] версия, [1] трюм, [2] трал,
        /// [3] улучшения, [4] переменные лодки; с версии 2 — [5] причал, [6] место.
        /// Правило на будущее: новые поля только дописываются в конец, смысл старых
        /// не меняется — тогда любая версия мода читает то, что знает.
        /// </summary>
        public const int P2FormatVersion = 2;

        public enum P2File { Ok, Newer, Unreadable }

        /// <summary>
        /// Можно ли читать файл лодки 2 с такой версией и числом полей. Файл новее мода
        /// (игрок откатил мод) читается: поля, которых этот мод не знает, пропускаются.
        /// </summary>
        public static P2File P2FileStatus(object version, int fields)
        {
            if (!(version is int v) || v < 1 || fields < 5) return P2File.Unreadable;
            if (v >= 2 && fields < 7) return P2File.Unreadable;
            return v > P2FormatVersion ? P2File.Newer : P2File.Ok;
        }

        /// <summary>Есть ли в файле причал и место лодки 2 (с версии 2).</summary>
        public static bool P2FileHasDock(object version, int fields) => version is int v && v >= 2 && fields >= 7;

        /// <summary>
        /// Копия файла лодки 2 рядом с ним (why: unreadable — не прочитался, лодку создадим
        /// заново; newer — от более новой версии мода): следующее сохранение перепишет файл,
        /// а данные лодки не должны пропасть.
        /// </summary>
        public static string P2KeptCopyName(string p2File, string why, string stamp) =>
            p2File.EndsWith("-p2.bin") ? p2File.Substring(0, p2File.Length - 4) + $".{why}-{stamp}.bin" : p2File + $".{why}-{stamp}";

        /// <summary>
        /// Можно ли писать кооп-сохранение: вдвоём — только когда обе лодки у
        /// причала; пока второй лодки нет (игра одному) — когда своя у причала.
        /// </summary>
        public static bool CoopSaveAllowed(bool twoBoats, bool p1Docked, bool p2Docked) =>
            twoBoats ? p1Docked && p2Docked : p1Docked;

        /// <summary>Какие лодки в море — для окна выхода.</summary>
        public static string BoatsAtSeaText(bool p1Docked, bool p2Docked, bool ru)
        {
            if (!p1Docked && !p2Docked) return ru ? "Обе лодки в море" : "Both boats are at sea";
            if (!p1Docked) return ru ? "Лодка 1 в море" : "Boat 1 is at sea";
            if (!p2Docked) return ru ? "Лодка 2 в море" : "Boat 2 is at sea";
            return ru ? "Обе лодки у причала" : "Both boats are docked";
        }

        /// <summary>Цвет палитры, сильнее всего отличный от выбранного (лодка 2 — не как лодка 1).</summary>
        public static int DistinctColour(List<(float r, float g, float b)> palette, int exclude)
        {
            if (palette == null || palette.Count == 0) return 0;
            var x = palette[Math.Max(0, Math.Min(exclude, palette.Count - 1))];
            int best = exclude == 0 && palette.Count > 1 ? 1 : 0; float bestD = -1f;
            for (int i = 0; i < palette.Count; i++)
            {
                if (i == exclude) continue;
                var c = palette[i];
                float d = (c.r - x.r) * (c.r - x.r) + (c.g - x.g) * (c.g - x.g) + (c.b - x.b) * (c.b - x.b);
                if (d > bestD) { bestD = d; best = i; }
            }
            return best;
        }

        // ------------------------------------------------ чей код (владельцы, события)

        /// <summary>Как доставить событие подписчику-компоненту.</summary>
        public enum Route { AsIs = 0, AsOwner = 1, Skip = -1 }

        /// <summary>
        /// Доставка события подписчику (CoopEvents): owner — владелец подписчика
        /// (null — ничей: мир, общий интерфейс), local — событие игрока, ctx —
        /// явная область, в которой событие поднято (null — «ничье»).
        /// Событие игрока, поднятое явно, другой игрок не слышит; всё остальное
        /// слышат все, а обработчик компонента игрока идёт от имени владельца.
        /// </summary>
        public static Route EventRoute(int? owner, bool local, int? ctx, bool sharedUi = false, int sharedSeat = 0)
        {
            if (owner == null) return Route.AsIs;
            // подсказка общего меню (настройки, пауза — у них нет хозяина): только у того,
            // кто сейчас ведёт общее меню; раньше её показывали обе панели подсказок
            if (ctx == null && sharedUi && owner != sharedSeat) return Route.Skip;
            if (ctx != null)
            {
                if (local && owner != ctx) return Route.Skip;
                if (owner == ctx) return Route.AsIs;
            }
            return Route.AsOwner;
        }

        /// <summary>
        /// Чья корутина / асинхронный метод / замыкание: владелец компонента в поле
        /// this; если поля нет — тот, кто запустил (владелец компонента, на котором
        /// вызван StartCoroutine), иначе явная область в момент запуска; иначе ничья.
        /// </summary>
        public static int? CoroutineSeat(int? thisOwner, int? starterOwner, int? ctxAtStart) =>
            thisOwner ?? starterOwner ?? ctxAtStart;

        // ------------------------------------------------ пауза и общий интерфейс

        /// <summary>Обрабатываются ли действия игрока (его набор ввода): на паузе — только у P1 (ванильный набор, им пауза и снимается).</summary>
        public static bool PlayerInputRuns(int seat, bool paused) => seat == 0 || !paused;

        /// <summary>Работает ли своя система выбора игрока: у P2 — нет, пока игра на паузе или общий интерфейс отдан ему (его ведёт система P1).</summary>
        public static bool OwnEventSystemRuns(int seat, bool paused, bool p2HasFocus) => seat == 0 || !(paused || p2HasFocus);

        /// <summary>Чей геймпад ведёт общий интерфейс (система выбора P1): того, у кого фокус.</summary>
        public static int SharedUiPad(bool p2HasFocus) => p2HasFocus ? 1 : 0;

        // ------------------------------------------------ окна в половине

        /// <summary>
        /// Сдвиг окна обучения из шага (единицы холста во весь экран) — в половину:
        /// та же доля половины. Ширина половины в её единицах W/(2s), высота H/s.
        /// </summary>
        public static (float x, float y) TutorialOffsetInHalf(float px, float py, float halfScale) =>
            halfScale <= 0f ? (px, py) : (px / (2f * halfScale), py / halfScale);

        /// <summary>
        /// Можно ли перестроить экран причала игрока (замечания 31, 32): он у причала,
        /// экран причала открыт и кроме него окон нет, нет разговора и показ не идёт.
        /// </summary>
        public static bool DockRebuildAllowed(bool docked, bool hasDock, bool onlyDockWindow, bool talking, bool showPending) =>
            docked && hasDock && onlyDockWindow && !talking && !showPending;

        /// <summary>
        /// Центр половины игрока на общем полноэкранном холсте (баннеры игры), в единицах
        /// холста от его центра: P1 — левая четверть, P2 — правая.
        /// </summary>
        public static float BannerX(int seat, float canvasWidth) => (seat == 1 ? 1f : -1f) * canvasWidth / 4f;

        /// <summary>На сколько сдвинуть отрезок [a0, a1], чтобы он целиком лёг в [h0 + pad, h1 − pad]; не влезает — 0.</summary>
        public static float ClampShift(float a0, float a1, float h0, float h1, float pad)
        {
            if (a1 - a0 >= h1 - h0 - 2 * pad) return 0f;
            if (a0 < h0 + pad) return h0 + pad - a0;
            if (a1 > h1 - pad) return h1 - pad - a1;
            return 0f;
        }

        // ------------------------------------------------ старт коопа

        /// <summary>
        /// Можно ли собирать кооп: ролик вступления позади, камеры не в переходе,
        /// разговора нет, у причала появились кнопки (их нет до конца вступительного
        /// разговора). У причала без кнопок ждать не дольше dockWaitLimit секунд.
        /// </summary>
        public static bool CoopStartReady(bool introPlayed, bool introPlaying, bool cameraBlending, bool dialogueRunning,
                                          bool docked, bool dockShowPending, int dockButtons, float playingFor, float dockWaitLimit = 8f)
        {
            if (!introPlayed || introPlaying || cameraBlending || dialogueRunning) return false;
            if (docked && playingFor < dockWaitLimit && (dockShowPending || dockButtons == 0)) return false;
            return true;
        }

        /// <summary>Показать верхнюю панель P2 (компас, глаз): у P1 видна, у P2 нет, и у P2 не открыто окно.</summary>
        public static bool TopPanelNeedsShow(bool p1Visible, bool p2Visible, bool p2WindowOpen) => p1Visible && !p2Visible && !p2WindowOpen;

        // ------------------------------------------------ отсечение мира

        /// <summary>
        /// Пояс дальности объекта (как CullingGroup.GetDistance): номер первого
        /// порога, до которого объект ближе; дальше всех — bounds.Length.
        /// Дальность — от ближайшей лодки до поверхности сферы объекта: у каждой
        /// лодки мир вокруг неё как в одиночной игре, сколько бы лодки ни разошлись
        /// (раньше — от середины между лодками с запасом до 120 м: при разносе
        /// ~800 м мир вокруг обеих лодок гас, замечание 29).
        /// </summary>
        public static int CullBand(float distToBoat1, float distToBoat2, float radius, IList<float> bounds)
        {
            float d = Math.Max(0f, Math.Min(distToBoat1, distToBoat2) - radius);
            for (int i = 0; i < bounds.Count; i++)
                if (d < bounds[i]) return i;
            return bounds.Count;
        }

        // ------------------------------------------------ лодка 2

        public enum Boat2Source { Saved = 0, CopyOfBoat1 = 1, NewBoat = 2 }

        /// <summary>Откуда лодка 2: файл лодки 2 есть — из него; иначе по выбору «Из одиночной» (метка «новая лодка») — новая, иначе копия лодки 1.</summary>
        public static Boat2Source Boat2From(bool savedFileLoads, bool newBoatMark) =>
            savedFileLoads ? Boat2Source.Saved : newBoatMark ? Boat2Source.NewBoat : Boat2Source.CopyOfBoat1;
    }

    /// <summary>
    /// Очередь с устареванием: игрок уведомления для асинхронного завершения
    /// строки (CoopNotifications). Записи старше maxAge выбрасываются.
    /// </summary>
    internal sealed class ExpiringQueue<T>
    {
        private readonly Queue<(T value, float at)> _q = new Queue<(T, float)>();
        private readonly float _maxAge;
        public ExpiringQueue(float maxAge) { _maxAge = maxAge; }
        public int Count => _q.Count;
        public void Enqueue(T value, float now) => _q.Enqueue((value, now));

        public bool TryDequeue(float now, out T value)
        {
            while (_q.Count > 0 && now - _q.Peek().at > _maxAge) _q.Dequeue();
            if (_q.Count == 0) { value = default; return false; }
            value = _q.Dequeue().value;
            return true;
        }
    }
}
