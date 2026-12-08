using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Events;
using Winch.Core;
using Yarn.Unity;
using Object = UnityEngine.Object;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Each player has their own conversations.
    ///
    /// DREDGE runs dialogue through a single DredgeDialogueRunner (Yarn Spinner,
    /// Logic/DialogueRunner) bound to P1's dialogue window, so P2's lines and
    /// portraits would show in P1's half and only P1 could answer.
    ///
    /// P2 gets its own engine instance: a copy of the Logic/DialogueRunner object
    /// woken up on P2's behalf:
    ///   * dialogue window: the DialogueView from P2's UI copy (P2's gamepad, P2's
    ///     half);
    ///   * story variables are shared: P1's storage (InMemoryVariableStorage) is used,
    ///     the copied storage is destroyed; the players share one world and story;
    ///   * GameManager.DialogueRunner is swapped per seat (CoopFields), so
    ///     the code of P2's venues, dock and dialogue window starts and listens to
    ///     P2's own engine. Yarn commands (sell, give an item…) run on
    ///     P2's behalf, with P2's hold.
    /// Both players can talk at the same time.
    /// </summary>
    internal static class CoopDialogue
    {
        public static DredgeDialogueRunner P1Runner { get; private set; }
        public static DredgeDialogueRunner P2Runner { get; private set; }

        public static void Setup()
        {
            P1Runner = Object.FindObjectsOfType<DredgeDialogueRunner>(true).FirstOrDefault();
            if (P1Runner == null) { WinchCore.Log.Warn("[SplitScreen] dialogue: no DredgeDialogueRunner"); return; }
            var p2View = CoopUi.P2Canvas == null ? null : CoopUi.P2Canvas.GetComponentInChildren<DredgeDialogueView>(true);
            if (p2View == null) { WinchCore.Log.Warn("[SplitScreen] dialogue: P2 DialogueView not found"); P1Runner = null; return; }
            var storage = P1Runner.GetComponent<InMemoryVariableStorage>();

            var holder = new GameObject("CoopDialogueHolder");
            holder.SetActive(false);
            var go = Object.Instantiate(P1Runner.gameObject, holder.transform, false);
            go.name = P1Runner.gameObject.name + "_P2";
            P2Runner = go.GetComponent<DredgeDialogueRunner>();

            // shared variable storage
            var ownStorage = go.GetComponent<InMemoryVariableStorage>();
            if (storage != null)
            {
                SetField(P2Runner, typeof(DialogueRunner), "_variableStorage", storage);
                SetField(P2Runner, typeof(DredgeDialogueRunner), "inMemoryVariableStorage", storage);
                if (ownStorage != null) Object.DestroyImmediate(ownStorage);
            }
            // The line provider is shared with P1: it loads the localization tables,
            // and in a copy the lines never become available (no line is shown).
            var provider1 = P1Runner.GetComponent<LineProviderBehaviour>();
            var provider2 = go.GetComponent<LineProviderBehaviour>();
            if (provider1 != null)
            {
                SetField(P2Runner, typeof(DialogueRunner), "lineProvider", provider1);
                if (provider2 != null) Object.DestroyImmediate(provider2);
            }

            SetField(P2Runner, typeof(DialogueRunner), "dialogueViews", new DialogueViewBase[] { p2View });

            RetargetPersistentListeners(P2Runner, p2View.gameObject);

            // "Node visited" (SaveData.visitedNodes + the NodeVisited event, used by story
            // conditions): P2's window subscribes to GameManager.DialogueRunner in its Awake,
            // but is woken before P2's engine exists, so it would listen to P1's engine
            // and P2's conversation nodes would never be recorded.
            var onComplete = AccessTools.Method(typeof(DredgeDialogueView), "OnNodeComplete", new[] { typeof(string) });
            if (onComplete != null)
            {
                var call = (UnityEngine.Events.UnityAction<string>)Delegate.CreateDelegate(typeof(UnityEngine.Events.UnityAction<string>), p2View, onComplete);
                P1Runner.onNodeComplete.RemoveListener(call);
                P2Runner.onNodeComplete.AddListener(call);
            }
            else WinchCore.Log.Warn("[SplitScreen] dialogue: DredgeDialogueView.OnNodeComplete not found");

            CoopFields.AddField<GameManager, DredgeDialogueRunner>("DialogueRunner",
                () => GameManager.Instance, "<DialogueRunner>k__BackingField", () => P2Runner);

            CoopContext.SetOwner(P1Runner, Seat.P1);
            CoopContext.AddRoot(P1Runner.transform, Seat.P1);
            CoopContext.AddRoot(go.transform, Seat.P2);

            using (CoopContext.As(Seat.P2))
                go.transform.SetParent(P1Runner.transform.parent, false);
            Object.Destroy(holder);

            WinchCore.Log.Info($"[SplitScreen] dialogue: P2 dialogue runner live (view {p2View.name}, shared variables: {storage != null})");
        }

        public static void Teardown()
        {
            if (P2Runner != null)
            {
                try { if (P2Runner.IsDialogueRunning) P2Runner.Stop(); } catch { }
                Object.Destroy(P2Runner.gameObject);
            }
            P1Runner = null; P2Runner = null;
        }

        private static void SetField(object target, Type type, string name, object value)
        {
            var f = AccessTools.Field(type, name);
            if (f == null) { WinchCore.Log.Warn($"[SplitScreen] dialogue: field {type.Name}.{name} not found"); return; }
            f.SetValue(target, value);
        }

        /// <summary>
        /// The copy inherits the engine event listeners set in the inspector as is,
        /// targeting P1's UI (onNodeStart enabled P1's dialogue window object).
        /// Those listeners are disabled, and the same calls are attached instead
        /// to the matching objects of P2's UI (via the CoopUi copy map).
        /// Calls with no argument and with a bool are supported
        /// (GameObject.SetActive is the only one the game uses).
        /// </summary>
        private static void RetargetPersistentListeners(DialogueRunner r, GameObject p2View)
        {
            foreach (var f in typeof(DialogueRunner).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (!(f.GetValue(r) is UnityEventBase ev)) continue;
                int n = ev.GetPersistentEventCount();
                for (int i = 0; i < n; i++)
                {
                    var target = ev.GetPersistentTarget(i);
                    string method = ev.GetPersistentMethodName(i);
                    var mapped = CoopUi.MapObject(target);
                    ev.SetPersistentListenerState(i, UnityEventCallState.Off);
                    bool ok = false;
                    if (mapped is GameObject g && method == "SetActive")
                    {
                        // inspector argument: enable (as in onNodeStart)
                        if (ev is UnityEvent<string> es) { es.AddListener(_ => { if (g != null) g.SetActive(true); }); ok = true; }
                        else if (ev is UnityEvent e0) { e0.AddListener(() => { if (g != null) g.SetActive(true); }); ok = true; }
                    }
                    WinchCore.Log.Info($"[SplitScreen] dialogue: P2 runner {f.Name} listener {target}.{method} -> {(ok ? mapped.ToString() : "disabled")}");
                }
            }
        }
    }
}

namespace DredgeSplitScreen
{
    /// <summary>
    /// Winch adds its characters to the shared speaker lookup (SpeakerDataLookup)
    /// with a postfix on DredgeDialogueView.Awake. The lookup is a shared asset,
    /// so for P2's dialogue window the second pass fails on a duplicate key and
    /// the exception from Awake leaves P2's window broken. For P2's copy a repeated
    /// add is not an error: the characters are already in the lookup.
    /// </summary>
    [HarmonyLib.HarmonyPatch(typeof(DredgeDialogueView), "Awake")]
    internal static class DialogueViewAwakeGuard
    {
        private static System.Exception Finalizer(System.Exception __exception, DredgeDialogueView __instance)
        {
            // P2's copy is woken in CoopUi.Setup on P2's behalf (explicit context), before
            // CoopUi.P2Canvas is assigned, hence the check by context.
            if (__exception is System.ArgumentException && CoopContext.IsExplicit && CoopContext.Current == Seat.P2)
                return null;
            return __exception;
        }
    }
}
