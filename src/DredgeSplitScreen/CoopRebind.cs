using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Shared rebinding of the clone's actions to the second binding set.
    ///
    /// Idea: instead of creating new wrappers, redirect the inner field
    /// DredgePlayerActionBase.playerAction of the existing ones to the matching
    /// action of the second set.
    ///
    /// This matters: a wrapper carries subscriptions (OnPressBegin, OnPressComplete and others)
    /// that the owning component set up in its Start. A new wrapper would
    /// lose them, and the component would stop reacting at all. Also the wrapper
    /// already has the right actionLayer and is already registered in DredgeInputManager.
    ///
    /// The match is found via DredgeControlBindings fields: we look at which field
    /// of the vanilla set the current playerAction is, and take the field of the same name
    /// from the second player's set.
    /// </summary>
    internal static class CoopRebind
    {
        private sealed class RefComparer : IEqualityComparer<object>
        {
            public new bool Equals(object a, object b) => ReferenceEquals(a, b);
            public int GetHashCode(object o) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
        }

        public static int RebindHierarchy(GameObject root, DredgeControlBindings from, DredgeControlBindings to)
        {
            var map = BuildMap(from);

            var innerField = AccessTools.Field(typeof(DredgePlayerActionBase), "playerAction");
            if (innerField == null)
            {
                WinchCore.Log.Error("[SplitScreen] rebind: DredgePlayerActionBase.playerAction not found");
                return 0;
            }

            int rebound = 0, unmatched = 0;
            var details = new List<string>();

            foreach (var comp in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (comp == null) continue;
                foreach (var f in FieldsOf(comp.GetType()))
                {
                    if (!typeof(DredgePlayerActionBase).IsAssignableFrom(f.FieldType)) continue;

                    DredgePlayerActionBase wrapper;
                    try { wrapper = f.GetValue(comp) as DredgePlayerActionBase; }
                    catch { continue; }
                    if (wrapper == null) continue;

                    object inner = innerField.GetValue(wrapper);
                    if (inner == null || !map.TryGetValue(inner, out var bindingField))
                    {
                        unmatched++;
                        continue;
                    }

                    object replacement = bindingField.GetValue(to);
                    if (replacement == null) { unmatched++; continue; }

                    innerField.SetValue(wrapper, replacement);
                    rebound++;
                    details.Add($"{comp.GetType().Name}.{f.Name} -> {bindingField.Name}");
                }
            }

            WinchCore.Log.Info(
                $"[SplitScreen] rebind: {rebound} actions repointed, {unmatched} unmatched\n    " +
                string.Join("\n    ", details.ToArray()));
            return rebound;
        }

        /// <summary>
        /// Second pass: actions that are not stored in any field.
        ///
        /// PlayerCamera.Start creates a SECOND DredgePlayerActionPress (the one that
        /// sends OnCameraMovePressBegin/End) as a local variable and passes it
        /// only to DredgeInputManager.AddActionListener. It never lands in a field,
        /// so RebindHierarchy does not see it, and in the clone it stays bound
        /// to the first gamepad.
        ///
        /// Such actions are taken from DredgeInputManager.playerActionSets:
        /// AddActionListener puts them into DredgePlayerActionSet.playerActions.
        /// The owner is determined by the targets of the OnPress* delegates: it is the component
        /// that subscribed in its Start.
        /// </summary>
        public static int RebindRegistered(GameObject root, DredgeControlBindings from, DredgeControlBindings to)
        {
            var map = BuildMap(from);
            var innerField = AccessTools.Field(typeof(DredgePlayerActionBase), "playerAction");
            if (innerField == null) return 0;

            var sets = AccessTools.Field(typeof(DredgeInputManager), "playerActionSets")
                                  ?.GetValue(GameManager.Instance.Input) as Array;
            if (sets == null) { WinchCore.Log.Warn("[SplitScreen] rebind2: no playerActionSets"); return 0; }

            var listField = AccessTools.Field(typeof(DredgePlayerActionSet), "playerActions");
            var delegateFields = new[] { "OnPressComplete", "OnPressBegin", "OnPressEnd", "OnPressHold" };

            int rebound = 0;
            var details = new List<string>();

            foreach (var set in sets)
            {
                if (set == null) continue;
                if (!(listField?.GetValue(set) is System.Collections.IEnumerable actions)) continue;

                foreach (var a in actions)
                {
                    if (!(a is DredgePlayerActionBase action)) continue;

                    object inner = innerField.GetValue(action);
                    if (inner == null || !map.TryGetValue(inner, out var bindingField)) continue;

                    string owner = OwnerOf(action, delegateFields, root);
                    if (owner == null) continue;

                    object replacement = bindingField.GetValue(to);
                    if (replacement == null) continue;

                    innerField.SetValue(action, replacement);
                    rebound++;
                    details.Add($"{owner} -> {bindingField.Name}");
                }
            }

            if (rebound > 0)
                WinchCore.Log.Info($"[SplitScreen] rebind2: {rebound} orphan actions repointed\n    " +
                                   string.Join("\n    ", details.ToArray()));
            else
                WinchCore.Log.Info("[SplitScreen] rebind2: no orphan actions found");
            return rebound;
        }

        /// <summary>
        /// Name of the action's owner if at least one OnPress* subscriber is a component
        /// in the root hierarchy. Otherwise null.
        /// </summary>
        private static string OwnerOf(DredgePlayerActionBase action, string[] delegateFields, GameObject root)
        {
            foreach (var name in delegateFields)
            {
                var f = AccessTools.Field(typeof(DredgePlayerActionBase), name);
                if (!(f?.GetValue(action) is Delegate d)) continue;

                foreach (var part in d.GetInvocationList())
                {
                    if (!(part.Target is Component c) || c == null) continue;
                    if (!c.transform.IsChildOf(root.transform)) continue;
                    return $"{c.GetType().Name}.{part.Method.Name}";
                }
            }
            return null;
        }

        private static Dictionary<object, FieldInfo> BuildMap(DredgeControlBindings from)
        {
            var map = new Dictionary<object, FieldInfo>(new RefComparer());
            foreach (var f in typeof(DredgeControlBindings).GetFields(
                         BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                var v = f.GetValue(from);
                if (v != null) map[v] = f;
            }
            return map;
        }

        private static IEnumerable<FieldInfo> FieldsOf(Type t)
        {
            const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic |
                                       BindingFlags.Instance | BindingFlags.DeclaredOnly;
            while (t != null && t != typeof(MonoBehaviour) && t != typeof(object))
            {
                foreach (var f in t.GetFields(Flags)) yield return f;
                t = t.BaseType;
            }
        }
    }
}
