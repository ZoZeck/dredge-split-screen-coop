using System;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Точка входа, которую вызывает Winch (см. Entrypoint в mod_meta.json).
    /// </summary>
    public class Loader
    {
        public const string Guid = "ZoZeck.DredgeSplitScreenCoop";

        internal static Harmony HarmonyInstance;

        public static void Initialize()
        {
            WinchCore.Log.Info("[SplitScreen] " + CoopTrace.StartLine());

            try
            {
                HarmonyInstance = new Harmony(Guid);
                HarmonyInstance.PatchAll(typeof(Loader).Assembly);
                WinchCore.Log.Info($"[SplitScreen] Harmony attached, patched methods: {HarmonyInstance.GetPatchedMethods().Count()}");

                // Шина событий держится на переписывании аргумента аксессора —
                // сперва убеждаемся, что механизм работает.
                if (CoopEvents.ArgsWriteBackWorks(HarmonyInstance))
                    CoopEvents.Install(HarmonyInstance);
                else
                    WinchCore.Log.Error("[SplitScreen] events: argument rewrite NOT supported — event routing disabled");
                CoopVibration.Install(HarmonyInstance);
            }
            catch (Exception e)
            {
                WinchCore.Log.Error($"[SplitScreen] Harmony failed: {e}");
                return;
            }

            CoopTrace.Open();
            CoopSaves.Init();
#if COOPTEST
            CoopTest.Init();
            CoopAutorun.Init();
#endif

            var go = new GameObject("DredgeSplitScreen");
            go.AddComponent<SplitScreenBehaviour>();
            UnityEngine.Object.DontDestroyOnLoad(go);
        }
    }
}
