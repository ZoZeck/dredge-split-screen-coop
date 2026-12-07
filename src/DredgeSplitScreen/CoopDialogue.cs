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
    /// Разговоры — у каждого игрока свои.
    ///
    /// Диалоги DREDGE идут через один DredgeDialogueRunner (Yarn Spinner,
    /// Logic/DialogueRunner), привязанный к окну диалога P1. P2 заходил к
    /// торговцу — реплики и портрет показывались на половине P1, отвечать мог
    /// только P1.
    ///
    /// У P2 свой экземпляр движка — копия объекта Logic/DialogueRunner,
    /// разбуженная от имени P2:
    ///   * окно диалога — DialogueView из копии интерфейса P2 (его геймпад, его
    ///     половина);
    ///   * переменные сюжета — общие: хранилище (InMemoryVariableStorage) P1,
    ///     копия хранилища удаляется; мир и сюжет у игроков один;
    ///   * GameManager.DialogueRunner подменяется по местам (CoopFields), так
    ///     что код заведений, причала и окна диалога P2 запускает и слушает
    ///     свой движок. Команды Yarn (продать, выдать предмет…) выполняются от
    ///     имени P2 — с его трюмом.
    /// Оба игрока могут разговаривать одновременно.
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

            // общее хранилище переменных
            var ownStorage = go.GetComponent<InMemoryVariableStorage>();
            if (storage != null)
            {
                SetField(P2Runner, typeof(DialogueRunner), "_variableStorage", storage);
                SetField(P2Runner, typeof(DredgeDialogueRunner), "inMemoryVariableStorage", storage);
                if (ownStorage != null) Object.DestroyImmediate(ownStorage);
            }
            // Поставщик строк — общий с P1: он грузит таблицы локализации, и у
            // копии строки так и не становились доступными (разговор стартовал,
            // но ни одна реплика не показывалась).
            var provider1 = P1Runner.GetComponent<LineProviderBehaviour>();
            var provider2 = go.GetComponent<LineProviderBehaviour>();
            if (provider1 != null)
            {
                SetField(P2Runner, typeof(DialogueRunner), "lineProvider", provider1);
                if (provider2 != null) Object.DestroyImmediate(provider2);
            }

            // своё окно диалога
            SetField(P2Runner, typeof(DialogueRunner), "dialogueViews", new DialogueViewBase[] { p2View });

            RetargetPersistentListeners(P2Runner, p2View.gameObject);

            // «Узел пройден» (SaveData.visitedNodes + событие NodeVisited, по ним
            // идут условия сюжета): окно P2 подписывается в своём Awake на
            // GameManager.DialogueRunner, а будится раньше, чем создан движок P2, —
            // и слушало движок P1. Узлы разговоров P2 не записывались, сюжет не
            // видел, что P2 продал рыбу (замечание 22, 2026-12-07).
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
        /// Слушатели событий движка, заданные в инспекторе, копия унаследовала
        /// как есть — с целью в интерфейсе P1 (onNodeStart включал объект окна
        /// диалога P1). Такие слушатели выключаются, а вместо них вешаются
        /// те же вызовы на соответствующие объекты интерфейса P2 (по карте
        /// копии CoopUi). Поддержан вызов без аргумента и с bool
        /// (GameObject.SetActive — единственный, что есть в игре).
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
                        // аргумент в инспекторе — включить (так у onNodeStart)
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
    /// Winch дописывает своих персонажей в общий справочник говорящих
    /// (SpeakerDataLookup) постфиксом на DredgeDialogueView.Awake. Справочник —
    /// общий ассет, и у окна диалога P2 второй проход падал на повторном ключе;
    /// исключение из Awake оставляло окно P2 нерабочим. Для копии P2 повторное
    /// добавление — не ошибка: персонажи уже в справочнике.
    /// </summary>
    [HarmonyLib.HarmonyPatch(typeof(DredgeDialogueView), "Awake")]
    internal static class DialogueViewAwakeGuard
    {
        private static System.Exception Finalizer(System.Exception __exception, DredgeDialogueView __instance)
        {
            // Копия P2 будится в CoopUi.Setup от имени P2 (явный контекст), до
            // того как CoopUi.P2Canvas назначен — поэтому проверка по контексту.
            if (__exception is System.ArgumentException && CoopContext.IsExplicit && CoopContext.Current == Seat.P2)
                return null;
            return __exception;
        }
    }
}
