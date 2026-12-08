using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// World contacts with a boat fire for the boat that was touched.
    ///
    /// Monsters, waterspouts, dark splashes, mushrooms, spores and monster spawn
    /// triggers learn about the boat from their object's OnTriggerEnter /
    /// OnCollisionEnter: they check the "Player" tag on the touching collider and then take
    /// GameManager.Player. Without this hook such an object has no owner and runs
    /// as P1 — a hit on P2 landed in P1's hold.
    ///
    /// Hook: for every game type with OnTrigger* / OnCollision*, the call
    /// opens the scope of whoever owns the touching collider. If the component
    /// itself has an owner (it sits on a boat or camera), the owner's scope
    /// is used, as for the other lifecycle methods.
    ///
    /// Project owner's rule (2026-12-06): whoever got hit takes the damage.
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

        /// <summary>Whose boat this collider belongs to (null — not a boat).</summary>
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
