using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization.Formatters.Binary;
using HarmonyLib;
using UnityEngine;
using Winch.Core;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Goal 5: the second player has their own boat — hold, trawl, hull, upgrades,
    /// paint, flag — and all of it survives a game restart.
    ///
    /// How the game does it. Everything lives in one SaveData:
    ///   Inventory  = grids[GridKey.INVENTORY]      hold AND equipment: engines,
    ///   TrawlNet   = grids[GridKey.TRAWL_NET]      rods, lights are grid items
    ///   HullTier, LastSelectedAbility, colours, flag — entries in variable dictionaries
    ///   purchased upgrades — the upgradeIdsOwned list
    /// PlayerStats computes speed, light etc. by iterating the items of
    /// SaveData.Inventory.
    ///
    /// Shared (user's decision): money, storage (grids[STORAGE]),
    /// story-unlocked abilities, the whole world state.
    ///
    /// Same mechanism as for singletons (CoopFields): on entering P2's seat
    /// the dictionary entries and the list are swapped for the second boat's data,
    /// and restored on exit. Any code reading SaveData.Inventory on behalf of P2 — its
    /// PlayerController, its Harvester, the fishing UI under its focus — sees
    /// the second boat's hold. Inlined Mono getters don't matter: the dictionary
    /// entry itself is swapped.
    ///
    /// Storage. The game writes the whole SaveData via BinaryFormatter. P2's data
    /// uses the same serializable types, so it is written the same way to a sidecar file
    /// next to the mod, p2-slot{N}.bin, when the game saves (patch on
    /// SaveManager). Only a graph of game and mscorlib types: a type from the mod
    /// assembly might not be found by BinaryFormatter on read.
    ///
    /// First co-op start on a slot: P2's boat is a copy of P1's equipment and hull
    /// with an empty hold and empty trawl (working assumption).
    /// </summary>
    internal static class CoopBoatData
    {
        private const int FormatVersion = CoopRules.P2FormatVersion;   // 2: + dock and position of P2's boat

        /// <summary>P2's dock and position from the file (null — no file: P2 spawns next to P1).</summary>
        public static string SavedDockId { get; private set; }
        public static int SavedDockSlot { get; private set; } = -1;

        // SaveData variables that belong to the boat. Names of SaveData constant
        // fields; the keys themselves are read from them at runtime.
        private static readonly string[] BoatVarFields =
        {
            "VAR_HULL_TIER_NAME", "VAR_LAST_SELECTED_ABILITY",
            "VAR_HULL_COLOR_INDEX", "VAR_ROOF_COLOR_INDEX", "VAR_HAS_CHANGED_BOAT_COLORS",
            "VAR_IS_BOAT_BUNTING_ENABLED", "VAR_BOAT_FLAG_STYLE",
        };

        private static readonly string[] VarDicts =
            { "intVariables", "boolVariables", "stringVariables", "floatVariables", "decimalVariables" };

        /// <summary>"No such variable" — for CoopFields slots, where null means "not ready".</summary>
        private sealed class Absent { public static readonly Absent Value = new Absent(); }

        private static readonly AccessTools.FieldRef<SaveData, Dictionary<GridKey, SerializableGrid>> Grids =
            AccessTools.FieldRefAccess<SaveData, Dictionary<GridKey, SerializableGrid>>("grids");
        private static readonly AccessTools.FieldRef<SaveData, List<string>> Upgrades =
            AccessTools.FieldRefAccess<SaveData, List<string>>("upgradeIdsOwned");

        // ---- second boat's data ----
        private static SerializableGrid _inventory, _trawl;
        private static List<string> _upgrades;
        private static Dictionary<string, object> _vars;

        // cache for F11/F10 within one loaded game
        private static SaveData _cachedFor;
        private static int _cachedSlot = -1;

        public static PlayerStats P2Stats { get; private set; }
        private static GameObject _statsObject;

        public static bool Ready => _inventory != null;

        private static SaveData Sd => GameManager.Instance?.SaveData;

        // =========================================================== setup

        /// <summary>
        /// Load or create P2's boat data and register the swaps.
        /// Call after CoopFields.Install and BEFORE cloning the boat: its Awake must
        /// already see P2's hull and paint.
        /// </summary>
        public static void Prepare()
        {
            var sd = Sd;
            if (sd == null) throw new Exception("no SaveData");
            int slot = ActiveSlot();

            // The dock the boat is moored at (where it returns after loading and
            // respawns) is per player. Player.Dock writes it to the shared
            // SaveData on behalf of whoever docked: if P2 docked last, after a
            // restart P1's boat ended up at P2's dock. The file gets P1's
            // values (saving runs as P1, SaveAsP1Patch); P2
            // starts at P1's dock — just as it spawns next to P1.
            string dockId0 = sd.dockId;
            int dockSlot0 = sd.dockSlotIndex;
            // P2's dock from the file — values are taken on entering P2's seat (after the file is loaded below).
            Func<object> p2Dock = () => SavedDockId ?? dockId0;
            Func<object> p2Slot = () => SavedDockId != null ? SavedDockSlot : dockSlot0;
            CoopFields.AddSlot("Save.dockId",
                () => Sd?.dockId,
                v => { if (Sd != null) Sd.dockId = v as string; },
                () => p2Dock());
            CoopFields.AddSlot("Save.dockSlotIndex",
                () => Sd == null ? (object)0 : Sd.dockSlotIndex,
                v => { if (Sd != null && v is int i) Sd.dockSlotIndex = i; },
                () => p2Slot());

            if (ReferenceEquals(_cachedFor, sd) && _cachedSlot == slot && _inventory != null)
            {
                WinchCore.Log.Info($"[SplitScreen] boat data: reusing in-memory P2 boat for slot {slot}");
            }
            else
            {
                Clear();
                SavedDockId = null; SavedDockSlot = -1;
                string path = SidecarPath(slot);
                if (path != null && File.Exists(path) && TryLoad(path)) { }
                else CreateInitial(sd, slot);
                _cachedFor = sd;
                _cachedSlot = slot;
            }

            RegisterSlots();
            WinchCore.Log.Info($"[SplitScreen] boat data: P2 {Describe(Seat.P2)} | P1 {Describe(Seat.P1)}");
        }

        private static void RegisterSlots()
        {
            CoopFields.AddSlot("Grid.INVENTORY",
                () => GetGrid(GridKey.INVENTORY), v => SetGrid(GridKey.INVENTORY, v), () => _inventory);
            CoopFields.AddSlot("Grid.TRAWL_NET",
                () => GetGrid(GridKey.TRAWL_NET), v => SetGrid(GridKey.TRAWL_NET, v), () => _trawl);
            CoopFields.AddSlot("Upgrades",
                () => Sd == null ? null : Upgrades(Sd),
                v => { if (Sd != null && v is List<string> l) Upgrades(Sd) = l; },
                () => _upgrades);

            foreach (var key in BoatVarKeys())
            {
                var k = key;
                CoopFields.AddSlot("Var." + k, () => GetVar(k), v => SetVar(k, v),
                    () => _vars != null && _vars.TryGetValue(k, out var val) ? val : Absent.Value);
            }
        }

        // =============================================== first boat for P2

        /// <summary>P2's first boat: a copy of boat 1 or, if "New boat" was chosen under "From single-player", as at game start.</summary>
        private static void CreateInitial(SaveData sd, int slot)
        {
            string mark = CoopSaves.IsCoop && slot >= 0 ? CoopSaves.P2NewBoatMark(slot) : null;
            if (CoopRules.Boat2From(false, mark != null && File.Exists(mark)) == CoopRules.Boat2Source.NewBoat && CreateFresh(sd)) return;
            CreateFromP1(sd);
        }

        /// <summary>
        /// New boat as at game start (project owner's decision, 2026-12-07): hold, trawl,
        /// hull and boat variables come from the new-game template (SaveDataTemplate, the same
        /// way SaveManager.CreateSaveData creates a save), no upgrades. The hold grid
        /// matches the template's hull.
        /// </summary>
        private static bool CreateFresh(SaveData sd)
        {
            try
            {
                var cfg = GameManager.Instance.GameConfigData;
                var fresh = new SaveData(cfg.SaveDataTemplate);
                var swap = AccessTools.Method(typeof(SaveManager), "TrySwapBasicRodForPreorderRod");
                try { swap?.Invoke(GameManager.Instance.SaveManager, new object[] { fresh }); } catch { }

                var grids = Grids(fresh);
                int tier = fresh.HullTier;
                _inventory = grids.TryGetValue(GridKey.INVENTORY, out var inv) && inv != null ? (SerializableGrid)DeepCopy(inv) : null;
                _trawl = grids.TryGetValue(GridKey.TRAWL_NET, out var tr) && tr != null ? (SerializableGrid)DeepCopy(tr) : null;
                if (_inventory == null) { WinchCore.Log.Warn("[SplitScreen] boat data: new-game template has no inventory — copying boat 1 instead"); return false; }
                InitGrid(_inventory, cfg.GetGridConfigForHullTier(tier));
                if (_trawl != null) InitGrid(_trawl, cfg.GetGridConfigForKey(GridKey.TRAWL_NET));
                _upgrades = new List<string>(Upgrades(fresh) ?? new List<string>());

                _vars = new Dictionary<string, object>();
                foreach (var key in BoatVarKeys())
                    foreach (var name in VarDicts)
                        if (AccessTools.Field(typeof(SaveData), name)?.GetValue(fresh) is System.Collections.IDictionary d && d.Contains(key))
                        { _vars[key] = d[key]; break; }
                // hull set explicitly, even if the template relies on the default value
                var tierKey = ReadVarName("VAR_HULL_TIER_NAME");
                if (!string.IsNullOrEmpty(tierKey) && !_vars.ContainsKey(tierKey)) _vars[tierKey] = tier;

                AssignDistinctColour(sd);
                WinchCore.Log.Info($"[SplitScreen] boat data: no saved P2 boat — new boat as at game start (hull tier {tier}, {SpatialItems(_inventory)?.Count ?? 0} items, {_upgrades.Count} upgrades)");
                return true;
            }
            catch (Exception e)
            {
                WinchCore.Log.Warn($"[SplitScreen] boat data: new boat failed ({e.Message}) — copying boat 1 instead");
                Clear();
                return false;
            }
        }

        private static void CreateFromP1(SaveData sd)
        {
            var grids = Grids(sd);

            _inventory = CloneGrid(grids, GridKey.INVENTORY, keepEquipmentOnly: true);
            _trawl = CloneGrid(grids, GridKey.TRAWL_NET, keepEquipmentOnly: false, emptyAll: true);
            _upgrades = new List<string>(Upgrades(sd) ?? new List<string>());

            _vars = new Dictionary<string, object>();
            foreach (var key in BoatVarKeys())
            {
                var v = GetVar(key);
                if (!(v is Absent)) _vars[key] = v;
            }

            AssignDistinctColour(sd);
            WinchCore.Log.Info("[SplitScreen] boat data: no saved P2 boat — created from P1 (equipment and hull, empty hold)");
        }

        /// <summary>
        /// Boat 2 gets a different colour by default (project owner's decision, 2026-12-07):
        /// hull — the game palette colour most different from boat 1's hull;
        /// roof — same as boat 1. Can be repainted at the shipwright; identical
        /// colours are allowed.
        /// </summary>
        private static void AssignDistinctColour(SaveData sd)
        {
            try
            {
                var cust = CoopBoat.Primary != null ? CoopBoat.Primary.GetComponentInChildren<PlayerColorCustomizer>(true) : null;
                if (cust == null) { WinchCore.Log.Warn("[SplitScreen] boat data: no colour customizer — P2 keeps P1 colours"); return; }
                var hulls = AccessTools.Field(typeof(PlayerColorCustomizer), "hullColors").GetValue(cust) as List<Color>;
                var defHull = AccessTools.Field(typeof(PlayerColorCustomizer), "defaultHullColorIndices").GetValue(cust) as Dictionary<int, int>;
                var defRoof = AccessTools.Field(typeof(PlayerColorCustomizer), "defaultRoofColorIndices").GetValue(cust) as Dictionary<int, int>;
                if (hulls == null || hulls.Count < 2) return;
                int tier = sd.HullTier;
                bool changed = sd.HasChangedBoatColors;
                int p1Hull = changed ? sd.HullColorIndex : defHull != null && defHull.TryGetValue(tier, out var h) ? h : 0;
                int p1Roof = changed ? sd.RoofColorIndex : defRoof != null && defRoof.TryGetValue(tier, out var r) ? r : 0;
                int p2Hull = CoopRules.DistinctColour(hulls.Select(c => (c.r, c.g, c.b)).ToList(), p1Hull);
                _vars[ReadVarName("VAR_HULL_COLOR_INDEX")] = p2Hull;
                _vars[ReadVarName("VAR_ROOF_COLOR_INDEX")] = p1Roof;
                _vars[ReadVarName("VAR_HAS_CHANGED_BOAT_COLORS")] = true;
                WinchCore.Log.Info($"[SplitScreen] boat data: P2 hull colour {p2Hull} (P1 {p1Hull}), roof {p1Roof}");
            }
            catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] boat data: P2 colour failed: {e.Message}"); }
        }

        private static SerializableGrid CloneGrid(Dictionary<GridKey, SerializableGrid> grids, GridKey key,
                                                  bool keepEquipmentOnly, bool emptyAll = false)
        {
            if (!grids.TryGetValue(key, out var src) || src == null) return null;
            var config = src.GridConfiguration;
            var copy = (SerializableGrid)DeepCopy(src);

            var items = SpatialItems(copy);
            if (items != null)
            {
                int before = items.Count;
                if (emptyAll) items.Clear();
                else if (keepEquipmentOnly)
                    items.RemoveAll(i => !IsEquipment(i));
                WinchCore.Log.Info($"[SplitScreen] boat data: {key} copied, items {before} -> {items.Count}");
            }

            InitGrid(copy, config);
            return copy;
        }

        private static bool IsEquipment(SpatialItemInstance i)
        {
            try
            {
                var data = i?.GetItemData<SpatialItemData>();
                return data != null && data.itemType == ItemType.EQUIPMENT;
            }
            catch { return false; }
        }

        // ============================================================ storage

        /// <summary>Write the sidecar file. Called from the game's save patch.</summary>
        public static void SaveSidecar()
        {
            if (!CoopFields.Active || !Ready) return;
            if (!CoopSaves.IsCoop) return;
            int slot = ActiveSlot();
            try
            {
                // P2 seat values, without touching the fields (saving runs as P1).
                var inv = CoopFields.ValueFor("Grid.INVENTORY", Seat.P2) as SerializableGrid ?? _inventory;
                var trawl = CoopFields.ValueFor("Grid.TRAWL_NET", Seat.P2) as SerializableGrid ?? _trawl;
                var ups = CoopFields.ValueFor("Upgrades", Seat.P2) as List<string> ?? _upgrades;
                var vars = new Dictionary<string, object>();
                foreach (var key in BoatVarKeys())
                {
                    var v = CoopFields.ValueFor("Var." + key, Seat.P2);
                    if (v != null && !(v is Absent)) vars[key] = v;
                }

                var dockId = CoopFields.ValueFor("Save.dockId", Seat.P2) as string;
                int dockSlot = CoopFields.ValueFor("Save.dockSlotIndex", Seat.P2) is int ds ? ds : -1;
                var payload = new object[] { FormatVersion, inv, trawl, ups, vars, dockId, dockSlot };
                string path = SidecarPath(slot);
                using (var fs = File.Create(path))
                    new BinaryFormatter().Serialize(fs, payload);
                // Boat 2 written — the "new boat" mark is no longer needed.
                string mark = CoopSaves.P2NewBoatMark(slot);
                if (File.Exists(mark)) File.Delete(mark);

                _inventory = inv; _trawl = trawl; _upgrades = ups; _vars = vars;
                WinchCore.Log.Info($"[SplitScreen] boat data: P2 boat saved to {Path.GetFileName(path)} ({Describe(Seat.P2)})");
            }
            catch (Exception e)
            {
                WinchCore.Log.Error($"[SplitScreen] boat data: save failed: {e}");
            }
        }

        /// <summary>Copy of boat 2's file next to it; null on failure.</summary>
        private static string KeepCopy(string path, string why)
        {
            try
            {
                string name = CoopRules.P2KeptCopyName(Path.GetFileName(path), why, DateTime.Now.ToString("yyyyMMdd-HHmmss"));
                string copy = Path.Combine(Path.GetDirectoryName(path) ?? "", name);
                File.Copy(path, copy, false);
                return name;
            }
            catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] boat data: cannot keep a copy of {Path.GetFileName(path)}: {e.Message}"); return null; }
        }

        private static bool TryLoad(string path)
        {
            try
            {
                object[] payload;
                using (var fs = File.OpenRead(path))
                    payload = (object[])new BinaryFormatter().Deserialize(fs);

                var status = CoopRules.P2FileStatus(payload.Length > 0 ? payload[0] : null, payload.Length);
                if (status == CoopRules.P2File.Unreadable)
                    throw new Exception($"unknown format (version {(payload.Length > 0 ? payload[0] : "none")}, {payload.Length} fields)");
                if (status == CoopRules.P2File.Newer)
                {
                    // Mod rolled back: file written by a newer version. Read the known fields;
                    // the next save will write this format without the new fields,
                    // so first keep a copy of the file as is.
                    KeepCopy(path, "newer");
                    WinchCore.Log.Warn($"[SplitScreen] boat data: {Path.GetFileName(path)} is from a newer mod version ({payload[0]} > {FormatVersion}); reading known fields, copy kept");
                }
                if (CoopRules.P2FileHasDock(payload[0], payload.Length))
                {
                    SavedDockId = payload[5] as string;
                    SavedDockSlot = payload[6] is int sl ? sl : -1;
                }

                _inventory = payload[1] as SerializableGrid;
                _trawl = payload[2] as SerializableGrid;
                _upgrades = payload[3] as List<string> ?? new List<string>();
                _vars = payload[4] as Dictionary<string, object> ?? new Dictionary<string, object>();
                if (_inventory == null) throw new Exception("no inventory grid");

                var cfg = GameManager.Instance.GameConfigData;
                int tier = _vars.TryGetValue(HullTierKey ?? "", out var t) && t is int ti ? ti : Sd.HullTier;
                InitGrid(_inventory, cfg.GetGridConfigForHullTier(tier));
                if (_trawl != null) InitGrid(_trawl, cfg.GetGridConfigForKey(GridKey.TRAWL_NET));

                WinchCore.Log.Info($"[SplitScreen] boat data: P2 boat loaded from {Path.GetFileName(path)}");
                return true;
            }
            catch (Exception e)
            {
                // The boat will be recreated and the next save overwrites the file: copy it first
                // so boat 2's hold and upgrades are not lost.
                string kept = KeepCopy(path, "unreadable");
                WinchCore.Log.Error($"[SplitScreen] boat data: load of {Path.GetFileName(path)} failed, recreating from P1 (file kept as {kept ?? "-"}): {e.Message}");
                Clear();
                return false;
            }
        }

        // ======================================================== PlayerStats

        /// <summary>
        /// P2's own PlayerStats: a copy of P1's settings, woken up on behalf of P2.
        /// In OnEnable it subscribes to SaveData.Inventory grid events — and in
        /// P2's context that is already the second boat's hold.
        /// </summary>
        public static GameObject CreateStats()
        {
            var p1 = CoopFields.ValueFor("PlayerStats", Seat.P1) as PlayerStats;
            if (p1 == null) { WinchCore.Log.Warn("[SplitScreen] boat data: no P1 PlayerStats"); return null; }

            _statsObject = new GameObject("PlayerStats_P2");
            _statsObject.SetActive(false);
            P2Stats = _statsObject.AddComponent<PlayerStats>();
            try { JsonUtility.FromJsonOverwrite(JsonUtility.ToJson(p1), P2Stats); }
            catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] boat data: stats config copy failed: {e.Message}"); }

            using (CoopContext.As(Seat.P2))
            {
                _statsObject.SetActive(true);
                try { P2Stats.CalculateAllStats(); }
                catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] boat data: P2 stats calc failed: {e.Message}"); }
            }
            WinchCore.Log.Info($"[SplitScreen] boat data: P2 PlayerStats created, moveMod={P2Stats.MovementSpeedModifier}");
            return _statsObject;
        }

        // ========================================================== shutdown

        public static void Teardown()
        {
            if (_statsObject != null) Object.Destroy(_statsObject);
            _statsObject = null;
            P2Stats = null;
            // Data stays in memory: pressing F10 again in the same game picks it up.
        }

        private static void Clear()
        {
            _inventory = null; _trawl = null; _upgrades = null; _vars = null;
            _cachedFor = null; _cachedSlot = -1;
        }

        // ============================================================ helpers

        private static object GetGrid(GridKey key)
        {
            var sd = Sd;
            if (sd == null) return null;
            return Grids(sd).TryGetValue(key, out var g) ? g : null;
        }

        private static void SetGrid(GridKey key, object v)
        {
            var sd = Sd;
            if (sd == null || !(v is SerializableGrid g)) return;
            Grids(sd)[key] = g;
        }

        // SaveData variable dictionaries — cached per SaveData instance. GetVar/SetVar
        // run on every P1<->P2 switch, and there are tens of thousands of switches per
        // second: no reflection field lookups there.
        private static SaveData _dictsFor;
        private static System.Collections.IDictionary[] _dicts;
        private static readonly Dictionary<Type, System.Collections.IDictionary> DictByValueType =
            new Dictionary<Type, System.Collections.IDictionary>();

        private static System.Collections.IDictionary[] Dicts(SaveData sd)
        {
            if (ReferenceEquals(_dictsFor, sd) && _dicts != null) return _dicts;
            DictByValueType.Clear();
            var list = new List<System.Collections.IDictionary>();
            foreach (var name in VarDicts)
            {
                if (!(AccessTools.Field(typeof(SaveData), name)?.GetValue(sd) is System.Collections.IDictionary d)) continue;
                list.Add(d);
                DictByValueType[d.GetType().GetGenericArguments()[1]] = d;
            }
            _dicts = list.ToArray();
            _dictsFor = sd;
            return _dicts;
        }

        private static object GetVar(string key)
        {
            var sd = Sd;
            if (sd == null) return Absent.Value;
            foreach (var d in Dicts(sd))
                if (d.Contains(key)) return d[key];
            return Absent.Value;
        }

        private static void SetVar(string key, object v)
        {
            var sd = Sd;
            if (sd == null) return;
            var dicts = Dicts(sd);
            System.Collections.IDictionary home = null;
            if (!(v is Absent) && v != null) DictByValueType.TryGetValue(v.GetType(), out home);
            foreach (var d in dicts)
            {
                if (ReferenceEquals(d, home)) d[key] = v;
                else if (d.Contains(key)) d.Remove(key);
            }
        }

        private static string _hullTierKey;
        private static string HullTierKey => _hullTierKey ?? (_hullTierKey = ReadVarName("VAR_HULL_TIER_NAME"));

        private static List<string> _boatVarKeys;
        private static IEnumerable<string> BoatVarKeys()
        {
            if (_boatVarKeys != null) return _boatVarKeys;
            _boatVarKeys = BoatVarFields.Select(ReadVarName).Where(k => !string.IsNullOrEmpty(k)).ToList();
            WinchCore.Log.Info($"[SplitScreen] boat data: per-boat variables: {string.Join(", ", _boatVarKeys.ToArray())}");
            return _boatVarKeys;
        }

        private static string ReadVarName(string field)
        {
            var f = typeof(SaveData).GetField(field, BindingFlags.Public | BindingFlags.NonPublic |
                                                     BindingFlags.Static | BindingFlags.Instance);
            if (f == null) return null;
            try { return (f.IsLiteral ? f.GetRawConstantValue() : f.GetValue(f.IsStatic ? null : Sd)) as string; }
            catch { return null; }
        }

        private static List<SpatialItemInstance> SpatialItems(SerializableGrid g) =>
            AccessTools.Field(typeof(SerializableGrid), "spatialItems")?.GetValue(g) as List<SpatialItemInstance>;

        private static object DeepCopy(object o)
        {
            using (var ms = new MemoryStream())
            {
                var bf = new BinaryFormatter();
                bf.Serialize(ms, o);
                ms.Position = 0;
                return bf.Deserialize(ms);
            }
        }

        // ---- grid initialization, same as SaveData.Init does it ----

        private static bool? _initFlag;

        /// <summary>
        /// The second argument of SerializableGrid.Init(GridConfiguration, bool) is taken
        /// from the game itself: the Init call is located in SaveData.Init's IL, and the constant
        /// before it (ldc.i4.0 / ldc.i4.1) is what the game passes after loading.
        /// </summary>
        private static bool InitFlag()
        {
            if (_initFlag.HasValue) return _initFlag.Value;
            _initFlag = false;
            try
            {
                var init = typeof(SerializableGrid).GetMethod("Init", new[] { typeof(GridConfiguration), typeof(bool) });
                int tok = init.MetadataToken;
                foreach (var m in typeof(SaveData).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                                                  .Where(x => x.Name == "Init"))
                {
                    var il = m.GetMethodBody()?.GetILAsByteArray();
                    if (il == null) continue;
                    for (int i = 1; i + 4 < il.Length; i++)
                    {
                        if ((il[i] == 0x28 || il[i] == 0x6F) && BitConverter.ToInt32(il, i + 1) == tok)
                        {
                            byte prev = il[i - 1];
                            if (prev == 0x16) _initFlag = false;
                            else if (prev == 0x17) _initFlag = true;
                            WinchCore.Log.Info($"[SplitScreen] boat data: SaveData.Init passes {( _initFlag.Value ? "true" : "false")} " +
                                               $"to SerializableGrid.Init (opcode 0x{prev:X2}), param \"{init.GetParameters()[1].Name}\"");
                            return _initFlag.Value;
                        }
                    }
                }
                WinchCore.Log.Warn("[SplitScreen] boat data: Init call not found in SaveData.Init, using false");
            }
            catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] boat data: init flag probe failed: {e.Message}"); }
            return _initFlag.Value;
        }

        private static void InitGrid(SerializableGrid g, GridConfiguration config)
        {
            if (g == null || config == null) return;
            g.Init(config, InitFlag());
        }

        private static int ActiveSlot()
        {
            var sm = GameManager.Instance?.SaveManager;
            if (sm == null) return -1;
            return (int)(AccessTools.Field(typeof(SaveManager), "activeSaveSlot")?.GetValue(sm) ?? -1);
        }

        /// <summary>Second boat's file: only for co-op slots (in saves-coop/), not for single-player ones.</summary>
        private static string SidecarPath(int slot) => CoopSaves.IsCoop && slot >= 0 ? CoopSaves.P2Path(slot) : null;

        // ============================================== solo play (CoopSolo)

        /// <summary>One boat's data in SaveData: hold, trawl, upgrades, variables, dock.</summary>
        internal sealed class Boat
        {
            public SerializableGrid Inv, Trawl;
            public List<string> Ups;
            public Dictionary<string, object> Vars;
            public string DockId;
            public int DockSlot;
            public int HullTier(int fallback) => Vars != null && Vars.TryGetValue(HullTierKey ?? "", out var t) && t is int i ? i : fallback;
            public int Int(string field, int fallback) => Vars != null && Vars.TryGetValue(ReadVarName(field) ?? "", out var v) && v is int i ? i : fallback;
            public bool Bool(string field) => Vars != null && Vars.TryGetValue(ReadVarName(field) ?? "", out var v) && v is bool b && b;
        }

        /// <summary>Boat 1, parked while boat 2 is being played (solo play).</summary>
        public static Boat Parked1 { get; private set; }
        private static Boat _liveBoat2;

        private static Boat ReadBoat(SaveData sd)
        {
            var grids = Grids(sd);
            var b = new Boat
            {
                Inv = grids.TryGetValue(GridKey.INVENTORY, out var inv) ? inv : null,
                Trawl = grids.TryGetValue(GridKey.TRAWL_NET, out var tr) ? tr : null,
                Ups = Upgrades(sd),
                Vars = new Dictionary<string, object>(),
                DockId = sd.dockId,
                DockSlot = sd.dockSlotIndex,
            };
            foreach (var key in BoatVarKeys())
            {
                var v = GetVar(key);
                if (!(v is Absent)) b.Vars[key] = v;
            }
            return b;
        }

        private static void WriteBoat(SaveData sd, Boat b)
        {
            var grids = Grids(sd);
            if (b.Inv != null) grids[GridKey.INVENTORY] = b.Inv;
            if (b.Trawl != null) grids[GridKey.TRAWL_NET] = b.Trawl;
            if (b.Ups != null) Upgrades(sd) = b.Ups;
            foreach (var key in BoatVarKeys())
                SetVar(key, b.Vars != null && b.Vars.TryGetValue(key, out var v) ? v : Absent.Value);
            if (b.DockId != null) { sd.dockId = b.DockId; sd.dockSlotIndex = b.DockSlot; }
        }

        /// <summary>Solo play with boat 2: after loading, put boat 2 into SaveData and park boat 1.</summary>
        public static void SwapInBoat2(SaveData sd, int slot)
        {
            Parked1 = ReadBoat(sd);
            Clear();
            SavedDockId = null; SavedDockSlot = -1;
            string path = CoopSaves.P2Path(slot);
            if (!(File.Exists(path) && TryLoad(path))) CreateInitial(sd, slot);
            var b2 = new Boat
            {
                Inv = _inventory, Trawl = _trawl, Ups = _upgrades ?? new List<string>(), Vars = _vars ?? new Dictionary<string, object>(),
                DockId = SavedDockId ?? sd.dockId, DockSlot = SavedDockId != null ? SavedDockSlot : sd.dockSlotIndex,
            };
            WriteBoat(sd, b2);
            _cachedFor = null;   // two-player cache doesn't apply: SaveData now holds boat 2
            WinchCore.Log.Info($"[SplitScreen] solo: playing boat 2 (dock {b2.DockId} slot {b2.DockSlot}); boat 1 parked at {Parked1.DockId} slot {Parked1.DockSlot}");
        }

        /// <summary>Before writing the file (playing boat 2): SaveData gets boat 1, the current boat 2 is remembered.</summary>
        public static void SwapOutForWrite(SaveData sd)
        {
            _liveBoat2 = ReadBoat(sd);
            WriteBoat(sd, Parked1);
        }

        /// <summary>After writing: boat 2's file from its current data, SaveData holds boat 2 again.</summary>
        public static void SwapBackAfterWrite(SaveData sd, int slot)
        {
            var b2 = _liveBoat2;
            if (b2 == null) return;
            WriteBoat(sd, b2);
            try
            {
                var payload = new object[] { FormatVersion, b2.Inv, b2.Trawl, b2.Ups, b2.Vars, b2.DockId, b2.DockSlot };
                using (var fs = File.Create(CoopSaves.P2Path(slot)))
                    new BinaryFormatter().Serialize(fs, payload);
                WinchCore.Log.Info($"[SplitScreen] solo: boat 2 saved (dock {b2.DockId} slot {b2.DockSlot})");
            }
            catch (Exception e) { WinchCore.Log.Error($"[SplitScreen] solo: boat 2 save failed: {e}"); }
        }

        /// <summary>Boat 2 from its file without changing anything (for the moored boat while playing boat 1).</summary>
        public static Boat PeekBoat2(int slot)
        {
            try
            {
                string path = CoopSaves.P2Path(slot);
                if (!File.Exists(path)) return null;
                object[] payload;
                using (var fs = File.OpenRead(path))
                    payload = (object[])new BinaryFormatter().Deserialize(fs);
                if (CoopRules.P2FileStatus(payload.Length > 0 ? payload[0] : null, payload.Length) == CoopRules.P2File.Unreadable) return null;
                // version 1 has no dock: boat 2 is at boat 1's dock (as on loading)
                bool dock = CoopRules.P2FileHasDock(payload[0], payload.Length);
                return new Boat { Vars = payload[4] as Dictionary<string, object>, DockId = dock ? payload[5] as string : null, DockSlot = dock && payload[6] is int sl ? sl : 0 };
            }
            catch (Exception e) { WinchCore.Log.Warn($"[SplitScreen] solo: cannot read boat 2: {e.Message}"); return null; }
        }

        public static void ResetSolo() { Parked1 = null; _liveBoat2 = null; }

        /// <summary>Collect P2's data from the swaps into the cache (before co-op shutdown).</summary>
        public static void SyncFromSlots()
        {
            if (!CoopFields.Active || !Ready) return;
            if (CoopFields.ValueFor("Grid.INVENTORY", Seat.P2) is SerializableGrid inv) _inventory = inv;
            if (CoopFields.ValueFor("Grid.TRAWL_NET", Seat.P2) is SerializableGrid tr) _trawl = tr;
            if (CoopFields.ValueFor("Upgrades", Seat.P2) is List<string> ups) _upgrades = ups;
            var vars = new Dictionary<string, object>();
            foreach (var key in BoatVarKeys())
            {
                var v = CoopFields.ValueFor("Var." + key, Seat.P2);
                if (v == null) { if (_vars != null && _vars.TryGetValue(key, out var old)) vars[key] = old; }
                else if (!(v is Absent)) vars[key] = v;
            }
            _vars = vars;
        }

        public static string Describe(Seat seat)
        {
            var inv = CoopFields.ValueFor("Grid.INVENTORY", seat) as SerializableGrid
                      ?? (seat == Seat.P2 ? _inventory : null);
            var items = inv == null ? null : SpatialItems(inv);
            int equip = items?.Count(IsEquipment) ?? -1;
            object tier = HullTierKey == null ? null : CoopFields.ValueFor("Var." + HullTierKey, seat);
            if (tier == null && seat == Seat.P2 && HullTierKey != null && _vars != null) _vars.TryGetValue(HullTierKey, out tier);
            var ups = CoopFields.ValueFor("Upgrades", seat) as List<string> ?? (seat == Seat.P2 ? _upgrades : null);
            return $"items={(items == null ? -1 : items.Count)} equipment={equip} hullTier={tier ?? "?"} upgrades={(ups == null ? -1 : ups.Count)}";
        }
    }
}
