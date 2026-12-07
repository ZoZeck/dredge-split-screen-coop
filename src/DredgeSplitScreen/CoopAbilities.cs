using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Цель 4: свои умения у каждого игрока.
    ///
    /// Как устроено в игре:
    ///   Ability.Awake                -> PlayerAbilityManager.RegisterAbility
    ///   AbilityBarUI.OnCurrentPress* -> PlayerAbilityManager.Activate/DeactivateAbility
    ///   AbilityRadial (LB)           -> GameEvents.OnPlayerAbilitySelected
    ///
    /// PlayerAbilityManager — синглтон с одним словарём «имя -> Ability», и
    /// RegisterAbility пропускает уже занятое имя. Фонарь клона поэтому молча
    /// отбрасывался: под именем «light» уже лежал фонарь первой лодки. А кнопку
    /// умения и LB читают AbilityBarUI и AbilityRadial из общего GameCanvas —
    /// только с первого геймпада.
    ///
    /// Что здесь делается:
    ///   1. Второй PlayerAbilityManager — на НЕАКТИВНОМ объекте: Awake не
    ///      выполняется, поэтому он не перезаписывает синглтон и не регистрирует
    ///      повторно консольные команды. Его методы при этом работают — это
    ///      обычные методы над словарём. GameManager.PlayerAbilities в контексте
    ///      P2 отдаёт его (Patches.cs), и умения клона, просыпаясь как P2,
    ///      регистрируются уже в нём.
    ///   2. Копии AbilityBarUI и AbilityRadial для P2 в том же GameCanvas.
    ///      Они просыпаются в контексте P2 и создают свои действия из
    ///      GameManager.Input.Controls — а он в контексте P2 отдаёт набор второго
    ///      геймпада (Patches.cs). Перепривязка не нужна.
    ///   3. Раскладка: все игровые Canvas'ы — ScreenSpaceOverlay, к камере не
    ///      привязаны, поэтому каждая панель сжимается по X в свою половину:
    ///      панель P1 — x/2, панель P2 — W/2 + x/2.
    ///
    /// Выбор умения разводится патчами в Patches.cs: событие выбора
    /// обрабатывает только тот менеджер, панель и умение, чей игрок его поднял.
    /// </summary>
    [HarmonyPatch]
    internal static class CoopAbilities
    {
        public static PlayerAbilityManager P1Manager { get; private set; }
        public static PlayerAbilityManager P2Manager { get; private set; }

        private static GameObject _p2ManagerObject;

        /// <summary>Оригиналы панелей — корни владения P1.</summary>
        public static readonly List<GameObject> P1UiRoots = new List<GameObject>();
        /// <summary>Копии панелей — корни владения P2.</summary>
        public static readonly List<GameObject> P2UiRoots = new List<GameObject>();

        private struct SavedRect
        {
            public RectTransform Rt;
            public Vector3 Position;
            public Vector2 AnchorMin, AnchorMax, OffsetMin, OffsetMax, SizeDelta;
        }

        private static readonly List<SavedRect> MovedOriginals = new List<SavedRect>();

        /// <summary>Интерфейс бинокля второго игрока — его отдаёт UIController.SpyglassUI в контексте P2.</summary>
        public static SpyglassUI P2Spyglass { get; private set; }

        private static readonly AccessTools.FieldRef<PlayerAbilityManager, List<AbilityData>> AbilityDatas =
            AccessTools.FieldRefAccess<PlayerAbilityManager, List<AbilityData>>("abilityDatas");
        private static readonly AccessTools.FieldRef<PlayerAbilityManager, Dictionary<string, Ability>> AbilityMap =
            AccessTools.FieldRefAccess<PlayerAbilityManager, Dictionary<string, Ability>>("abilityMap");

        /// <summary>
        /// Принимает ли компонент событие выбора умения: только если его
        /// владелец совпадает с тем, от чьего имени событие поднято. Ничьи
        /// компоненты (общий UI) принимают всё, как в ванили.
        /// </summary>
        public static bool AcceptsSelection(Component c)
        {
            if (!CoopBoat.IsActive || c == null) return true;
            var owner = CoopContext.OwnerOf(c);
            return owner == null || owner == CoopContext.Current;
        }

        public static int MapCount(PlayerAbilityManager m) => m == null ? -1 : AbilityMap(m)?.Count ?? -1;

        // ----------------------------------------------------------- менеджер

        /// <summary>Звать ДО клонирования, чтобы умения клона легли в него сами.</summary>
        public static void CreateManager()
        {
            P1Manager = CoopSingletons.RawAbilities;
            if (P1Manager == null) throw new Exception("no PlayerAbilityManager in GameManager");

            _p2ManagerObject = new GameObject("PlayerAbilities_P2");
            _p2ManagerObject.SetActive(false);   // Awake не нужен — см. комментарий к классу
            P2Manager = _p2ManagerObject.AddComponent<PlayerAbilityManager>();

            AbilityDatas(P2Manager) = new List<AbilityData>(AbilityDatas(P1Manager) ?? new List<AbilityData>());
            if (AbilityMap(P2Manager) == null) AbilityMap(P2Manager) = new Dictionary<string, Ability>();

            // Выбранное умение — сразу: Ability.Init (Start умений клона) читает
            // имя выбранного умения у менеджера, и при пустом выборе падал с
            // NullReferenceException у всех умений P2, не доходя до isInit.
            // Awake менеджера P2 не выполняется (объект неактивен), поэтому
            // стартовый выбор — как у P1; дальше P2 выбирает сам в радиальном меню.
            AccessTools.Field(typeof(PlayerAbilityManager), "currentlySelectedAbilityData")
                ?.SetValue(P2Manager, P1Manager.CurrentlySelectedAbilityData);

            WinchCore.Log.Info(
                $"[SplitScreen] abilities: P2 manager created, {AbilityDatas(P2Manager).Count} ability datas copied, " +
                $"P1 map={MapCount(P1Manager)}");
        }

        /// <summary>
        /// Страховка: регистрирует в менеджере P2 умения клона, не попавшие туда
        /// при пробуждении. Возвращает, сколько добавлено.
        /// </summary>
        public static int RegisterCloneAbilities(GameObject cloneRoot)
        {
            if (P2Manager == null || cloneRoot == null) return 0;
            var map = AbilityMap(P2Manager);
            int added = 0;
            var names = new List<string>();

            using (CoopContext.As(Seat.P2))
            {
                foreach (var ability in cloneRoot.GetComponentsInChildren<Ability>(true))
                {
                    var data = ability.AbilityData;
                    if (data == null) continue;
                    string key = data.name.ToLower();
                    names.Add(key);
                    if (map.ContainsKey(key)) continue;
                    P2Manager.RegisterAbility(data, ability);
                    added++;
                }
            }

            WinchCore.Log.Info(
                $"[SplitScreen] abilities: P2 map={map.Count} (added now {added}); clone has: " +
                string.Join(", ", names.ToArray()));
            return added;
        }

        // ------------------------------------------------------------- панели

        public static void DuplicateUi()
        {
            var bar = Object.FindObjectOfType<AbilityBarUI>(true);
            var radial = Object.FindObjectOfType<AbilityRadial>(true);
            if (bar == null || radial == null)
            {
                WinchCore.Log.Warn($"[SplitScreen] abilities: UI not found (bar={bar != null} radial={radial != null})");
                return;
            }

            // Если одна панель лежит внутри другой — копируем только внешнюю.
            P1UiRoots.Clear();
            P2UiRoots.Clear();
            MovedOriginals.Clear();
            Clips.Clear();

            var originals = new List<GameObject>();
            if (radial.transform.IsChildOf(bar.transform)) originals.Add(bar.gameObject);
            else if (bar.transform.IsChildOf(radial.transform)) originals.Add(radial.gameObject);
            else { originals.Add(bar.gameObject); originals.Add(radial.gameObject); }

            // Интерфейс бинокля — полноэкранное затемнение в общем Canvas. Без
            // своей копии бинокль одного игрока затемнял обе половины.
            var spyglass = CoopSingletons.RawUi == null ? null : CoopSingletons.RawUi.SpyglassUI;
            if (spyglass != null && !originals.Any(o => spyglass.transform.IsChildOf(o.transform)))
                originals.Add(spyglass.gameObject);
            else if (spyglass == null)
                WinchCore.Log.Warn("[SplitScreen] abilities: SpyglassUI not found");

            foreach (var original in originals)
            {
                var copy = CloneAsP2(original);
                P1UiRoots.Add(original);
                P2UiRoots.Add(copy);
                WinchCore.Log.Info($"[SplitScreen] abilities: UI \"{PathOf(original.transform)}\" duplicated for P2");
            }

            // Ссылки за пределы скопированной иерархии Instantiate не переводит:
            // радиаль-копия указывала бы на полосу-оригинал.
            var barCopy = P2UiRoots.Select(g => g.GetComponentInChildren<AbilityBarUI>(true)).FirstOrDefault(x => x != null);
            var radialCopy = P2UiRoots.Select(g => g.GetComponentInChildren<AbilityRadial>(true)).FirstOrDefault(x => x != null);
            var barField = AccessTools.Field(typeof(AbilityRadial), "abilityBarUI");
            if (radialCopy != null && barCopy != null && barField != null &&
                ReferenceEquals(barField.GetValue(radialCopy), bar))
            {
                barField.SetValue(radialCopy, barCopy);
                WinchCore.Log.Info("[SplitScreen] abilities: P2 radial re-pointed to P2 bar");
            }

            P2Spyglass = P2UiRoots.Select(g => g.GetComponentInChildren<SpyglassUI>(true)).FirstOrDefault(x => x != null);

            Layout();
        }

        /// <summary>
        /// Копия под неактивным держателем, затем пробуждение в контексте P2 на
        /// месте оригинала — тот же приём, что у клона лодки.
        /// </summary>
        private static GameObject CloneAsP2(GameObject original)
        {
            var holder = new GameObject("CoopUiHolder");
            holder.SetActive(false);
            try
            {
                var copy = Object.Instantiate(original, holder.transform, false);
                copy.name = original.name + "_P2";
                using (CoopContext.As(Seat.P2))
                {
                    copy.transform.SetParent(original.transform.parent, false);
                    copy.transform.SetSiblingIndex(original.transform.GetSiblingIndex() + 1);
                }
                return copy;
            }
            finally
            {
                Object.Destroy(holder);
            }
        }

        /// <summary>
        /// Уложить каждую панель в свою половину экрана.
        ///
        /// Растянутые по ширине (якоря X от 0 до 1 — полноэкранное затемнение
        /// бинокля) делятся якорями: P1 получает 0..0.5, P2 — 0.5..1. Остальные
        /// (полоса умений, радиаль) сжимаются по X: P1 — x/2, P2 — W/2 + x/2.
        /// Все игровые Canvas'ы ScreenSpaceOverlay, так что position — в пикселях.
        /// </summary>
        private static void Layout()
        {
            float half = Screen.width * 0.5f;
            MovedOriginals.Clear();

            foreach (var root in P1UiRoots)
            {
                var rt = root.transform as RectTransform;
                if (rt == null) continue;
                MovedOriginals.Add(new SavedRect
                {
                    Rt = rt, Position = rt.position,
                    AnchorMin = rt.anchorMin, AnchorMax = rt.anchorMax,
                    OffsetMin = rt.offsetMin, OffsetMax = rt.offsetMax, SizeDelta = rt.sizeDelta,
                });
                if (IsOverlay(root)) ClipToHalf(rt, Seat.P1, 0f);
                else if (IsStretched(rt)) rt.anchorMax = new Vector2(0.5f, rt.anchorMax.y);
                else rt.position = new Vector3(rt.position.x * 0.5f, rt.position.y, rt.position.z);
            }
            foreach (var root in P2UiRoots)
            {
                var rt = root.transform as RectTransform;
                if (rt == null) continue;
                // Копия встала на место оригинала до его сдвига: берём исходный X.
                if (IsOverlay(root)) ClipToHalf(rt, Seat.P2, half);
                else if (IsStretched(rt)) rt.anchorMin = new Vector2(0.5f, rt.anchorMin.y);
                else rt.position = new Vector3(half + rt.position.x * 0.5f, rt.position.y, rt.position.z);
            }

            WinchCore.Log.Info(
                $"[SplitScreen] abilities: UI laid out into halves, screen width={Screen.width}, " +
                $"clipped overlays: {Clips.Count}");
        }

        /// <summary>
        /// Полноэкранный оверлей — бинокль. Его корень маленький, а линзы —
        /// дочерние картинки своего размера, поэтому ни сжатие корня, ни
        /// перестановка якорей его не трогают: оверлей P1 оставался на весь
        /// экран и закрывал половину P2.
        /// </summary>
        private static bool IsOverlay(GameObject root) =>
            root != null && root.GetComponentInChildren<SpyglassUI>(true) != null;

        private struct Clip
        {
            public RectTransform Target, Container;
            public Transform OriginalParent;
            public int SiblingIndex;
        }

        private static readonly List<Clip> Clips = new List<Clip>();

        /// <summary>
        /// Обрезать оверлей по своей половине маской, не сжимая.
        ///
        /// У бинокля две линзы во весь экран, каждая уже стоит по центру своей
        /// половины: левая с прицельной сеткой, правая без. Обрезка даёт P1
        /// левую линзу с сеткой ровно по центру его половины. Копию P2 сначала
        /// сдвигаем на полэкрана вправо — ему достаётся та же линза с сеткой.
        /// </summary>
        private static void ClipToHalf(RectTransform rt, Seat seat, float shiftPx)
        {
            var parent = rt.parent;
            var go = new GameObject(seat == Seat.P1 ? "CoopClip_P1" : "CoopClip_P2",
                                    typeof(RectTransform), typeof(UnityEngine.UI.RectMask2D));
            var clip = (RectTransform)go.transform;
            clip.SetParent(parent, false);
            clip.SetSiblingIndex(rt.GetSiblingIndex());
            clip.anchorMin = new Vector2(seat == Seat.P1 ? 0f : 0.5f, 0f);
            clip.anchorMax = new Vector2(seat == Seat.P1 ? 0.5f : 1f, 1f);
            clip.pivot = new Vector2(0.5f, 0.5f);
            clip.offsetMin = Vector2.zero;
            clip.offsetMax = Vector2.zero;

            Clips.Add(new Clip { Target = rt, Container = clip, OriginalParent = parent, SiblingIndex = rt.GetSiblingIndex() });

            rt.SetParent(clip, true);
            if (shiftPx != 0f) rt.position = new Vector3(rt.position.x + shiftPx, rt.position.y, rt.position.z);
        }

        private static void RemoveClips()
        {
            for (int i = Clips.Count - 1; i >= 0; i--)
            {
                var c = Clips[i];
                if (c.Target != null && c.OriginalParent != null)
                {
                    c.Target.SetParent(c.OriginalParent, true);
                    c.Target.SetSiblingIndex(c.SiblingIndex);
                }
                if (c.Container != null) Object.Destroy(c.Container.gameObject);
            }
            Clips.Clear();
        }

        private static bool IsStretched(RectTransform rt)
        {
            if (rt == null) return false;
            // P1 уже мог быть поделен — тогда anchorMax.x == 0.5 при anchorMin.x == 0.
            return Mathf.Approximately(rt.anchorMin.x, 0f) &&
                   (Mathf.Approximately(rt.anchorMax.x, 1f) || Mathf.Approximately(rt.anchorMax.x, 0.5f)) ||
                   Mathf.Approximately(rt.anchorMin.x, 0.5f) && Mathf.Approximately(rt.anchorMax.x, 1f);
        }

        /// <summary>
        /// Полоса умений P2 появлялась только после того, как P1 открывал
        /// инвентарь. Открытие инвентаря выключает и снова включает общий
        /// контейнер HUD, полоса проходит OnDisable/OnEnable и в OnEnable
        /// подхватывает выбранное умение. При пробуждении копии выбора у
        /// менеджера P2 ещё нет — он появляется позже, из Start радиали.
        /// Поэтому повторяем ровно то, что делает инвентарь: выключить и
        /// включить полосу P2, когда выбор уже есть.
        /// </summary>
        public static void InitP2Bar()
        {
            var bar = CoopUi.P2Canvas == null ? null : CoopUi.P2Canvas.GetComponentInChildren<AbilityBarUI>(true);
            if (bar == null) { WinchCore.Log.Warn("[SplitScreen] abilities: no P2 bar to init"); return; }

            try
            {
                using (CoopContext.As(Seat.P2))
                {
                    // Слой P2 свой (BASE) — полоса покажется по нему же.
                    var layer = GameManager.Instance.Input.GetActiveActionLayer();
                    AccessTools.Method(typeof(AbilityBarUI), "OnInputActionLayerChanged")?.Invoke(bar, new object[] { layer });
                    var go = bar.gameObject;
                    go.SetActive(false);
                    go.SetActive(true);
                }
                var container = bar.transform.Find("Container");
                WinchCore.Log.Info($"[SplitScreen] abilities: P2 bar container active={(container == null ? "?" : container.gameObject.activeSelf.ToString())}");
                WinchCore.Log.Info($"[SplitScreen] abilities: P2 bar re-enabled, selected=" +
                                   $"{(P2Manager?.CurrentlySelectedAbilityData == null ? "none" : P2Manager.CurrentlySelectedAbilityData.name)}, " +
                                   $"active={bar.gameObject.activeInHierarchy}");
            }
            catch (Exception e)
            {
                WinchCore.Log.Warn($"[SplitScreen] abilities: P2 bar init failed: {e.Message}");
            }
        }

        // ----------------------------------------------------------- teardown

        public static void Teardown()
        {
            RemoveClips();
            foreach (var r in MovedOriginals)
            {
                if (r.Rt == null) continue;
                r.Rt.anchorMin = r.AnchorMin;
                r.Rt.anchorMax = r.AnchorMax;
                r.Rt.offsetMin = r.OffsetMin;
                r.Rt.offsetMax = r.OffsetMax;
                r.Rt.sizeDelta = r.SizeDelta;
                r.Rt.position = r.Position;
            }
            MovedOriginals.Clear();
            P2Spyglass = null;

            foreach (var go in P2UiRoots) if (go != null) Object.Destroy(go);
            P2UiRoots.Clear();
            P1UiRoots.Clear();

            if (_p2ManagerObject != null) Object.Destroy(_p2ManagerObject);
            _p2ManagerObject = null;
            P2Manager = null;
            P1Manager = null;
        }

        private static string PathOf(Transform t)
        {
            var parts = new List<string>();
            for (; t != null; t = t.parent) parts.Add(t.name);
            parts.Reverse();
            return string.Join("/", parts.ToArray());
        }

        // ------------------------------------------------ дым трубы «ускорения»

        private static readonly AccessTools.FieldRef<BoostAbility, ParticleSystem.EmissionModule> ChimneyEmission =
            AccessTools.FieldRefAccess<BoostAbility, ParticleSystem.EmissionModule>("chimneyEmission");

        /// <summary>
        /// «Ускорение» запоминает дым трубы через GameManager.Player — то есть лодку
        /// того, в чьём контексте пришло событие смены модели. У лодки P1 оно могло
        /// схватить трубу лодки P2: дым ускорения P1 шёл из трубы P2, а после
        /// разборки коопа (гибель, выход) Update падал каждый кадр на трубе
        /// удалённой лодки (игровой тест 2026-12-07, экран гибели). Труба — всегда
        /// лодки владельца способности.
        /// </summary>
        [HarmonyPostfix, HarmonyPatch(typeof(BoostAbility), "OnBoatModelChanged")]
        private static void BoostChimneyPostfix(BoostAbility __instance)
        {
            try
            {
                var boat = __instance == null ? null : __instance.GetComponentInParent<Player>();
                if (boat == null || boat.BoatModelProxy == null || boat.BoatModelProxy.ChimneySmoke == null) return;
                ChimneyEmission(__instance) = boat.BoatModelProxy.ChimneySmoke.emission;
            }
            catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] boost chimney: {e.Message}"); }
        }
    }
}
