using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Camera.main is the camera of the player whose code is running.
    ///
    /// World-anchored UI (dock buttons above buildings —
    /// DestinationButton, BoatActionsDestinationUI, TIR lines; spyglass;
    /// distance-scaled icons; compass) computes screen
    /// coordinates via Camera.main, i.e. always via P1's camera. For P2
    /// the dock buttons slid off screen and the spyglass looked through P1's camera.
    ///
    /// Camera.main is an internal engine call and cannot be patched. It looks for
    /// an enabled camera tagged MainCamera, so for the duration of the methods
    /// listed below, when run on behalf of P2, the tag moves to P2's camera.
    /// Outside these methods (and for P1) everything is as in vanilla. Only methods that
    /// actually read Camera.main are listed (calls.csv from tools/asmdump), so there are few switches.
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
            // Whose object: dock buttons are created after the owner patches are
            // installed, and their LateUpdate runs without a context — take the owner
            // of the object itself, and for ownerless ones the current scope.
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
