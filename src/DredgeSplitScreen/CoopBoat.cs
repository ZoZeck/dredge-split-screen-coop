using System;
using System.Collections.Generic;
using System.Linq;
using Cinemachine;
using HarmonyLib;
using UnityEngine;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Этап 2: вторая лодка и разделённый экран.
    ///
    /// Структура сцены (из scene-dump.txt):
    ///   PlayerContainer(Clone)
    ///     Atrophy VCam
    ///     Player VCam   [PlayerCamera, CinemachineFreeLook, CinemachineFreeLookInputProvider, ...]
    ///     Player        [Player, PlayerController, PlayerSanity, Rigidbody, ...]
    ///       HarvestClearShot VCam
    ///       Boat1       [BoatModelProxy, ...]
    ///   Main Camera     [Camera, UniversalAdditionalCameraData, CinemachineBrain, AudioListener, ...]
    ///
    /// Камера игрока лежит внутри контейнера, поэтому клон контейнера даёт лодку
    /// вместе с её собственным ригом камеры.
    ///
    /// Разделение Cinemachine сделано штатным для 2.x способом: виртуальные камеры
    /// каждого игрока переводятся на свой слой, а cullingMask каждой Camera
    /// пропускает только свой. CinemachineBrain.TopCameraFromPriorityQueue
    /// фильтрует кандидатов именно по cullingMask.
    /// </summary>
    internal static class CoopBoat
    {
        public static Player Primary { get; private set; }
        public static Player Secondary { get; private set; }
        public static Camera Cam1 { get; private set; }
        public static Camera Cam2 { get; private set; }

        /// <summary>PlayerCamera первого игрока — единственная, которой можно
        /// быть в GameManager.PlayerCamera, пока co-op активен.</summary>
        public static PlayerCamera PrimaryCamera { get; private set; }

        /// <summary>PlayerCamera второй лодки — её отдаёт get_PlayerCamera в контексте P2.</summary>
        public static PlayerCamera SecondaryCamera { get; private set; }

        /// <summary>Лежит ли компонент в иерархии второй лодки.</summary>
        public static bool BelongsToSecondary(Component c)
        {
            if (c == null || _cloneRoot == null) return false;
            return c.transform.IsChildOf(_cloneRoot.transform);
        }

        /// <summary>Пока true, записи в GameManager.Player / PlayerCamera игнорируются.</summary>
        public static bool SuppressSingletonWrites { get; private set; }

        public static bool IsActive => Secondary != null;

        /// <summary>
        /// Co-op включался и ещё не выключен — даже если его объекты уже
        /// уничтожены сменой сцены. Unity-объект после уничтожения == null, но
        /// ссылка на него в C# остаётся, поэтому проверка — по ReferenceEquals.
        /// </summary>
        private static bool HasState => !ReferenceEquals(Secondary, null);

        // Слои виртуальных камер первой лодки до разведения — вернуть при выключении.
        private static readonly List<KeyValuePair<GameObject, int>> P1VcamLayers =
            new List<KeyValuePair<GameObject, int>>();

        private static GameObject _cloneRoot;
        private static GameObject _cam2Object;
        private static int _layerP1 = -1, _layerP2 = -1;

        /// <summary>Слой виртуальных камер игрока (их видит только его мозг Cinemachine).</summary>
        public static int VcamLayer(Seat seat) => seat == Seat.P2 ? _layerP2 : _layerP1;
        private static int _wireAtFrame = -1;
        private static CinemachineFreeLook _p1Rig, _p2Rig;
        private static int _cam1MaskBackup;
        private static Rect _cam1RectBackup;

        private static readonly List<DredgePlayerActionBase> OwnedActions = new List<DredgePlayerActionBase>();

        // ---------------------------------------------------------------- setup

        public static bool TrySetup()
        {
            if (IsActive) { WinchCore.Log.Info("[SplitScreen] coop already active"); return true; }
            if (!CoopVersionGate.Allow()) return false;   // незнакомая версия игры — кооп не включается

            if (!CoopInput.IsReady)
            {
                WinchCore.Log.Warn("[SplitScreen] coop setup: input split not ready (need 2 gamepads)");
                return false;
            }

            var primary = GameManager.Instance?.Player;
            if (primary == null)
            {
                WinchCore.Log.Warn("[SplitScreen] coop setup: no Player — load a save first");
                return false;
            }

            var container = primary.transform.parent;
            if (container == null)
            {
                WinchCore.Log.Error("[SplitScreen] coop setup: Player has no parent container");
                return false;
            }

            var mainCam = Camera.main;
            if (mainCam == null)
            {
                WinchCore.Log.Error("[SplitScreen] coop setup: Camera.main is null");
                return false;
            }

            CoopContext.Stats.Clear();
            Primary = primary;
            Cam1 = mainCam;
            // Запоминаем ДО клонирования: после него GameManager.PlayerCamera
            // может быть перехвачен клоном, и защита синглтона станет бессмысленной.
            PrimaryCamera = GameManager.Instance.PlayerCamera;
            _cam1MaskBackup = mainCam.cullingMask;
            _cam1RectBackup = mainCam.rect;

            if (!TryFindFreeLayers(_cam1MaskBackup, out _layerP1, out _layerP2))
            {
                WinchCore.Log.Error("[SplitScreen] coop setup: no two usable layers for vcam separation");
                Primary = null;
                Cam1 = null;
                PrimaryCamera = null;
                return false;
            }

            WinchCore.Log.Info(
                $"[SplitScreen] coop setup: container=\"{container.name}\", " +
                $"vcam layers P1={_layerP1} P2={_layerP2}");

            try
            {
                // Синглтоны первого игрока — запомнить ДО клонирования: сеттеры
                // встроены Mono, перехватить запись клона нельзя, можно только
                // вернуть поля после (CoopSingletons).
                CoopSingletons.Capture();

                // Менеджер умений P2 — тоже до клона: умения клона, просыпаясь
                // как P2, зарегистрируются в нём сами.
                CoopAbilities.CreateManager();

                // Подмена полей синглтонов по местам — до клона: его Awake
                // идёт уже в контексте P2 и должен видеть поля P2.
                CoopFields.Install();

                // Своя лодка P2: трюм, трал, корпус, улучшения, раскраска —
                // тоже до клона, чтобы он проснулся уже со своим корпусом.
                CoopBoatData.Prepare();

                CloneContainer(container);
                CoopSingletons.Enforce("after clone");

                // Корни игроков — сразу, ещё до сброса причала и интерфейса P2:
                // события, поднятые при запуске от имени P2, не должны доходить
                // до лодки и интерфейса P1. Полный список ставит CoopOwnership.Install.
                CoopContext.ClearRoots();
                CoopContext.AddRoot(container, Seat.P1);
                CoopContext.AddRoot(mainCam.transform, Seat.P1);
                CoopContext.AddRoot(_cloneRoot.transform, Seat.P2);

                ResetCloneDockState(_cloneRoot);
                MakeAudioAudibleForP2(_cloneRoot);

                P1VcamLayers.Clear();
                foreach (var vcam in container.GetComponentsInChildren<CinemachineVirtualCameraBase>(true))
                    P1VcamLayers.Add(new KeyValuePair<GameObject, int>(vcam.gameObject, vcam.gameObject.layer));
                SeparateVcamLayers(container.gameObject, _layerP1);
                SeparateVcamLayers(_cloneRoot, _layerP2);
                CoopVcams.Setup();
                BuildSecondCamera(mainCam);
                ApplyViewports();

                // Эффекты постобработки — у каждой камеры свои (бинокль, буст,
                // обычная постобработка камеры игрока через CinemachineVolumeSettings).
                CoopVolumes.Setup(mainCam, _layerP1, container.gameObject, Cam2, _layerP2, _cloneRoot);

                // Этап 5: свой интерфейс P2 — копия GameCanvas, свой UIController
                // и GridManager, раскладка по половинам. Полоса умений, радиаль,
                // бинокль, инвентарь, мини-игра ловли — внутри.
                CoopUi.Setup(_cloneRoot);

                // Свой EventSystem у P2: навигация по интерфейсу каждого — своим геймпадом.
                CoopEventSystems.Setup(CoopUi.P2Logic.transform);

                // Подсказки управления внизу справа — у каждого в своей половине.
                CoopPrompts.Setup();

                // Подсказка предмета — своя у каждого, в своей половине.
                CoopTooltip.Setup();

                // Рамка выбора кнопки — своя у каждого.
                CoopFocus.Setup();

                // Окна каюты (карта, журнал…) — свои у каждого, в своей половине, без паузы.
                CoopPopups.Setup();
                // Быстрые действия крестовиной (карта, журнал…) — свои у P2.
                CoopShortcuts.Setup();
                // Значок над местом действия — свой у каждого, видит только своя камера.
                CoopInteractPoint.Setup();
                CoopHits.Install();
                CoopWorldEvents.Setup();
                CoopBoundary.Setup();
                CoopNearest.Install();
                CoopEnvironment.Setup();
                CoopNotifications.Install();
                CoopWeather.Setup();
                CoopLoreRocks.Setup();
                CoopBoatCollision.Setup();

                // Только геймпадные значки у обоих.
                CoopGamepadOnly.Kick();

                // Свой движок разговоров у P2 (общие переменные сюжета).
                CoopDialogue.Setup();

                // Свой пересчёт характеристик лодки P2 из её инвентаря.
                var p2Stats = CoopBoatData.CreateStats();
                // Своя вибрация P2 (CoopVibration).
                CoopVibration.Setup();

                // Этап 3: владельцы и патчи жизненного цикла. Ставится в том же
                // кадре, что и клон, — до его Start, который будет в следующем.
                var p1Roots = new List<GameObject> { container.gameObject, mainCam.gameObject };
                var p2Roots = new List<GameObject> { _cloneRoot, _cam2Object };
                if (CoopUi.P1Canvas != null) p1Roots.Add(CoopUi.P1Canvas);
                if (CoopUi.P2Canvas != null) p2Roots.Add(CoopUi.P2Canvas);
                if (CoopUi.P2Logic != null) p2Roots.Add(CoopUi.P2Logic);
                if (CoopPrompts.P1Panel != null) p1Roots.Add(CoopPrompts.P1Panel);
                if (CoopPrompts.P2Panel != null) p2Roots.Add(CoopPrompts.P2Panel);
                if (CoopDialogue.P1Runner != null) p1Roots.Add(CoopDialogue.P1Runner.gameObject);
                if (CoopDialogue.P2Runner != null) p2Roots.Add(CoopDialogue.P2Runner.gameObject);
                if (p2Stats != null) p2Roots.Add(p2Stats);
                CoopOwnership.Install(p1Roots, p2Roots);

                CoopAbilities.RegisterCloneAbilities(_cloneRoot);
                CoopSingletons.Enforce("after setup");
                SubscribeGameEnd();
                // Привязка ввода откладывается: Start() клона ещё не выполнился,
                // а он перезаписывает moveAction и статический делегат Cinemachine.
                _wireAtFrame = Time.frameCount + 2;
                CoopCulling.Enable();
            }
            catch (Exception e)
            {
                WinchCore.Log.Error($"[SplitScreen] coop setup failed: {e}");
                Teardown();
                return false;
            }

            WinchCore.Log.Info(
                $"[SplitScreen] coop active\n" +
                $"    P1 boat \"{Primary.name}\" cam \"{Cam1.name}\" rect={Cam1.rect} mask=0x{Cam1.cullingMask:X8}\n" +
                $"    P2 boat \"{Secondary.name}\" cam \"{Cam2.name}\" rect={Cam2.rect} mask=0x{Cam2.cullingMask:X8}");
            return true;
        }

        /// <summary>
        /// Клонирование в два шага.
        ///
        /// 1. Instantiate под НЕАКТИВНЫМ держателем. Копия создаётся с
        ///    activeInHierarchy = false, поэтому ни один Awake/OnEnable ещё не
        ///    выполнился — а оригинал не трогается вовсе (в отличие от приёма
        ///    «выключить оригинал, скопировать, включить»: на нём сработал бы
        ///    TrawlResetter.OnDisable и сбросил трал первой лодки).
        /// 2. Пока копия спит, находим в ней Player, правим общие ассеты и только
        ///    потом отцепляем от держателя внутри CoopContext.As(P2). Awake и
        ///    OnEnable клона выполняются в этот момент — и всё, что они берут из
        ///    GameManager.Player / PlayerCamera, получает уже вторую лодку,
        ///    а не первую.
        ///
        /// Без второго шага компоненты, кэширующие игрока в Awake, навсегда
        /// запомнили бы первую лодку.
        /// </summary>
        private static void CloneContainer(Transform container)
        {
            var holder = new GameObject("CoopCloneHolder");
            holder.SetActive(false);
            try
            {
                _cloneRoot = Object.Instantiate(container.gameObject, holder.transform);
                _cloneRoot.transform.SetPositionAndRotation(FindSpawn(container), container.rotation);
                _cloneRoot.name = "PlayerContainer_P2";

                Secondary = _cloneRoot.GetComponentInChildren<Player>(true);
                if (Secondary == null) throw new Exception("clone has no Player component");
                SecondaryCamera = _cloneRoot.GetComponentInChildren<PlayerCamera>(true);

                UnshareAssets(_cloneRoot);

                // Пробуждение — от имени второго игрока. Запись в синглтоны
                // всё равно запрещаем: Player.Awake и PlayerCamera.OnEnable
                // пишут себя в GameManager безусловно.
                SuppressSingletonWrites = true;
                try
                {
                    using (CoopContext.As(Seat.P2))
                        _cloneRoot.transform.SetParent(null, true);
                }
                finally
                {
                    SuppressSingletonWrites = false;
                }
            }
            finally
            {
                Object.Destroy(holder);
            }

            WinchCore.Log.Info(
                $"[SplitScreen] cloned boat: \"{Secondary.name}\" at {Secondary.transform.position}, " +
                $"camera={(SecondaryCamera == null ? "null" : SecondaryCamera.name)}, woke as P2");
        }

        /// <summary>
        /// Где поставить вторую лодку: в чистой воде рядом с первой.
        ///
        /// Раньше — вслепую «15 метров вправо». Сейв загружается у причала, и
        /// клон появлялся прямо в конструкциях пирса: камера P2 смотрела в
        /// доски, а лодка продиралась сквозь сваи со скоростью 1,1 вместо ~6
        /// (тестер: характеристики у обеих лодок одинаковые, а скорость нет).
        ///
        /// Перебираются точки вокруг лодки P1 (8 направлений, 15/25/35 м);
        /// точка годится, если в радиусе 6 м нет твёрдых коллайдеров (кроме
        /// самой лодки P1) и луч сверху не упирается в сушу выше воды.
        /// </summary>
        private static Vector3 FindSpawn(Transform container)
        {
            Vector3 origin = Primary.transform.position;
            float water = origin.y;
            var dirs = new[] { -container.forward, container.right, -container.right, container.forward,
                               (-container.forward + container.right).normalized, (-container.forward - container.right).normalized,
                               (container.forward + container.right).normalized, (container.forward - container.right).normalized };
            foreach (float dist in new[] { 15f, 25f, 35f, 50f })
            {
                foreach (var d in dirs)
                {
                    var p = origin + new Vector3(d.x, 0f, d.z).normalized * dist;
                    p.y = water;
                    if (!IsOpenWater(p, water)) continue;
                    // контейнер сдвигается так же, как должна сдвинуться лодка
                    var shift = p - origin;
                    WinchCore.Log.Info($"[SplitScreen] P2 spawn: {dist:F0} m, dir ({d.x:F2},{d.z:F2}) -> ({p.x:F1},{p.z:F1})");
                    return container.position + shift;
                }
            }
            WinchCore.Log.Warn("[SplitScreen] P2 spawn: no open water found nearby, falling back to 15 m right");
            return container.position + container.right * 15f;
        }

        private static int _spawnLogged;

        /// <summary>
        /// Учитываются только коллайдеры на слоях, с которыми лодка реально
        /// сталкивается (матрица столкновений физики): вода, триггеры зон и
        /// прочее, что лодку не останавливает, не мешает.
        /// </summary>
        private static bool IsOpenWater(Vector3 p, float water)
        {
            int boatLayer = Primary.gameObject.layer;
            foreach (var c in Physics.OverlapSphere(p, 6f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (c == null) continue;
                if (Physics.GetIgnoreLayerCollision(boatLayer, c.gameObject.layer)) continue;
                if (Primary != null && c.transform.IsChildOf(Primary.transform.parent)) continue;
                if (_spawnLogged++ < 12)
                    WinchCore.Log.Info($"[SplitScreen] P2 spawn: ({p.x:F0},{p.z:F0}) blocked by \"{c.name}\" layer={LayerMask.LayerToName(c.gameObject.layer)}({c.gameObject.layer})");
                return false;
            }
            // Луч сверху — с большой высоты: луч, начатый внутри высокой скалы,
            // её не видит (обратные грани), и точка внутри острова считалась водой.
            foreach (var hit in Physics.RaycastAll(p + Vector3.up * 500f, Vector3.down, 520f, ~0, QueryTriggerInteraction.Ignore))
            {
                if (hit.point.y <= water + 0.3f || Physics.GetIgnoreLayerCollision(boatLayer, hit.collider.gameObject.layer)) continue;
                if (Primary != null && hit.collider.transform.IsChildOf(Primary.transform.parent)) continue;
                if (_spawnLogged++ < 12)
                    WinchCore.Log.Info($"[SplitScreen] P2 spawn: ({p.x:F0},{p.z:F0}) land \"{hit.collider.name}\" at y={hit.point.y:F1}");
                return false;
            }
            // От лодки P1 до точки по воде ничего не стоит: P2 не окажется за
            // стеной, внутри острова или по ту сторону берега.
            var from = Primary.transform.position + Vector3.up * 1.5f;
            var to = new Vector3(p.x, water + 1.5f, p.z);
            foreach (var hit in Physics.RaycastAll(from, (to - from).normalized, Vector3.Distance(from, to), ~0, QueryTriggerInteraction.Ignore))
            {
                if (Physics.GetIgnoreLayerCollision(boatLayer, hit.collider.gameObject.layer)) continue;
                if (Primary != null && hit.collider.transform.IsChildOf(Primary.transform.parent)) continue;
                if (_spawnLogged++ < 12)
                    WinchCore.Log.Info($"[SplitScreen] P2 spawn: ({p.x:F0},{p.z:F0}) behind \"{hit.collider.name}\" from P1");
                return false;
            }
            return true;
        }

        /// <summary>
        /// Вторая лодка всегда начинает НЕ у причала.
        ///
        /// Instantiate копирует свойства компонентов, в том числе ограничения
        /// Rigidbody. Если co-op включили, пока лодка P1 стоит у причала (сейв
        /// загружается у причала!), клон получал constraints =
        /// FreezePositionX | FreezePositionZ, которые PlayerController ставит при
        /// стыковке, — и не мог сдвинуться с места при полном газе. Нашёл тестер:
        /// ввод доходил (inputMag=1), а скорость оставалась 0.
        ///
        /// Лечение: от имени P2 вызвать у всех компонентов клона их обработчики
        /// OnPlayerDockedToggled(null) — «отчалил». Это снимает заморозку тела,
        /// возвращает сопротивление, отпускает PlayerFreezePositionHack и режим
        /// камеры у причала. Только у второй лодки: событие не поднимается.
        /// </summary>
        private static readonly AccessTools.FieldRef<PlayerController, float> DefaultDrag =
            AccessTools.FieldRefAccess<PlayerController, float>("defaultDrag");

        private static void ResetCloneDockState(GameObject root)
        {
            int n = 0;
            using (CoopContext.As(Seat.P2))
            {
                foreach (var mb in root.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (mb == null) continue;
                    var m = mb.GetType().GetMethod("OnPlayerDockedToggled",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic,
                        null, new[] { typeof(Dock) }, null);
                    if (m == null) continue;
                    try { m.Invoke(mb, new object[] { null }); n++; }
                    catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] undock reset {mb.GetType().Name} failed: {e.InnerException?.Message ?? e.Message}"); }
                }
            }
            var rb = Secondary == null ? null : Secondary.GetComponent<Rigidbody>();

            // PlayerController.Awake запоминает rb.drag как «обычное» сопротивление
            // (defaultDrag). Клон просыпается копией лодки P1, стоящей у причала
            // с drag=3 (окно причала открыто), и запоминал 3 — лодка P2 плыла
            // втрое вязче. Берём значение у P1 и отпускаем тормоз.
            var c2 = Secondary == null ? null : Secondary.Controller;
            var c1 = Primary == null ? null : Primary.Controller;
            if (c1 != null && c2 != null)
            {
                DefaultDrag(c2) = DefaultDrag(c1);
                if (rb != null) rb.drag = DefaultDrag(c1);
            }
            WinchCore.Log.Info($"[SplitScreen] P2 boat set undocked: {n} handlers, constraints={(rb == null ? "?" : rb.constraints.ToString())}, drag={(rb == null ? -1f : rb.drag)}");
        }

        /// <summary>
        /// Звук второй лодки.
        ///
        /// AudioListener в сцене один — на камере первого игрока (Unity не
        /// допускает два, у второй камеры он удалён). Все 3D-источники лодки P2 —
        /// сирена (FoghornAbility.foghornMidSource / foghornEndSource), мотор,
        /// удары — звучат так, будто слушатель стоит у P1, и с расстоянием
        /// затухают до нуля. Отсюда «сирена второго игрока без звука».
        ///
        /// Источники лодки P2 становятся двумерными (spatialBlend = 0) и
        /// смещаются вправо, к его половине экрана. Лодка P1 остаётся как в
        /// ванили: её звуки и так рядом со слушателем.
        ///
        /// Не покрыто: звуки, которые создаются во время игры на новых объектах
        /// (например, пинг продвинутой сирены из Addressables), и звуки мира
        /// вокруг P2 — монстры, волны: они по-прежнему слышны относительно P1.
        /// </summary>
        private const float P2Pan = 0.35f;

        private static void MakeAudioAudibleForP2(GameObject root)
        {
            int n = 0;
            foreach (var src in root.GetComponentsInChildren<AudioSource>(true))
            {
                if (src == null) continue;
                src.spatialBlend = 0f;
                src.panStereo = P2Pan;
                n++;
            }
            WinchCore.Log.Info($"[SplitScreen] audio: {n} P2 boat sources made 2D, pan={P2Pan}");
        }

        /// <summary>
        /// Instantiate копирует компоненты, но НЕ копирует ассеты, на которые они
        /// ссылаются: материал и RuntimeAnimatorController остаются общими с
        /// оригиналом. Из-за этого две лодки начинают драться за одно состояние.
        ///
        /// Оба случая взяты из мода Cosmic Horror Fishing Buddies (xen-42), где
        /// та же беда вылезла на удалённых лодках:
        ///   * SmokeColumn держит один материал на всех — дым начинает мерцать
        ///     и тянуться между лодками;
        ///   * Animator делит RuntimeAnimatorController (трал и, возможно, не
        ///     только он) — анимация одной лодки проигрывается на другой.
        /// </summary>
        private static void UnshareAssets(GameObject root)
        {
            int materials = 0, animators = 0;

            foreach (var smoke in root.GetComponentsInChildren<SmokeColumn>(true))
            {
                if (smoke == null || smoke.line == null) continue;
                var mat = new Material(smoke.line.material);
                smoke.line.material = mat;
                smoke.smokeMaterial = mat;
                materials++;
            }

            foreach (var animator in root.GetComponentsInChildren<Animator>(true))
            {
                if (animator == null || animator.runtimeAnimatorController == null) continue;
                animator.runtimeAnimatorController = Object.Instantiate(animator.runtimeAnimatorController);
                animators++;
            }

            WinchCore.Log.Info(
                $"[SplitScreen] unshared assets on clone: {materials} smoke materials, {animators} animator controllers");
        }

        /// <summary>
        /// Переводит объекты с виртуальными камерами на отдельный слой.
        /// Слой меняется ТОЛЬКО на самих объектах-камерах — иначе уехали бы
        /// рендер-слои лодки (Boat1 и прочее лежат в той же иерархии).
        /// </summary>
        private static void SeparateVcamLayers(GameObject root, int layer)
        {
            int n = 0;
            foreach (var vcam in root.GetComponentsInChildren<CinemachineVirtualCameraBase>(true))
            {
                vcam.gameObject.layer = layer;
                n++;
            }
            WinchCore.Log.Info($"[SplitScreen] moved {n} vcams of \"{root.name}\" to layer {layer}");
        }

        private static void BuildSecondCamera(Camera mainCam)
        {
            _cam2Object = Object.Instantiate(mainCam.gameObject);
            _cam2Object.name = "Main Camera P2";
            // Иначе Camera.main становится неоднозначной.
            _cam2Object.tag = "Untagged";

            Cam2 = _cam2Object.GetComponent<Camera>();
            if (Cam2 == null) throw new Exception("second camera has no Camera component");

            // Два AudioListener'а в сцене — ошибка Unity, звук ломается.
            var listener = _cam2Object.GetComponent<AudioListener>();
            if (listener != null) Object.Destroy(listener);

            int baseMask = _cam1MaskBackup;
            Cam1.cullingMask = (baseMask | (1 << _layerP1)) & ~(1 << _layerP2);
            Cam2.cullingMask = (baseMask | (1 << _layerP2)) & ~(1 << _layerP1);
        }

        private static void ApplyViewports()
        {
            Cam1.rect = new Rect(0f, 0f, 0.5f, 1f);
            Cam2.rect = new Rect(0.5f, 0f, 0.5f, 1f);
        }

        /// <summary>Вызывается каждый кадр из SplitScreenBehaviour.</summary>
        public static void Tick()
        {
            CoopSingletons.Tick();

            // Страховка к GameUnloadedPatch: если сцена с первой лодкой уже
            // уехала (выход в меню любым путём), co-op выключается.
            if (HasState && (Primary == null || Secondary == null || Cam1 == null))
            {
                WinchCore.Log.Info("[SplitScreen] co-op objects destroyed (scene changed) — tearing co-op down");
                Teardown();
                return;
            }

            CoopCulling.Tick();
            if (_wireAtFrame < 0 || Time.frameCount < _wireAtFrame) return;
            _wireAtFrame = -1;
            try { WireSecondPlayerInput(); }
            catch (Exception e) { WinchCore.Log.Error($"[SplitScreen] wiring failed: {e}"); }
            // P1 у причала — P2 швартуется у того же причала (CoopStartDock).
            try { CoopStartDock.TryDockSecondary(); }
            catch (Exception e) { WinchCore.Log.Error($"[SplitScreen] start dock failed: {e}"); }
        }

        /// <summary>
        /// Выполняется через пару кадров после клонирования, когда Start() клона
        /// уже отработал и перезаписал всё, что создаёт сам.
        /// </summary>
        private static void WireSecondPlayerInput()
        {
            var bindings = CoopInput.Player2Bindings;
            if (bindings == null) throw new Exception("P2 bindings gone");

            // --- движение ---
            // PlayerController.Start создаёт moveAction из GameManager.Input.Controls,
            // поэтому подменять его можно только после Start.
            var controller = Secondary.Controller;
            if (controller == null) throw new Exception("clone has no PlayerController");

            // Общая перепривязка: у каждой обёртки клона разворачиваем внутреннее
            // действие на второй набор. Обёртки остаются теми же объектами, поэтому
            // сохраняются и подписки компонентов, и actionLayer, и регистрация
            // в DredgeInputManager.
            var vanilla = CoopInput.Vanilla;
            int rebound = CoopRebind.RebindHierarchy(_cloneRoot, vanilla, bindings);

            // Второй проход — действия, созданные как локальные переменные и
            // живущие только в DredgeInputManager (см. комментарий там).
            rebound += CoopRebind.RebindRegistered(_cloneRoot, vanilla, bindings);

            var moveField = AccessTools.Field(typeof(PlayerController), "moveAction");
            var moveAction = moveField.GetValue(controller) as DredgePlayerActionBase;
            var inner = AccessTools.Field(typeof(DredgePlayerActionBase), "playerAction").GetValue(moveAction);
            bool moveOk = ReferenceEquals(inner, bindings.Move);

            // --- камера ---
            // Развод по именам осей, а не по провайдерам: CoopCameraRouter
            // объясняет, почему SetInputAxisProvider на клоне не держится.
            // Оба провайдера остаются включёнными, cameraMoveAction второго уже
            // перепривязан на его геймпад выше, в CoopRebind.
            var p1Provider = Primary.transform.parent
                                    .GetComponentInChildren<CinemachineFreeLookInputProvider>(true);
            var p2Provider = _cloneRoot.GetComponentInChildren<CinemachineFreeLookInputProvider>(true);

            _p1Rig = Primary.transform.parent.GetComponentInChildren<CinemachineFreeLook>(true);
            _p2Rig = _cloneRoot.GetComponentInChildren<CinemachineFreeLook>(true);

            CoopCameraRouter.Install(p1Provider, p2Provider, _cloneRoot);

            WinchCore.Log.Info(
                $"[SplitScreen] P2 input wired: rebound={rebound} move={moveOk} " +
                $"routedAxes={CoopCameraRouter.RenamedAxes} " +
                $"p1Provider={(p1Provider != null)} p2Provider={(p2Provider != null)}");
            WinchCore.Log.Info("[SplitScreen] " + CoopCameraRouter.Describe(_p1Rig, _p2Rig));

            CoopAbilities.InitP2Bar();
            LogContextSelfTest();
        }

        // ------------------------------------------------------- конец игры

        /// <summary>
        /// Выход в меню и гибель лодки идут через GameManager.EndGame, который
        /// вызывает делегат GameManager.OnGameEnded, пока сцена ещё жива;
        /// ApplicationEvents.OnGameUnloaded — запасной путь. Подписка на сам
        /// делегат надёжна: вызов делегата встроить нельзя. Первая попытка
        /// патчила метод-триггер TriggerGameUnloaded — он крошечный, Mono его
        /// встроил, и co-op переживал выход в меню.
        /// </summary>
        private static Action _onGameEnd;

        private static void SubscribeGameEnd()
        {
            UnsubscribeGameEnd();
            _onGameEnd = () =>
            {
                // гибель → «Загрузить последнее сохранение» грузит игру сразу, без меню:
                // кооп должен собраться снова (замечание 36, игровой тест 2026-12-07)
                CoopSession.AutoStarted = false;
                if (!HasState) return;
                WinchCore.Log.Info("[SplitScreen] game ending — tearing co-op down");
                Teardown();
            };
            if (GameManager.Instance != null) GameManager.Instance.OnGameEnded += _onGameEnd;
            if (ApplicationEvents.Instance != null) ApplicationEvents.Instance.OnGameUnloaded += _onGameEnd;
        }

        private static void UnsubscribeGameEnd()
        {
            if (_onGameEnd == null) return;
            if (GameManager.Instance != null) GameManager.Instance.OnGameEnded -= _onGameEnd;
            if (ApplicationEvents.Instance != null) ApplicationEvents.Instance.OnGameUnloaded -= _onGameEnd;
            _onGameEnd = null;
        }

        // ------------------------------------------------------------- teardown

        public static void Teardown()
        {
            CoopSaveRules.MarkTeardown();
            try { CoopNearest.BeforeTeardown(); } catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] nearest teardown: {e.Message}"); }
            UnsubscribeGameEnd();
            foreach (var kv in P1VcamLayers)
                if (kv.Key != null) kv.Key.layer = kv.Value;
            P1VcamLayers.Clear();
            CoopCameraRouter.Uninstall();
            CoopEventSystems.Teardown();
            CoopPrompts.Teardown();
            CoopTooltip.Teardown();
            CoopFocus.Teardown();
            CoopInteractPoint.Teardown();
            CoopShortcuts.Teardown();
            CoopPopups.Teardown();
            CoopEnvironment.Teardown();
            CoopPause.Reset();
            CoopWeather.Teardown();
            CoopLoreRocks.Teardown();
            CoopBoatCollision.Teardown();
            CoopSleep.Reset();
            CoopDialogue.Teardown();
            CoopVolumes.Teardown();
            CoopVcams.Teardown();
            CoopCulling.Disable();
            CoopOwnership.Uninstall();
            CoopBoatData.SyncFromSlots();
            CoopFields.Uninstall();
            CoopBoatData.Teardown();
            CoopVibration.Teardown();
            CoopAbilities.Teardown();
            CoopUi.Teardown();
            CoopRadialState.Reset();
            CoopInput.ReleaseFocus("teardown");
            if (Cam1 != null)
            {
                Cam1.cullingMask = _cam1MaskBackup;
                Cam1.rect = _cam1RectBackup;
            }
            if (_cam2Object != null) Object.Destroy(_cam2Object);
            if (_cloneRoot != null) Object.Destroy(_cloneRoot);
            // Уничтожаемый клон в OnDisable может ещё раз тронуть синглтоны —
            // досматриваем пару кадров.
            CoopSingletons.ReleaseAfter(3);

            foreach (var a in OwnedActions)
            {
                try { a.Disable(true); } catch { /* не критично */ }
            }
            OwnedActions.Clear();

            _wireAtFrame = -1;
            _p1Rig = null;
            _p2Rig = null;
            _cam2Object = null;
            _cloneRoot = null;
            Cam2 = null;
            Cam1 = null;
            PrimaryCamera = null;
            SecondaryCamera = null;
            Secondary = null;
            Primary = null;
            SuppressSingletonWrites = false;

            WinchCore.Log.Info("[SplitScreen] coop torn down");
        }

        // -------------------------------------------------------------- helpers

        /// <summary>
        /// Ищет два слоя под виртуальные камеры.
        ///
        /// Имя слоя тут ни при чём: DREDGE занял именами почти все 32, но у vcam нет
        /// рендереров, поэтому слой влияет только на фильтрацию в CinemachineBrain.
        /// Подходит слой, который (а) не входит в cullingMask основной камеры —
        /// иначе исключение его у второй камеры погасило бы часть мира,
        /// и (б) на нём нет ни одного объекта сцены — иначе объект, намеренно
        /// скрытый от основной камеры, вдруг стал бы видимым.
        /// </summary>
        private static bool TryFindFreeLayers(int baseMask, out int a, out int b)
        {
            var occupied = new bool[32];
            foreach (var t in Resources.FindObjectsOfTypeAll<Transform>())
            {
                if (t == null || !t.gameObject.scene.IsValid()) continue;
                occupied[t.gameObject.layer] = true;
            }

            var candidates = new List<int>();
            var renderedButEmpty = new List<int>();
            for (int i = 31; i >= 0; i--)
            {
                bool rendered = (baseMask & (1 << i)) != 0;
                if (!rendered && !occupied[i]) candidates.Add(i);
                else if (!rendered) renderedButEmpty.Add(i);
            }

            WinchCore.Log.Info(
                $"[SplitScreen] layer scan: baseMask=0x{baseMask:X8}, " +
                $"unrendered+empty={string.Join(",", candidates.Select(x => x.ToString()).ToArray())}, " +
                $"unrendered+occupied={string.Join(",", renderedButEmpty.Select(x => x.ToString()).ToArray())}");

            if (candidates.Count >= 2)
            {
                a = candidates[0];
                b = candidates[1];
                return true;
            }

            // Запасной вариант: слои вне cullingMask, даже если на них кто-то живёт.
            // Рендеринг от этого не меняется — мы их только добавляем в маску, не убираем.
            var fallback = candidates.Concat(renderedButEmpty).ToList();
            if (fallback.Count >= 2)
            {
                a = fallback[0];
                b = fallback[1];
                WinchCore.Log.Warn($"[SplitScreen] using occupied-but-unrendered layers {a} and {b}");
                return true;
            }

            a = b = -1;
            return false;
        }

        /// <summary>
        /// Переносит на обёртку служебные поля оригинального действия.
        /// Главное из них — actionLayer: при ActionLayer.NONE менеджер ввода
        /// возвращает ноль независимо от реального положения стика.
        /// Возвращает слой, с которым действие надо регистрировать.
        /// </summary>
        private static ActionLayer CopyActionMetadata(DredgePlayerActionBase from, DredgePlayerActionBase to)
        {
            if (from == null)
            {
                WinchCore.Log.Warn("[SplitScreen] no original action to copy metadata from; defaulting to BASE");
                AccessTools.Field(typeof(DredgePlayerActionBase), "actionLayer")
                           .SetValue(to, ActionLayer.BASE);
                return ActionLayer.BASE;
            }

            string[] names =
            {
                "actionLayer", "evaluateWhenPaused", "allowPreholding",
                "priority", "showInControlArea", "showInTooltip"
            };
            foreach (var n in names)
            {
                var f = AccessTools.Field(typeof(DredgePlayerActionBase), n);
                if (f == null) { WinchCore.Log.Warn($"[SplitScreen] field {n} not found"); continue; }
                f.SetValue(to, f.GetValue(from));
            }

            var layer = (ActionLayer)AccessTools.Field(typeof(DredgePlayerActionBase), "actionLayer").GetValue(to);
            WinchCore.Log.Info($"[SplitScreen] copied action metadata, layer={layer}");
            return layer;
        }

        /// <summary>Полный путь ввода второго игрока — от стика до физики.</summary>
        public static string DiagnoseP2()
        {
            if (!IsActive) return "coop inactive";
            try
            {
                var gm = GameManager.Instance;
                var controller = Secondary.Controller;
                var action = AccessTools.Field(typeof(PlayerController), "moveAction")
                                        .GetValue(controller) as DredgePlayerActionTwoAxis;
                var rb = controller.GetComponent<Rigidbody>();

                Vector2 raw = CoopInput.Player2Bindings.Move.Value;
                Vector2 viaAction = action?.Value ?? Vector2.zero;
                Vector2 viaManager = action == null ? Vector2.zero : gm.Input.GetValue(action);
                var actionLayer = action == null
                    ? "null"
                    : AccessTools.Field(typeof(DredgePlayerActionBase), "actionLayer").GetValue(action).ToString();

                return $"raw={raw:F2} action={viaAction:F2} manager={viaManager:F2} | " +
                       $"layer={actionLayer} active={gm.Input.GetActiveActionLayer()} | " +
                       $"isPlaying={gm.IsPlaying} alive={Secondary.IsAlive} " +
                       $"moveAllowed={controller.IsMovementAllowed} mag={controller.InputMagnitude:F2} | " +
                       $"rb kinematic={(rb == null ? "?" : rb.isKinematic.ToString())} " +
                       $"vel={(rb == null ? 0f : rb.velocity.magnitude):F2}";
            }
            catch (Exception e)
            {
                return "diagnose failed: " + e.Message;
            }
        }

        /// <summary>
        /// Путь ввода P2 полями для записи CoopTrace — то же, что DiagnoseP2
        /// (раньше эта строка писалась в журнал на каждое движение стика P2).
        /// </summary>
        public static IEnumerable<KeyValuePair<string, string>> TraceP2()
        {
            var r = new List<KeyValuePair<string, string>>();
            if (!IsActive) return r;
            try
            {
                var gm = GameManager.Instance;
                var controller = Secondary.Controller;
                var action = MoveActionField.GetValue(controller) as DredgePlayerActionTwoAxis;
                var rb = controller.GetComponent<Rigidbody>();
                string V(Vector2 v) => v.x.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "," +
                                       v.y.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
                void F(string k, string v) => r.Add(new KeyValuePair<string, string>(k, v));
                F("p2raw", V(CoopInput.Player2Bindings.Move.Value));
                F("p2act", V(action?.Value ?? Vector2.zero));
                F("p2mgr", V(action == null ? Vector2.zero : gm.Input.GetValue(action)));
                F("p2layer", action == null ? "null" : ActionLayerField.GetValue(action).ToString());
                F("layer", gm.Input.GetActiveActionLayer().ToString());
                F("play", gm.IsPlaying ? "1" : "0");
                F("alive2", Secondary.IsAlive ? "1" : "0");
                F("move2", controller.IsMovementAllowed ? "1" : "0");
                F("mag2", controller.InputMagnitude.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                F("kin2", rb == null ? "?" : rb.isKinematic ? "1" : "0");
            }
            catch (Exception e)
            {
                r.Add(new KeyValuePair<string, string>("p2err", e.Message.Replace(' ', '_')));
            }
            return r;
        }

        private static readonly System.Reflection.FieldInfo MoveActionField = AccessTools.Field(typeof(PlayerController), "moveAction");
        private static readonly System.Reflection.FieldInfo ActionLayerField = AccessTools.Field(typeof(DredgePlayerActionBase), "actionLayer");

        /// <summary>
        /// Самопроверка этапа 3: что отдают синглтоны в каждом контексте, и что
        /// клон запомнил о себе в Awake. Вызывается из нашего кода, поэтому
        /// доказывает только работу патча геттера; работу из игрового кода
        /// показывают счётчики CoopContext.Stats.
        /// </summary>
        private static void LogContextSelfTest()
        {
            var gm = GameManager.Instance;
            Player asP1, asP2;
            PlayerCamera camP1, camP2;
            using (CoopContext.As(Seat.P1)) { asP1 = gm.Player; camP1 = gm.PlayerCamera; }
            using (CoopContext.As(Seat.P2)) { asP2 = gm.Player; camP2 = gm.PlayerCamera; }

            // PlayerController.PlayerRef клона — ставится в его Awake/Start.
            var refP2 = Secondary.Controller == null ? null : Secondary.Controller.PlayerRef;

            PlayerAbilityManager abP1, abP2;
            DredgeControlBindings ctlP1, ctlP2;
            using (CoopContext.As(Seat.P1)) { abP1 = gm.PlayerAbilities; ctlP1 = gm.Input.Controls; }
            using (CoopContext.As(Seat.P2)) { abP2 = gm.PlayerAbilities; ctlP2 = gm.Input.Controls; }
            string raw = $"raw fields: Player={(CoopSingletons.RawPlayer == Primary ? "P1" : "NOT P1")} " +
                         $"Camera={(CoopSingletons.RawCamera == PrimaryCamera ? "P1" : "NOT P1")} " +
                         $"Abilities={(CoopSingletons.RawAbilities == CoopAbilities.P1Manager ? "P1" : "NOT P1")} " +
                         $"corrections={CoopSingletons.Corrections}";
            string abil = $"abilities: as P1={(abP1 == CoopAbilities.P1Manager ? "P1" : "?")} " +
                          $"as P2={(abP2 == CoopAbilities.P2Manager ? "P2" : "?")} " +
                          $"map P1={CoopAbilities.MapCount(CoopAbilities.P1Manager)} P2={CoopAbilities.MapCount(CoopAbilities.P2Manager)}";
            string ctl = $"Controls: as P1={(ctlP1 == CoopInput.Vanilla ? "vanilla" : "?")} " +
                         $"as P2={(ctlP2 == CoopInput.Player2Bindings ? "P2 set" : "?")}";

            WinchCore.Log.Info(
                "[SplitScreen] context self-test:\n" +
                $"    as P1: Player={(asP1 == Primary ? "P1" : asP1 == Secondary ? "P2" : "?")} " +
                $"Camera={(camP1 == PrimaryCamera ? "P1" : camP1 == SecondaryCamera ? "P2" : "?")}\n" +
                $"    as P2: Player={(asP2 == Secondary ? "P2" : asP2 == Primary ? "P1" : "?")} " +
                $"Camera={(camP2 == SecondaryCamera ? "P2" : camP2 == PrimaryCamera ? "P1" : "?")}\n" +
                $"    clone PlayerController.PlayerRef={(refP2 == Secondary ? "P2 (own)" : refP2 == Primary ? "P1 (WRONG)" : "null")}\n" +
                "    " + raw + "\n" +
                "    " + abil + "\n" +
                "    " + ctl + "\n" +
                $"    {CoopContext.Stats.Snapshot()}");
        }

        /// <summary>
        /// Сравнение двух лодок по всем множителям, из которых
        /// PlayerController.FixedUpdate собирает тягу. Общие для обеих величины
        /// (PlayerStats, GameConfigData) печатаются один раз — расхождение может
        /// быть только в том, что лежит на самом экземпляре.
        /// </summary>
        public static string CompareBoats()
        {
            if (!IsActive) return "coop inactive";
            try
            {
                var gm = GameManager.Instance;
                var stats = gm.PlayerStats;
                string shared =
                    $"shared: baseSpeed={gm.GameConfigData.BasePlayerSpeed:F2} " +
                    $"moveMod={stats.MovementSpeedModifier:F3} " +
                    $"monsterFactor={stats.AttachedMonsterMovementSpeedFactor:F3} " +
                    $"reverseGadget={stats.ReverseSpeedGadgetModifier:F3} " +
                    $"turnGadget={stats.TurningSpeedGadgetModifier:F3} " +
                    $"waveSteepness={gm.WaveController.Steepness:F3}";

                return shared + "\n    P1 " + DescribeBoat(Primary) + "\n    P2 " + DescribeBoat(Secondary);
            }
            catch (Exception e)
            {
                return "compare failed: " + e.Message;
            }
        }

        private static string DescribeBoat(Player p)
        {
            if (p == null) return "null";
            var c = p.Controller;
            if (c == null) return "no controller";
            var rb = c.GetComponent<Rigidbody>();

            float Field(string name)
            {
                var f = AccessTools.Field(typeof(PlayerController), name);
                return f == null ? float.NaN : Convert.ToSingle(f.GetValue(c));
            }

            return $"mag={c.InputMagnitude:F2} abilityMod={c.AbilitySpeedModifier:F3} " +
                   $"moveAllowed={c.IsMovementAllowed} autoMoving={c.IsAutoMoving} " +
                   $"baseMove={Field("_baseMovementModifier"):F3} baseReverse={Field("_baseReverseModifier"):F3} " +
                   $"baseTurn={Field("_baseTurnSpeed"):F3} defaultDrag={Field("defaultDrag"):F3} " +
                   $"deadzoneX={Field("deadzoneX"):F3} | " +
                   $"rb mass={(rb == null ? 0f : rb.mass):F2} drag={(rb == null ? 0f : rb.drag):F3} " +
                   $"angDrag={(rb == null ? 0f : rb.angularDrag):F3} " +
                   $"kinematic={(rb == null ? "?" : rb.isKinematic.ToString())} " +
                   $"vel={(rb == null ? 0f : rb.velocity.magnitude):F2} " +
                   $"scale={p.transform.lossyScale.x:F2}";
        }

        /// <summary>Диагностика: что сейчас видят оба рига Cinemachine.</summary>
        public static string DescribeRigs() => CoopCameraRouter.Describe(_p1Rig, _p2Rig);

        /// <summary>Диагностика: что сейчас в синглтонах.</summary>
        public static string Describe()
        {
            var gm = GameManager.Instance;
            return $"GameManager.Player=\"{(gm?.Player == null ? "null" : gm.Player.name)}\" " +
                   $"Primary=\"{(Primary == null ? "null" : Primary.name)}\" " +
                   $"Secondary=\"{(Secondary == null ? "null" : Secondary.name)}\"";
        }
    }
}
