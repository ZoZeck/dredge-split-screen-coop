using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Проверки кода игры и мода без запуска игры — чтением DLL (Mono.Cecil).
    ///
    /// DLL игры: DREDGE_MANAGED (папка DREDGE_Data/Managed), по умолчанию — Steam на Z:.
    /// DLL мода: DS_MOD_DLL, по умолчанию local/buildcheck/DredgeSplitScreen.dll
    /// (собирает tools/run-unit-tests.sh). Нет DLL — проверка падает с понятной причиной.
    /// </summary>
    internal static partial class Program
    {
        private static ModuleDefinition _game, _mod;

        private static string RepoRoot()
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "tools", "build.sh"))) d = d.Parent;
            return d?.FullName ?? Directory.GetCurrentDirectory();
        }

        private static ModuleDefinition Game()
        {
            if (_game != null) return _game;
            string game = Environment.GetEnvironmentVariable("DREDGE_DIR");
            string dir = Environment.GetEnvironmentVariable("DREDGE_MANAGED")
                         ?? (game != null ? Path.Combine(game, "DREDGE_Data", "Managed") : throw new Exception("не задан DREDGE_DIR — папка игры (или DREDGE_MANAGED)"));
            string path = Path.Combine(dir, "Assembly-CSharp.dll");
            if (!File.Exists(path)) throw new Exception($"нет DLL игры: {path} (задайте DREDGE_MANAGED)");
            var resolver = new DefaultAssemblyResolver();
            resolver.AddSearchDirectory(dir);
            _game = ModuleDefinition.ReadModule(path, new ReaderParameters { AssemblyResolver = resolver });
            return _game;
        }

        private static ModuleDefinition Mod()
        {
            if (_mod != null) return _mod;
            string path = Environment.GetEnvironmentVariable("DS_MOD_DLL") ?? Path.Combine(RepoRoot(), "local", "buildcheck", "DredgeSplitScreen.dll");
            if (!File.Exists(path)) throw new Exception($"нет DLL мода: {path} (соберите: tools/run-unit-tests.sh)");
            _mod = ModuleDefinition.ReadModule(path);
            return _mod;
        }

        private static TypeDefinition GameType(string fullName) =>
            Game().GetType(fullName) ?? Game().Types.SelectMany(AllNested).FirstOrDefault(t => t.FullName == fullName);

        private static IEnumerable<TypeDefinition> AllNested(TypeDefinition t)
        {
            yield return t;
            foreach (var n in t.NestedTypes) foreach (var x in AllNested(n)) yield return x;
        }

        private static IEnumerable<TypeDefinition> AllGameTypes() => Game().Types.SelectMany(AllNested);
        private static IEnumerable<TypeDefinition> AllModTypes() => Mod().Types.SelectMany(AllNested);

        /// <summary>Тип и его предки из той же сборки игры.</summary>
        private static IEnumerable<TypeDefinition> SelfAndBases(TypeDefinition t)
        {
            for (var cur = t; cur != null; )
            {
                yield return cur;
                TypeDefinition next = null;
                try { next = cur.BaseType?.Resolve(); } catch { }
                cur = next != null && next.Module == Game() ? next : null;
            }
        }

        private static bool HasMember(TypeDefinition t, string name) =>
            SelfAndBases(t).Any(x => x.Methods.Any(m => m.Name == name) || x.Fields.Any(f => f.Name == name) ||
                                     x.Properties.Any(p => p.Name == name) || x.Events.Any(e => e.Name == name));

        private static bool IsGameType(TypeReference r) => r != null && r.Scope != null &&
            (r.Scope.Name == "Assembly-CSharp" || r.Scope.Name == "Assembly-CSharp.dll");

        // ============================================== 1. цели патчей и имена по строкам

        private sealed class NameUse { public string Where, Type, Name; }

        /// <summary>
        /// Все обращения мода к игре по имени: [HarmonyPatch(typeof(X), "имя")] и
        /// AccessTools.Field/Method/Property/FieldRefAccess(typeof(X), "имя") /
        /// FieldRefAccess&lt;X, …&gt;("имя"). Опечатка или изменение игры — провал теста,
        /// а не тихо не сработавший патч в игре.
        /// </summary>
        private static List<NameUse> ModNameUses()
        {
            var uses = new List<NameUse>();
            foreach (var t in AllModTypes())
            {
                var classAttr = t.CustomAttributes.Where(a => a.AttributeType.Name == "HarmonyPatch").Select(PatchArgs).FirstOrDefault(x => x.type != null || x.name != null);
                foreach (var m in t.Methods)
                {
                    var ma = m.CustomAttributes.Where(a => a.AttributeType.Name == "HarmonyPatch").Select(PatchArgs).FirstOrDefault(x => x.type != null || x.name != null);
                    var type = ma.type ?? classAttr.type;
                    var name = ma.name ?? classAttr.name;
                    bool isPatchMethod = m.CustomAttributes.Any(a => a.AttributeType.Name.StartsWith("Harmony") && a.AttributeType.Name != "HarmonyPatch") ||
                                         new[] { "Prefix", "Postfix", "Finalizer", "Transpiler" }.Contains(m.Name);
                    if (type != null && name != null && (isPatchMethod || ma.type != null))
                        uses.Add(new NameUse { Where = $"{t.Name}.{m.Name} [HarmonyPatch]", Type = type.FullName, Name = name, });
                }
                foreach (var m in t.Methods.Where(x => x.HasBody))
                    uses.AddRange(ReflectionByName(t, m));
            }
            // один и тот же патч на класс даёт по записи на каждый метод — оставить уникальные
            return uses.Where(u => IsGameTypeName(u.Type)).GroupBy(u => u.Type + "::" + u.Name + "@" + u.Where).Select(g => g.First()).ToList();
        }

        private static bool IsGameTypeName(string fullName) => GameType(fullName) != null;

        private static (TypeReference type, string name) PatchArgs(CustomAttribute a)
        {
            TypeReference type = null; string name = null;
            foreach (var arg in a.ConstructorArguments)
            {
                if (arg.Value is TypeReference tr && type == null) type = tr;
                else if (arg.Value is string s && name == null) name = s;
            }
            return (type, name);
        }

        private static IEnumerable<NameUse> ReflectionByName(TypeDefinition t, MethodDefinition m)
        {
            var ins = m.Body.Instructions;
            for (int i = 0; i < ins.Count; i++)
            {
                if (ins[i].OpCode.Code != Code.Call || !(ins[i].Operand is MethodReference call)) continue;
                if (call.DeclaringType.Name != "AccessTools") continue;
                var cn = call.Name;
                if (!(cn == "Field" || cn == "Method" || cn == "Property" || cn == "PropertyGetter" || cn == "FieldRefAccess" ||
                      cn == "DeclaredField" || cn == "DeclaredMethod" || cn == "StaticFieldRefAccess")) continue;
                // ldstr "имя" перед вызовом (возможно, после загрузки массива типов аргументов)
                string name = null; TypeReference type = null;
                for (int k = i - 1; k >= 0 && k >= i - 12; k--)
                {
                    if (name == null && ins[k].OpCode.Code == Code.Ldstr) name = (string)ins[k].Operand;
                    if (ins[k].OpCode.Code == Code.Ldtoken && ins[k].Operand is TypeReference tr) { type = tr; break; }
                }
                if (call is GenericInstanceMethod gim && gim.GenericArguments.Count > 0 && type == null) type = gim.GenericArguments[0];
                if (name == null || type == null) continue;
                yield return new NameUse { Where = $"{t.Name}.{m.Name}", Type = type.FullName, Name = name };
            }
        }

        [Test]
        private static void Static_ModNamesExistInGame()
        {
            var uses = ModNameUses();
            var missing = uses.Where(u => { var gt = GameType(u.Type); return gt == null || !HasMember(gt, u.Name); })
                              .Select(u => $"{u.Type}.{u.Name} ({u.Where})").Distinct().OrderBy(s => s).ToList();
            True(uses.Count > 50, $"найдено обращений по имени: {uses.Count} — разбор DLL мода сломан?");
            if (missing.Count > 0) throw new Exception($"в игре нет {missing.Count} имён: " + string.Join("; ", missing));
        }

        // ============================================== 2. события игрока

        private static List<string> ModLocalEvents()
        {
            var t = AllModTypes().First(x => x.Name == "CoopEvents");
            var cctor = t.Methods.First(m => m.Name == ".cctor");
            // строки инициализатора LocalEvents — до первого не-строкового хранилища набора
            return cctor.Body.Instructions.Where(i => i.OpCode.Code == Code.Ldstr).Select(i => (string)i.Operand)
                        .Where(s => s.StartsWith("On")).ToList();
        }

        private static HashSet<string> GameEventNames() => new HashSet<string>(
            new[] { "GameEvents", "ApplicationEvents" }.SelectMany(n => GameType(n).Events.Select(e => e.Name)));

        [Test]
        private static void Static_LocalEventsExist()
        {
            var local = ModLocalEvents();
            True(local.Count >= 30, $"событий игрока в CoopEvents: {local.Count}");
            var names = GameEventNames();
            var missing = local.Where(e => !names.Contains(e)).ToList();
            if (missing.Count > 0) throw new Exception("в игре нет событий: " + string.Join(", ", missing));
        }

        // ============================================== 3. где поднимаются события игрока

        /// <summary>Метод-триггер GameEvents/ApplicationEvents -> какие события он поднимает (по полю события).</summary>
        private static Dictionary<string, HashSet<string>> TriggerMap()
        {
            var map = new Dictionary<string, HashSet<string>>();
            foreach (var tn in new[] { "GameEvents", "ApplicationEvents" })
            {
                var t = GameType(tn);
                var events = new HashSet<string>(t.Events.Select(e => e.Name));
                foreach (var m in t.Methods.Where(x => x.HasBody && !x.Name.StartsWith("add_") && !x.Name.StartsWith("remove_")))
                {
                    var raised = new HashSet<string>(m.Body.Instructions
                        .Where(i => i.OpCode.Code == Code.Ldfld && i.Operand is FieldReference f && events.Contains(f.Name))
                        .Select(i => ((FieldReference)i.Operand).Name));
                    if (raised.Count > 0) map[tn + "::" + m.Name] = raised;
                }
            }
            return map;
        }

        internal enum RaiseCover { ComponentMethod, CoroutineWithThis, CoroutineNoThis, ClosureWithThis, ClosureCaptured, Closure, StaticMethod, PlainClass }

        internal sealed class RaiseSite { public string Method, Event; public RaiseCover Cover; }

        private static bool IsMonoBehaviour(TypeDefinition t)
        {
            for (var cur = t; cur != null; )
            {
                if (cur.FullName == "UnityEngine.MonoBehaviour") return true;
                TypeDefinition next = null;
                try { next = cur.BaseType?.Resolve(); } catch { }
                cur = next;
            }
            return false;
        }

        /// <summary>Все места в игре, где поднимается событие игрока, и как мод определяет их владельца.</summary>
        internal static List<RaiseSite> PlayerEventRaiseSites()
        {
            var local = new HashSet<string>(ModLocalEvents());
            var triggers = TriggerMap();
            var sites = new List<RaiseSite>();
            foreach (var t in AllGameTypes())
            {
                if (t.Name == "GameEvents" || t.Name == "ApplicationEvents") continue;
                foreach (var m in t.Methods.Where(x => x.HasBody))
                {
                    foreach (var i in m.Body.Instructions)
                    {
                        if (!(i.Operand is MethodReference call)) continue;
                        // показ уведомления: UIController поднимает OnNotificationTriggered позже, из
                        // обратного вызова, в контексте, где его попросили (игровой тест 2026-12-07)
                        if (call.DeclaringType.Name == "UIController" && call.Name.StartsWith("ShowNotification") && t.Name != "UIController")
                        {
                            if (local.Contains("OnNotificationTriggered"))
                                sites.Add(new RaiseSite { Method = t.FullName + "::" + m.Name, Event = "OnNotificationTriggered", Cover = Classify(t, m) });
                            continue;
                        }
                        if (call.DeclaringType.Name != "GameEvents" && call.DeclaringType.Name != "ApplicationEvents") continue;
                        if (!triggers.TryGetValue(call.DeclaringType.Name + "::" + call.Name, out var evs)) continue;
                        foreach (var ev in evs.Where(local.Contains))
                            sites.Add(new RaiseSite { Method = t.FullName + "::" + m.Name, Event = ev, Cover = Classify(t, m) });
                    }
                }
            }
            return sites.GroupBy(s => s.Method + "|" + s.Event).Select(g => g.First()).ToList();
        }

        private static RaiseCover Classify(TypeDefinition t, MethodDefinition m)
        {
            bool nested = t.IsNested;
            var thisField = t.Fields.FirstOrDefault(f => f.Name == "<>4__this");
            bool thisIsComponent = false;
            try { thisIsComponent = thisField != null && IsMonoBehaviour(thisField.FieldType.Resolve()); } catch { }
            bool stateMachine = nested && m.Name == "MoveNext" &&
                                t.Interfaces.Any(x => x.InterfaceType.Name == "IEnumerator" || x.InterfaceType.Name == "IAsyncStateMachine");
            if (stateMachine)
                return thisField != null ? RaiseCover.CoroutineWithThis : RaiseCover.CoroutineNoThis;
            // лямбды и DisplayClass: с полем this компонента мод входит от имени владельца (CoopOwnership.PatchClosure)
            if (nested && t.Name.StartsWith("<"))
            {
                if (thisIsComponent) return RaiseCover.ClosureWithThis;
                // замыкание без this (любого класса) — в контексте, где создано: мод правит
                // методы-создатели (CoopOwnership.CaptureAtCreation, PatchGlobalClosures)
                if (t.Name.StartsWith("<>c__DisplayClass")) return RaiseCover.ClosureCaptured;
                return RaiseCover.Closure;
            }
            if (m.IsStatic) return RaiseCover.StaticMethod;
            return IsMonoBehaviour(t) ? RaiseCover.ComponentMethod : RaiseCover.PlainClass;
        }

        /// <summary>
        /// Места, где событие игрока поднимает код, владельца которого мод сам не
        /// определяет: лямбды, статические методы, обычные классы. Владелец у них —
        /// у вызывающего кода. Каждое просмотрено (docs/ru/ownership.md); новое место
        /// в игре или в списке событий — провал, пока его не разберут.
        /// </summary>
        [Test]
        private static void Static_PlayerEventRaiseSitesReviewed()
        {
            var sites = PlayerEventRaiseSites();
            True(sites.Count > 30, $"мест подъёма событий игрока: {sites.Count}");
            var uncovered = sites.Where(s => s.Cover == RaiseCover.Closure || s.Cover == RaiseCover.StaticMethod || s.Cover == RaiseCover.PlainClass)
                                 .Select(s => s.Method + " -> " + s.Event).Distinct().OrderBy(s => s).ToList();
            var reviewed = new HashSet<string>(ReviewedRaiseSites());
            var fresh = uncovered.Where(s => !reviewed.Contains(s)).ToList();
            var stale = reviewed.Where(s => !uncovered.Contains(s)).ToList();
            if (fresh.Count > 0) throw new Exception($"не разобрано {fresh.Count} мест: " + string.Join("; ", fresh));
            if (stale.Count > 0) throw new Exception($"в списке разобранных есть исчезнувшие места: " + string.Join("; ", stale));
        }
    }
}
