using HarmonyLib;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Охрана синглтонов GameManager прямой записью в поля.
    ///
    /// Почему не префикс на сеттер. Player.Awake и PlayerCamera.OnEnable клона
    /// пишут себя в GameManager.Player / PlayerCamera, а префиксы на
    /// set_Player / set_PlayerCamera не сработали НИ РАЗУ — ни одной строки
    /// «blocked» за все запуски. Сеттер авто-свойства — две инструкции IL, и Mono
    /// встроил его в вызывающий метод мимо патча. Самопроверка этапа 3 это
    /// подтвердила: в контексте P1 GameManager.Player отдавал вторую лодку.
    ///
    /// Следствия захвата, которые успели проявиться: камера первого игрока вела
    /// себя странно, а игровое время считалось по второй лодке — TimeController
    /// спрашивает GameManager.Player.Controller.IsMoving.
    ///
    /// Геттеры, в отличие от сеттеров, перехватываются: самопроверка показала
    /// 26 из 26 подмен из игрового кода. Поэтому чтение — через префиксы на
    /// геттерах (Patches.cs), а запись охраняется здесь: после клонирования и
    /// каждый кадр, пока co-op активен, поля возвращаются первому игроку.
    /// </summary>
    internal static class CoopSingletons
    {
        private static readonly AccessTools.FieldRef<GameManager, Player> PlayerField =
            AccessTools.FieldRefAccess<GameManager, Player>("<Player>k__BackingField");
        private static readonly AccessTools.FieldRef<GameManager, PlayerCamera> CameraField =
            AccessTools.FieldRefAccess<GameManager, PlayerCamera>("<PlayerCamera>k__BackingField");
        private static readonly AccessTools.FieldRef<GameManager, PlayerAbilityManager> AbilitiesField =
            AccessTools.FieldRefAccess<GameManager, PlayerAbilityManager>("<PlayerAbilities>k__BackingField");

        // Что должно лежать в синглтонах. Живёт дольше co-op: после Teardown
        // ещё пару кадров досматриваем, не затёр ли уничтожаемый клон поля
        // своим OnDisable.
        private static Player _player;
        private static PlayerCamera _camera;
        private static PlayerAbilityManager _abilities;
        private static int _guardUntilFrame = -1;

        public static int Corrections { get; private set; }

        /// <summary>Сырые значения полей — в обход контекстных геттеров.</summary>
        public static Player RawPlayer => PlayerField(GameManager.Instance);
        public static PlayerCamera RawCamera => CameraField(GameManager.Instance);
        public static PlayerAbilityManager RawAbilities => AbilitiesField(GameManager.Instance);

        private static readonly AccessTools.FieldRef<GameManager, UIController> UiField =
            AccessTools.FieldRefAccess<GameManager, UIController>("<UI>k__BackingField");

        /// <summary>UIController, лежащий в поле прямо сейчас (у текущего места).</summary>
        public static UIController RawUi => UiField(GameManager.Instance);

        /// <summary>UIController первого игрока — в обход подмены по местам.</summary>
        public static UIController RawUiP1 =>
            CoopFields.Active && CoopFields.ValueFor("UI", Seat.P1) is UIController u ? u : RawUi;

        /// <summary>Запомнить значения первого игрока. Звать ДО клонирования.</summary>
        public static void Capture()
        {
            var gm = GameManager.Instance;
            _player = PlayerField(gm);
            _camera = CameraField(gm);
            _abilities = AbilitiesField(gm);
            Corrections = 0;
            _guardUntilFrame = int.MaxValue;
        }

        /// <summary>После выключения co-op охранять ещё несколько кадров.</summary>
        public static void ReleaseAfter(int frames)
        {
            _guardUntilFrame = UnityEngine.Time.frameCount + frames;
        }

        public static void Tick() => Enforce(null);

        /// <summary>Вернуть поля первому игроку. reason != null — писать в лог даже без правок.</summary>
        public static void Enforce(string reason)
        {
            if (_guardUntilFrame < 0) return;
            if (UnityEngine.Time.frameCount > _guardUntilFrame)
            {
                _guardUntilFrame = -1;
                _player = null; _camera = null; _abilities = null;
                return;
            }

            var gm = GameManager.Instance;
            if (gm == null) return;

            // Поля законно держат значения P2, пока подменены под место P2.
            if (CoopFields.Active && CoopFields.Applied != Seat.P1) return;

            int fixedNow = 0;
            string what = "";

            if (_player != null && !ReferenceEquals(PlayerField(gm), _player))
            {
                what += $" Player(was \"{Name(PlayerField(gm))}\")";
                PlayerField(gm) = _player;
                fixedNow++;
            }
            if (_camera != null && !ReferenceEquals(CameraField(gm), _camera))
            {
                what += $" PlayerCamera(was \"{Name(CameraField(gm))}\")";
                CameraField(gm) = _camera;
                fixedNow++;
            }
            if (_abilities != null && !ReferenceEquals(AbilitiesField(gm), _abilities))
            {
                what += $" PlayerAbilities(was \"{Name(AbilitiesField(gm))}\")";
                AbilitiesField(gm) = _abilities;
                fixedNow++;
            }

            if (fixedNow > 0)
            {
                Corrections += fixedNow;
                WinchCore.Log.Info($"[SplitScreen] singletons restored to P1:{what} ({reason ?? "frame guard"})");
            }
            else if (reason != null)
            {
                WinchCore.Log.Info($"[SplitScreen] singletons ok ({reason})");
            }
        }

        private static string Name(UnityEngine.Object o)
        {
            if (ReferenceEquals(o, null)) return "null";
            return o == null ? "destroyed" : o.name;
        }
    }
}
