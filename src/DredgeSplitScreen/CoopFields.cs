using System;
using System.Collections.Generic;
using HarmonyLib;
using InControl;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Swapping singleton fields on seat change: the core context mechanism.
    ///
    /// Why not getter prefixes. Mono inlines auto-property getters (three IL
    /// instructions) into callers, bypassing Harmony: not everywhere, but
    /// unpredictably. E.g. AbilityRadial.Awake read GameManager.Input.Controls
    /// inlined, so P2's radial got the FIRST gamepad's buttons. Setters
    /// (set_Player / set_PlayerCamera) and TriggerGameUnloaded slipped past
    /// the same way.
    ///
    /// An inlined getter reads the FIELD. So the reliable way is to swap the
    /// field itself: on P1 -> P2 the fields get the second player's values, and
    /// on the way back the first player's. CoopContext tracks transitions: every
    /// Enter/Exit calls Reapply, and fields are touched only on an actual seat
    /// change, not for every scope.
    ///
    /// The swap is two-way: when leaving a seat, the field's current value is
    /// stored as that seat's value. If P2 code wrote to the field (the clone's
    /// Awake writes itself into GameManager.Player via an inlined setter), the
    /// write stays with P2 and doesn't leak to P1.
    ///
    /// P2's value is taken lazily from the provider on the first transition:
    /// P2's spyglass UI, for example, appears later than the boat. While the
    /// provider returns null, the field isn't swapped.
    /// </summary>
    internal static class CoopFields
    {
        private sealed class Slot
        {
            public string Name;
            public Func<object> Get;
            public Action<object> Set;
            public Func<object> P2Provider;
            public object P1, P2;
            public bool P2Ready, Swapped;
            public string Key;   // "Type.field", to detect duplicates
        }

        private static readonly List<Slot> Slots = new List<Slot>();
        private static Seat _applied = Seat.P1;
        private static bool _active;

        public static long Transitions { get; private set; }
        public static Seat Applied => _applied;
        public static bool Active => _active;

        // ------------------------------------------------------------ install

        public static void Install()
        {
            Uninstall();

            Add<GameManager, Player>("Player", () => GameManager.Instance, "<Player>k__BackingField",
                () => CoopBoat.Secondary);
            Add<GameManager, PlayerCamera>("PlayerCamera", () => GameManager.Instance, "<PlayerCamera>k__BackingField",
                () => CoopBoat.SecondaryCamera);
            Add<GameManager, PlayerAbilityManager>("PlayerAbilities", () => GameManager.Instance, "<PlayerAbilities>k__BackingField",
                () => CoopAbilities.P2Manager);
            // Speed, light etc. recomputed from each player's own inventory.
            Add<GameManager, PlayerStats>("PlayerStats", () => GameManager.Instance, "<PlayerStats>k__BackingField",
                () => CoopBoatData.P2Stats);
            // Own vibration: P2 vibrates via its own manager and gamepad (CoopVibration).
            Add<GameManager, VibrationManager>("Vibration", () => GameManager.Instance, "_vibrationManager",
                () => CoopVibration.P2);
            Add<DredgeInputManager, DredgeControlBindings>("Controls", () => GameManager.Instance?.Input, "controls",
                () => CoopInput.Player2Bindings);
            // Prompt icons: P2 always uses a gamepad, of its own style.
            AddValue<DredgeInputManager, BindingSourceType>("InputType", () => GameManager.Instance?.Input, "prevInputControlType",
                () => BindingSourceType.DeviceBindingSource);
            AddValue<DredgeInputManager, InputDeviceStyle>("DeviceStyle", () => GameManager.Instance?.Input, "prevInputDeviceStyle",
                () => CoopInput.Player2Device?.DeviceStyle ?? InputDeviceStyle.XboxOne);
            // Each player has their own input layer and action sets. DredgeInputManager.Update
            // updates only the active layer's set: with a shared layer, P1 opening the
            // inventory would stop P2's boat. P2 has its own set array (all actions
            // created on its behalf register there) and its own layer; its set is
            // updated by a separate pass (Patches: InputUpdateP2Patch).
            // P2 isn't docked when co-op starts, so its layer is BASE.
            Add<DredgeInputManager, DredgePlayerActionSet[]>("ActionSets", () => GameManager.Instance?.Input, "playerActionSets",
                NewActionSets);
            AddValue<DredgeInputManager, ActionLayer>("ActionLayer", () => GameManager.Instance?.Input, "activeActionLayer",
                () => ActionLayer.BASE);
            AddValue<DredgeInputManager, ActionLayer>("CachedActionLayer", () => GameManager.Instance?.Input, "cachedActionLayer",
                () => ActionLayer.BASE);

            _applied = Seat.P1;
            _active = true;
            Transitions = 0;
            WinchCore.Log.Info($"[SplitScreen] fields: {Slots.Count} singleton fields swap per seat");
        }

        /// <summary>Return the fields to the first player and forget everything.</summary>
        public static void Uninstall()
        {
            if (_active && _applied == Seat.P2) Switch(Seat.P1);
            Slots.Clear();
            _active = false;
            _applied = Seat.P1;
            _p2Sets = null;
        }

        // ----------------------------------------------- field safety net

        /// <summary>Snapshot of all of an object's fields, taken before the UI copy wakes up.</summary>
        public static Dictionary<System.Reflection.FieldInfo, object> Snapshot(object o)
        {
            var d = new Dictionary<System.Reflection.FieldInfo, object>();
            if (o == null) return d;
            for (var t = o.GetType(); t != null && t != typeof(UnityEngine.MonoBehaviour) && t != typeof(object); t = t.BaseType)
                foreach (var f in t.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public |
                                              System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly))
                {
                    try { d[f] = f.GetValue(o); } catch { }
                }
            return d;
        }

        /// <summary>
        /// Fields changed by the copy's wake-up that have no swap become swapped:
        /// P1's value is the one before, P2's the one after.
        /// Call from inside a P2 scope (swaps are currently on P2's seat).
        /// </summary>
        public static void AdoptChanges(object o, Dictionary<System.Reflection.FieldInfo, object> before, string reason)
        {
            if (o == null || before == null) return;
            foreach (var kv in before)
            {
                var f = kv.Key;
                object now;
                try { now = f.GetValue(o); } catch { continue; }
                bool same = f.FieldType.IsValueType ? Equals(now, kv.Value) : ReferenceEquals(now, kv.Value);
                if (same) continue;
                if (typeof(Delegate).IsAssignableFrom(f.FieldType)) continue;   // event subscriptions aren't seat state
                string key = f.DeclaringType.Name + "." + f.Name;
                if (Slots.Exists(x => x.Key == key)) continue;

                var owner = o;
                var field = f;
                Slots.Add(new Slot
                {
                    Key = key,
                    Name = "Adopted." + key,
                    Get = () => field.GetValue(owner),
                    Set = v => field.SetValue(owner, v),
                    P2Provider = () => now,
                    P1 = kv.Value,
                    P2 = now,
                    P2Ready = true,
                    Swapped = _applied == Seat.P2,
                });
                WinchCore.Log.Info($"[SplitScreen] fields: adopted {key} ({reason}): P1={Describe(kv.Value)} P2={Describe(now)}");
            }
        }

        private static string Describe(object v)
        {
            if (v == null) return "null";
            if (v is UnityEngine.Object uo) return uo == null ? "destroyed" : uo.GetType().Name + " \"" + uo.name + "\"";
            return v.ToString();
        }

        /// <summary>
        /// External swap with arbitrary Get/Set: a SaveData dictionary entry,
        /// the upgrade list, etc. (CoopBoatData). Register after Install and
        /// before the first transition to P2.
        /// </summary>
        public static void AddSlot(string name, Func<object> get, Action<object> set, Func<object> p2)
        {
            Slots.Add(new Slot { Name = name, Get = get, Set = set, P2Provider = p2 });
        }

        private static DredgePlayerActionSet[] _p2Sets;

        private static DredgePlayerActionSet[] NewActionSets()
        {
            if (_p2Sets != null) return _p2Sets;
            var p1 = GameManager.Instance?.Input == null ? null
                : AccessTools.FieldRefAccess<DredgeInputManager, DredgePlayerActionSet[]>("playerActionSets")(GameManager.Instance.Input);
            int n = p1?.Length ?? (int)ActionLayer.COUNT;
            _p2Sets = new DredgePlayerActionSet[n];
            for (int i = 0; i < n; i++) _p2Sets[i] = new DredgePlayerActionSet();
            return _p2Sets;
        }

        /// <summary>Reference field registered after Install (UI, GridManager).</summary>
        public static void AddField<TOwner, TField>(string name, Func<TOwner> owner, string field, Func<TField> p2)
            where TOwner : class where TField : class => Add(name, owner, field, p2);

        private static void Add<TOwner, TField>(string name, Func<TOwner> owner, string field, Func<TField> p2)
            where TOwner : class where TField : class
        {
            var r = AccessTools.FieldRefAccess<TOwner, TField>(field);
            Slots.Add(new Slot
            {
                Key = typeof(TOwner).Name + "." + field,
                Name = name,
                Get = () => { var o = owner(); return o == null ? null : r(o); },
                Set = v => { var o = owner(); if (o != null) r(o) = v as TField; },
                P2Provider = () => p2(),
            });
        }

        private static bool Same(object a, object b) => CoopRules.SameValue(a, b);

        /// <summary>Value-type field (float, bool, int), via compiled access.</summary>
        public static void AddValueField<TOwner, TField>(string name, Func<TOwner> owner, string field, Func<TField> p2)
            where TOwner : class where TField : struct => AddValue(name, owner, field, p2);

        private static void AddValue<TOwner, TField>(string name, Func<TOwner> owner, string field, Func<TField> p2)
            where TOwner : class where TField : struct
        {
            var r = AccessTools.FieldRefAccess<TOwner, TField>(field);
            Slots.Add(new Slot
            {
                Key = typeof(TOwner).Name + "." + field,
                Name = name,
                Get = () => { var o = owner(); return o == null ? (object)null : r(o); },
                Set = v => { var o = owner(); if (o != null && v is TField t) r(o) = t; },
                P2Provider = () => p2(),
            });
        }

        // ---------------------------------------------------------- transitions

        /// <summary>Bring fields in line with the current seat. Cheap if the seat hasn't changed.</summary>
        public static void Reapply()
        {
            if (!_active) return;
            var want = CoopContext.Current;
            if (want != _applied) Switch(want);
        }

        /// <summary>Stopwatch ticks spent on switching (for performance measurement).</summary>
        public static long SwitchTicks;

        private static void Switch(Seat to)
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            try { SwitchCore(to); }
            finally { SwitchTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0; }
        }

        private static void SwitchCore(Seat to)
        {
            foreach (var s in Slots)
            {
                try
                {
                    if (to == Seat.P2)
                    {
                        if (!s.P2Ready)
                        {
                            var v = s.P2Provider();
                            if (v == null || (v is UnityEngine.Object uo && uo == null)) continue;
                            s.P2 = v;
                            s.P2Ready = true;
                        }
                        s.P1 = s.Get();
                        // Don't rewrite equal values: a write costs more than a compare.
                        if (!Same(s.P1, s.P2)) s.Set(s.P2);
                        s.Swapped = true;
                    }
                    else if (s.Swapped)
                    {
                        s.P2 = s.Get();
                        if (!Same(s.P2, s.P1)) s.Set(s.P1);
                        s.Swapped = false;
                    }
                }
                catch (Exception e)
                {
                    WinchCore.Log.Warn($"[SplitScreen] fields: swap {s.Name} failed: {e.Message}");
                }
            }
            _applied = to;
            Transitions++;
        }

        /// <summary>The field's value for the given seat, without touching the field.</summary>
        public static object ValueFor(string name, Seat seat)
        {
            foreach (var s in Slots)
            {
                if (s.Name != name) continue;
                if (seat == _applied) return s.Get();
                return seat == Seat.P1 ? (s.Swapped ? s.P1 : s.Get()) : (s.P2Ready ? s.P2 : null);
            }
            return null;
        }

        public static string Snapshot()
        {
            int ready = 0;
            foreach (var s in Slots) if (s.P2Ready) ready++;
            return $"fields: applied={_applied} transitions={Transitions} p2Ready={ready}/{Slots.Count}";
        }
    }
}
