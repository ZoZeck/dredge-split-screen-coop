using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Camera.main — камера того игрока, от имени которого идёт код.
    ///
    /// Интерфейс, привязанный к миру (кнопки причала над зданиями —
    /// DestinationButton, BoatActionsDestinationUI, линии TIR; бинокль;
    /// значки, масштабируемые по расстоянию; компас), считает экранные
    /// координаты через Camera.main, то есть всегда через камеру P1. У P2
    /// кнопки причала уезжали за экран, бинокль смотрел камерой P1.
    ///
    /// Camera.main — внутренний вызов движка, его не пропатчить. Он ищет
    /// включённую камеру с тегом MainCamera, поэтому на время методов из
    /// списка ниже, выполняемых от имени P2, тег переезжает на камеру P2.
    /// Вне этих методов (и для P1) всё как в ванили. Методы — только те, что
    /// реально берут Camera.main (dump/calls.csv), переключений немного.
    /// </summary>
    [HarmonyPatch]
    internal static class CoopMainCamera
    {
        private const string MainTag = "MainCamera";
        private static int _depth;
        private static string _cam1Tag, _cam2Tag;

        private static readonly (Type type, string method)[] Targets =
        {
            (typeof(BoatActionsDestinationUI), "LateUpdate"),
            (typeof(DestinationButton), "LateUpdate"),
            (typeof(TIRDestinationButton), "UpdateLine"),
            (typeof(SpyglassUI), "LateUpdate"),
            (typeof(SpyglassMapStamp), "LateUpdate"),
            (typeof(SpyglassAbility), "Update"),
            (typeof(FollowCameraInWorld), "Update"),
            (typeof(DistanceScaler), "Update"),
            (typeof(CompassUI), "Awake"),
            (typeof(CameraAbility), "Init"),
        };

        private static IEnumerable<MethodBase> TargetMethods()
        {
            foreach (var (type, name) in Targets)
            {
                var m = AccessTools.Method(type, name);
                if (m == null) WinchCore.Log.Warn($"[SplitScreen] maincamera: {type.Name}.{name} not found");
                else yield return m;
            }
        }

        private static void Prefix(object __instance, out bool __state)
        {
            __state = false;
            if (!CoopBoat.IsActive) return;
            // Чей объект: кнопки причала создаются уже после установки патчей
            // владельцев, и их LateUpdate идёт без контекста — берём владельца
            // самого объекта, а для ничьих — текущее место.
            var seat = (__instance is Component comp ? CoopContext.OwnerOf(comp) : null) ?? CoopContext.Current;
            if (seat != Seat.P2) return;
            var c1 = CoopBoat.Cam1; var c2 = CoopBoat.Cam2;
            if (c1 == null || c2 == null) return;
            if (_depth++ == 0)
            {
                _cam1Tag = c1.tag; _cam2Tag = c2.tag;
                c1.tag = "Untagged";
                c2.tag = MainTag;
            }
            __state = true;
        }

        private static Exception Finalizer(Exception __exception, bool __state)
        {
            if (__state && --_depth == 0)
            {
                var c1 = CoopBoat.Cam1; var c2 = CoopBoat.Cam2;
                if (c2 != null) c2.tag = _cam2Tag ?? "Untagged";
                if (c1 != null) c1.tag = _cam1Tag ?? MainTag;
            }
            return __exception;
        }
    }
}
