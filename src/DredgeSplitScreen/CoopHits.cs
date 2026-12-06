using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Касания мира с лодкой срабатывают для той лодки, которой коснулись.
    ///
    /// Монстры, смерчи, тёмные всплески, грибы, споры, триггеры появления
    /// монстров узнают о лодке из OnTriggerEnter / OnCollisionEnter своего
    /// объекта: проверяют тег «Player» у задевшего коллайдера и дальше берут
    /// GameManager.Player. Без этой врезки такой объект «ничей» и выполняется
    /// от имени P1 — удар по P2 записывался в трюм P1.
    ///
    /// Врезка: для каждого игрового типа с OnTrigger* / OnCollision* вызов
    /// открывает область того, кому принадлежит задевший коллайдер. Если
    /// у самого компонента есть владелец (он на лодке или камере) — область
    /// владельца, как у остальных методов жизненного цикла.
    ///
    /// Правило владельца (2026-12-06): кого ударили, тот и получил урон.
    /// </summary>
    internal static class CoopHits
    {
        private static readonly string[] Names =
            { "OnTriggerEnter", "OnTriggerStay", "OnTriggerExit",
              "OnCollisionEnter", "OnCollisionStay", "OnCollisionExit" };

        private static bool _installed;
        public static readonly List<string> PatchedNames = new List<string>();

        public static void Install()
        {
            if (_installed) return;
            _installed = true;

            var prefix = new HarmonyMethod(typeof(CoopHits), nameof(Prefix));
            var finalizer = new HarmonyMethod(typeof(CoopHits), nameof(Finalizer));
            foreach (var t in typeof(Player).Assembly.GetTypes())
            {
                if (!typeof(MonoBehaviour).IsAssignableFrom(t)) continue;
                foreach (var name in Names)
                {
                    MethodInfo m = null;
                    foreach (var pt in new[] { typeof(Collider), typeof(Collision) })
                    {
                        m = t.GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly,
                                        null, new[] { pt }, null);
                        if (m != null) break;
                    }
                    if (m == null || m.IsAbstract) continue;
                    try
                    {
                        Loader.HarmonyInstance.Patch(m, prefix: prefix, finalizer: finalizer);
                        PatchedNames.Add(t.Name + "." + name);
                    }
                    catch (Exception e)
                    {
                        WinchCore.Log.Warn($"[SplitScreen] hits: patch {t.Name}.{name} failed: {e.Message}");
                    }
                }
            }
            WinchCore.Log.Info($"[SplitScreen] hits: patched {PatchedNames.Count} trigger/collision methods");
        }

        /// <summary>Чья лодка у этого коллайдера (null — не лодка).</summary>
        public static Seat? SeatOf(Collider c)
        {
            if (c == null) return null;
            var rb = c.attachedRigidbody;
            return CoopContext.OwnerOf(c) ?? (rb != null ? CoopContext.OwnerOf(rb) : null);
        }

        private static void Prefix(object __instance, object[] __args)
        {
            Seat? seat = null;
            if (CoopBoat.IsActive)
            {
                if (__instance is Component self) seat = CoopContext.OwnerOf(self);
                if (seat == null && __args != null && __args.Length == 1)
                {
                    var other = __args[0] as Collider ?? (__args[0] as Collision)?.collider;
                    seat = SeatOf(other);
                }
            }
            CoopContext.Enter(seat);
        }

        private static Exception Finalizer(Exception __exception)
        {
            CoopContext.Exit();
            return __exception;
        }
    }
}
