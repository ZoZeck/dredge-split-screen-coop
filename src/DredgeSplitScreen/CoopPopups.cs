using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Окна каюты (карта, журнал, сообщения, энциклопедия) — свои у каждого игрока,
    /// в своей половине и без паузы (решение пользователя 2026-12-06).
    ///
    /// Окна живут на холсте GameCanvases/PopupCanvas, который не входит в копию
    /// интерфейса P2: у UIController P2 ссылки mapWindow / journalWindow / … вели на
    /// окна P1. Делается так же, как с подсказкой:
    ///   * копия холста для P2, включается от имени P2; ссылки компонентов P2 на
    ///     окна P1 переводятся на копию, ссылки копии на интерфейс P1 — на интерфейс P2;
    ///   * у каждого холста содержимое — в контейнере своей половины, окна каюты
    ///     дополнительно уменьшены до ширины половины (как на макете);
    ///   * флаг pauseGame у окон каюты снят: открытая карта игру не останавливает;
    ///   * на карте две лодки: своя метка «вы здесь» и копия для другого игрока
    ///     (другого цвета), обе обновляются каждый кадр — игра ведь идёт.
    /// </summary>
    internal static class CoopPopups
    {
        // окно -> (масштаб на экране, центр по высоте в px половины), как на макете
        private static readonly Dictionary<string, KeyValuePair<float, float>> Fit = new Dictionary<string, KeyValuePair<float, float>>
        {
            { "MapWindow", new KeyValuePair<float, float>(0.62f, 430f) },
            { "QuestWindow", new KeyValuePair<float, float>(0.555f, 560f) },
            { "EncyclopediaWindow", new KeyValuePair<float, float>(0.53f, 560f) },
            { "MessagesWindow", new KeyValuePair<float, float>(0.738f, 560f) },
            // исследования у причала (шестерёнка) — замечание 10, 2026-12-06
            { "ResearchWindow", new KeyValuePair<float, float>(0.56f, 540f) },
        };

        private static GameObject _p2Canvas;
        private static Transform _p1Canvas;
        private static readonly List<Half> Halves = new List<Half>();
        private static readonly List<KeyValuePair<PopupWindow, bool>> Paused = new List<KeyValuePair<PopupWindow, bool>>();
        private static readonly List<KeyValuePair<RectTransform, Vector3>> Scrims = new List<KeyValuePair<RectTransform, Vector3>>();
        private static readonly Dictionary<MapWindow, RectTransform> OtherMarkers = new Dictionary<MapWindow, RectTransform>();

        private sealed class Half { public Transform Canvas; public RectTransform Container; public List<Transform> Children; }

        private static readonly AccessTools.FieldRef<PopupWindow, bool> PauseGame = AccessTools.FieldRefAccess<PopupWindow, bool>("pauseGame");

        public static void Setup()
        {
            try
            {
                var map = Object.FindObjectOfType<MapWindow>(true);
                var canvas = map != null ? map.GetComponentInParent<Canvas>(true)?.rootCanvas : null;
                if (canvas == null) { WinchCore.Log.Warn("[SplitScreen] popups: no PopupCanvas"); return; }
                _p1Canvas = canvas.transform;

                var holder = new GameObject("CoopPopupHolder");
                holder.SetActive(false);
                _p2Canvas = Object.Instantiate(canvas.gameObject, holder.transform, false);
                _p2Canvas.SetActive(false);
                _p2Canvas.name = canvas.name + "_P2";

                // соответствие P1 -> P2 внутри холста окон
                var map12 = new Dictionary<Object, Object>();
                Pair(canvas.transform, _p2Canvas.transform, map12);

                CoopContext.AddRoot(canvas.transform, Seat.P1);
                CoopContext.AddRoot(_p2Canvas.transform, Seat.P2);
                CoopContext.AddRoot(holder.transform, Seat.P2);

                // компоненты P2 (интерфейс, логика) -> свои окна; копия окон -> интерфейс P2
                int n = 0;
                foreach (var root in new[] { CoopUi.P2Canvas, CoopUi.P2Logic })
                    if (root != null)
                        foreach (var c in root.GetComponentsInChildren<MonoBehaviour>(true))
                            n += Retarget(c, o => map12.TryGetValue(o, out var m) ? m : null);
                foreach (var c in _p2Canvas.GetComponentsInChildren<MonoBehaviour>(true))
                    n += Retarget(c, o => CoopUi.MapObject(o));

                _p2Canvas.transform.SetParent(canvas.transform.parent, false);
                Object.Destroy(holder);
                using (CoopContext.As(Seat.P2))
                    _p2Canvas.SetActive(true);

                // без паузы
                foreach (var cv in new[] { canvas.transform, _p2Canvas.transform })
                    foreach (var w in cv.GetComponentsInChildren<PopupWindow>(true))
                        if (Fit.ContainsKey(w.gameObject.name))
                        {
                            Paused.Add(new KeyValuePair<PopupWindow, bool>(w, PauseGame(w)));
                            PauseGame(w) = false;
                        }

                Halves.Add(MakeHalf(canvas.transform, 0.25f));
                Halves.Add(MakeHalf(_p2Canvas.transform, 0.75f));
                WinchCore.Log.Info($"[SplitScreen] popups: P2 copy \"{_p2Canvas.name}\", {n} references retargeted, {Paused.Count} windows unpaused");
            }
            catch (Exception e) { WinchCore.Log.Error($"[SplitScreen] popups setup failed: {e}"); }
        }

        private static void Pair(Transform a, Transform b, Dictionary<Object, Object> map)
        {
            map[a.gameObject] = b.gameObject;
            var ca = a.GetComponents<Component>(); var cb = b.GetComponents<Component>();
            for (int i = 0; i < ca.Length && i < cb.Length; i++) if (ca[i] != null && cb[i] != null) map[ca[i]] = cb[i];
            for (int i = 0; i < a.childCount && i < b.childCount; i++) Pair(a.GetChild(i), b.GetChild(i), map);
        }

        private static int Retarget(MonoBehaviour c, Func<Object, Object> map)
        {
            if (c == null) return 0;
            int n = 0;
            for (var t = c.GetType(); t != null && t != typeof(MonoBehaviour); t = t.BaseType)
                foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (!typeof(Object).IsAssignableFrom(f.FieldType)) continue;
                    var v = f.GetValue(c) as Object;
                    if (v == null) continue;
                    var m = map(v);
                    if (m != null && m != v && f.FieldType.IsInstanceOfType(m)) { f.SetValue(c, m); n++; }
                }
            return n;
        }

        private static Half MakeHalf(Transform canvas, float anchorX)
        {
            var go = new GameObject("CoopPopupHalf", typeof(RectTransform), typeof(RectMask2D));
            var rt = (RectTransform)go.transform;
            rt.SetParent(canvas, false);
            var canvasRect = ((RectTransform)canvas).rect;
            float s = CoopUi.HalfScale;
            rt.anchorMin = rt.anchorMax = new Vector2(anchorX, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(canvasRect.width * 0.5f / s, canvasRect.height / s);
            rt.anchoredPosition = Vector2.zero;
            rt.localScale = new Vector3(s, s, 1f);
            // Маска половины заходит за стык на 1 px экрана: RectMask2D округляет
            // край внутрь, и посередине экрана оставалась незатемнённая полоска.
            var mask = go.GetComponent<RectMask2D>();
            float over = 0.5f / s;
            mask.padding = anchorX < 0.5f ? new Vector4(0f, 0f, -over, 0f) : new Vector4(-over, 0f, 0f, 0f);
            var children = new List<Transform>();
            for (int i = 0; i < canvas.childCount; i++) { var ch = canvas.GetChild(i); if (ch != rt) children.Add(ch); }
            foreach (var ch in children)
            {
                ch.SetParent(rt, false);
                if (ch is RectTransform crt && Fit.TryGetValue(ch.name, out var fit))
                {
                    // окно целиком в половину: свой масштаб и центр по высоте
                    float r = fit.Key / s;
                    crt.localScale = new Vector3(r, r, 1f);
                    float hpx = canvasRect.height;
                    float dy = (hpx / 2f - fit.Value) / s;
                    crt.anchoredPosition += new Vector2(0f, dy);
                    // Затемнение вокруг окна (Container/Scrim, чёрный 88%) — как в оригинале
                    // на весь экран, то есть на всю половину: обратный масштаб и сдвиг.
                    var scrim = crt.Find("Container/Scrim") as RectTransform;
                    if (scrim != null)
                    {
                        Scrims.Add(new KeyValuePair<RectTransform, Vector3>(scrim, new Vector3(scrim.anchoredPosition.x, scrim.anchoredPosition.y, scrim.localScale.x)));
                        // С запасом 2%: ровно по половине затемнение на стыке не доходило
                        // до края на пиксель (замечание владельца 2026-12-06); лишнее режет маска половины.
                        scrim.localScale = new Vector3(1.02f / r, 1.02f / r, 1f);
                        scrim.anchoredPosition += new Vector2(0f, -dy / r);
                    }
                }
            }
            return new Half { Canvas = canvas, Container = rt, Children = children };
        }

        public static void Teardown()
        {
            foreach (var kv in Scrims)
                if (kv.Key != null) { kv.Key.localScale = new Vector3(kv.Value.z, kv.Value.z, 1f); kv.Key.anchoredPosition = new Vector2(kv.Value.x, kv.Value.y); }
            Scrims.Clear();
            foreach (var kv in Paused) if (kv.Key != null) PauseGame(kv.Key) = kv.Value;
            Paused.Clear();
            foreach (var h in Halves)
            {
                if (h.Canvas == null) continue;
                foreach (var ch in h.Children)
                {
                    if (ch == null) continue;
                    if (ch is RectTransform crt && Fit.TryGetValue(ch.name, out var fit))
                    {
                        crt.localScale = Vector3.one;
                        crt.anchoredPosition -= new Vector2(0f, (((RectTransform)h.Canvas).rect.height / 2f - fit.Value) / CoopUi.HalfScale);
                    }
                    ch.SetParent(h.Canvas, false);
                }
                if (h.Container != null) Object.Destroy(h.Container.gameObject);
            }
            Halves.Clear();
            foreach (var m in OtherMarkers.Values) if (m != null) Object.Destroy(m.gameObject);
            OtherMarkers.Clear();
            if (_p2Canvas != null) Object.Destroy(_p2Canvas);
            _p2Canvas = null; _p1Canvas = null;
        }

        // ------------------------------------------------ две лодки на карте

        private static readonly AccessTools.FieldRef<MapWindow, RectTransform> YouAreHere = AccessTools.FieldRefAccess<MapWindow, RectTransform>("youAreHereMarkerTransform");
        private static readonly AccessTools.FieldRef<MapWindow, Image> BoatImage = AccessTools.FieldRefAccess<MapWindow, Image>("boatImage");
        private static readonly AccessTools.FieldRef<MapWindow, Sprite[]> BoatSprites = AccessTools.FieldRefAccess<MapWindow, Sprite[]>("boatSprites");
        private static readonly AccessTools.FieldRef<MapWindow, float> Proportion = AccessTools.FieldRefAccess<MapWindow, float>("proportionOfWorldRepresentedOnMap");
        private static readonly Color OtherTint = new Color(0.55f, 0.85f, 1f, 1f);

        private static Vector2 MapPos(MapWindow w, Vector3 world) => new Vector2(world.x, world.z) * Proportion(w) / 0.95f;

        private static Sprite BoatSprite(MapWindow w, Transform boat)
        {
            var sprites = BoatSprites(w);
            if (sprites == null || sprites.Length == 0 || boat == null) return null;
            int i = Mathf.RoundToInt(boat.eulerAngles.y / 22.5f);   // как в MapWindow.Show
            return sprites[Mathf.Clamp(i, 0, sprites.Length - 1)];
        }

        [HarmonyPatch(typeof(MapWindow), "LateUpdate")]
        private static class MapLateUpdate
        {
            private static void Prefix(MapWindow __instance)
            {
                if (!CoopBoat.IsActive || __instance == null) return;
                var own = CoopContext.OwnerOf(__instance) ?? Seat.P1;
                var me = own == Seat.P1 ? CoopBoat.Primary : CoopBoat.Secondary;
                var other = own == Seat.P1 ? CoopBoat.Secondary : CoopBoat.Primary;
                var marker = YouAreHere(__instance);
                if (marker == null || me == null) return;

                // своя лодка: игра идёт и при открытой карте
                marker.anchoredPosition = MapPos(__instance, me.transform.position);
                var img = BoatImage(__instance);
                var sp = BoatSprite(__instance, me.transform);
                if (img != null && sp != null) img.sprite = sp;

                // лодка другого игрока
                if (other == null) return;
                if (!OtherMarkers.TryGetValue(__instance, out var om) || om == null)
                {
                    om = Object.Instantiate(marker.gameObject, marker.parent, false).GetComponent<RectTransform>();
                    om.name = "CoopOtherPlayerMarker";
                    om.SetSiblingIndex(marker.GetSiblingIndex());
                    foreach (var g in om.GetComponentsInChildren<Graphic>(true)) g.color = g.color * OtherTint;
                    OtherMarkers[__instance] = om;
                }
                om.anchoredPosition = MapPos(__instance, other.transform.position);
                om.localScale = marker.localScale;
                var oimg = img != null ? FindSame(om, marker, img.transform) : null;
                var osp = BoatSprite(__instance, other.transform);
                if (oimg != null && osp != null) oimg.sprite = osp;
            }
        }

        /// <summary>Тот же по пути объект в копии метки.</summary>
        private static Image FindSame(Transform copyRoot, Transform origRoot, Transform orig)
        {
            if (orig == origRoot) return copyRoot.GetComponent<Image>();
            var path = new List<int>();
            for (var t = orig; t != null && t != origRoot; t = t.parent) path.Insert(0, t.GetSiblingIndex());
            if (orig.parent == null || !orig.IsChildOf(origRoot)) return null;
            var c = copyRoot;
            foreach (var i in path) { if (i >= c.childCount) return null; c = c.GetChild(i); }
            return c.GetComponent<Image>();
        }
    }
}
