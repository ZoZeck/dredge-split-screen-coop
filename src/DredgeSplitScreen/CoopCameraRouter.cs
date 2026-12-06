using System;
using System.Collections.Generic;
using System.Reflection;
using Cinemachine;
using HarmonyLib;
using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Развод камер по игрокам через ИМЕНА осей, а не через провайдеры.
    ///
    /// Почему не провайдеры. DREDGE-овский CinemachineFreeLookInputProvider — не
    /// AxisState.IInputAxisProvider, а обычный MonoBehaviour, который в своём
    /// Start присваивает СТАТИЧЕСКОЕ поле CinemachineCore.GetInputAxis. Один
    /// делегат на всю библиотеку: чей Start отработал последним, тот и кормит
    /// все риги разом.
    ///
    /// Предыдущая попытка ставила клону собственный AxisState.IInputAxisProvider
    /// через SetInputAxisProvider. Это ломается: CinemachineFreeLook при любой
    /// переинициализации (OnValidate, смена ригов) зовёт UpdateInputAxisProvider,
    /// а тот сперва сбрасывает провайдеры осей в null и переставляет их из
    /// GetComponent. Наш провайдер исчезает, риг клона падает обратно на
    /// глобальную делегату — то есть на стик ПЕРВОГО игрока, и камеры начинают
    /// драться.
    ///
    /// Здесь вместо этого:
    ///   * каждой оси виртуальных камер клона имя получает префикс "CoopP2:";
    ///   * CinemachineCore.GetInputAxis ставится один раз на диспетчер, который
    ///     по префиксу решает, чей это риг, и зовёт GetAxisCustom нужного
    ///     провайдера с исходным именем оси.
    ///
    /// Имена осей — обычные сериализованные строки, UpdateInputAxisProvider их не
    /// трогает, поэтому развод переживает любую переинициализацию. Оба провайдера
    /// остаются включёнными, так что оба игрока получают штатные блокировки
    /// (пауза, радиальное меню, рецентровка) без их переписывания.
    ///
    /// Известный компромисс: внутри GetAxisCustom есть чтение
    /// GameManager.Input.Controls.<кнопка>.IsPressed напрямую, в обход обёртки,
    /// поэтому модификатор свободного обзора у второго игрока слушает кнопку
    /// первого. CoopRebind до прямого обращения к Controls не дотягивается.
    /// </summary>
    internal static class CoopCameraRouter
    {
        private const string Prefix = "CoopP2:";

        private static Func<string, float> _p1Axis;
        private static Func<string, float> _p2Axis;
        private static CinemachineCore.AxisInputDelegate _vanillaDelegate;
        private static readonly List<Action> Restore = new List<Action>();
        private static bool _installed;

        public static bool IsInstalled => _installed;

        /// <summary>Сколько осей переименовано — для лога.</summary>
        public static int RenamedAxes { get; private set; }

        public static void Install(CinemachineFreeLookInputProvider p1,
                                   CinemachineFreeLookInputProvider p2,
                                   GameObject cloneRoot)
        {
            Uninstall();

            var getAxisCustom = AccessTools.Method(typeof(CinemachineFreeLookInputProvider), "GetAxisCustom");
            if (getAxisCustom == null) throw new Exception("GetAxisCustom not found");

            if (p1 != null)
                _p1Axis = (Func<string, float>)Delegate.CreateDelegate(typeof(Func<string, float>), p1, getAxisCustom);
            if (p2 != null)
                _p2Axis = (Func<string, float>)Delegate.CreateDelegate(typeof(Func<string, float>), p2, getAxisCustom);

            RenamedAxes = PrefixAxisNames(cloneRoot);

            _vanillaDelegate = CinemachineCore.GetInputAxis;
            CinemachineCore.GetInputAxis = Dispatch;
            _installed = true;

            WinchCore.Log.Info(
                $"[SplitScreen] camera router installed: renamedAxes={RenamedAxes} " +
                $"p1Provider={(p1 != null)} p2Provider={(p2 != null)}");
        }

        public static void Uninstall()
        {
            for (int i = Restore.Count - 1; i >= 0; i--)
            {
                try { Restore[i](); } catch { /* сцена уже могла уехать */ }
            }
            Restore.Clear();

            if (_installed && _vanillaDelegate != null)
                CinemachineCore.GetInputAxis = _vanillaDelegate;

            _vanillaDelegate = null;
            _p1Axis = null;
            _p2Axis = null;
            RenamedAxes = 0;
            _installed = false;
        }

        private static float Dispatch(string axisName)
        {
            try
            {
                // GetAxisCustom внутри читает GameManager.Input.Controls напрямую;
                // в своём контексте он получает набор своего геймпада.
                if (!string.IsNullOrEmpty(axisName) && axisName.StartsWith(Prefix, StringComparison.Ordinal))
                {
                    if (_p2Axis == null) return 0f;
                    using (CoopContext.As(Seat.P2)) return _p2Axis(axisName.Substring(Prefix.Length));
                }

                if (_p1Axis == null) return 0f;
                using (CoopContext.As(Seat.P1)) return _p1Axis(axisName);
            }
            catch
            {
                return 0f;
            }
        }

        /// <summary>
        /// Приписывает префикс каждому непустому AxisState.m_InputAxisName во всей
        /// иерархии клона. AxisState — структура, поэтому значение берётся,
        /// правится в боксе и кладётся обратно.
        ///
        /// Сканируются все поля типа AxisState у всех MonoBehaviour: так разом
        /// накрываются CinemachineFreeLook.m_XAxis/m_YAxis, m_XAxis орбитальных
        /// транспозеров трёх ригов и оси CinemachinePOV, если они есть.
        /// </summary>
        private static int PrefixAxisNames(GameObject root)
        {
            if (root == null) return 0;

            var nameField = AccessTools.Field(typeof(AxisState), "m_InputAxisName");
            if (nameField == null) { WinchCore.Log.Warn("[SplitScreen] AxisState.m_InputAxisName not found"); return 0; }

            int n = 0;
            var seen = new List<string>();

            foreach (var comp in root.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (comp == null) continue;
                foreach (var f in comp.GetType().GetFields(
                             BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
                {
                    if (f.FieldType != typeof(AxisState)) continue;

                    object boxed;
                    try { boxed = f.GetValue(comp); }
                    catch { continue; }
                    if (boxed == null) continue;

                    var current = nameField.GetValue(boxed) as string;
                    if (string.IsNullOrEmpty(current)) continue;
                    if (current.StartsWith(Prefix, StringComparison.Ordinal)) continue;

                    nameField.SetValue(boxed, Prefix + current);
                    f.SetValue(comp, boxed);
                    n++;
                    if (seen.Count < 8) seen.Add($"{comp.GetType().Name}.{f.Name}=\"{current}\"");

                    var capturedComp = comp;
                    var capturedField = f;
                    var capturedName = current;
                    Restore.Add(() =>
                    {
                        if (capturedComp == null) return;
                        var b = capturedField.GetValue(capturedComp);
                        nameField.SetValue(b, capturedName);
                        capturedField.SetValue(capturedComp, b);
                    });
                }
            }

            if (seen.Count > 0)
                WinchCore.Log.Info("[SplitScreen] P2 axes renamed:\n    " + string.Join("\n    ", seen.ToArray()));
            return n;
        }

        /// <summary>Диагностика: что сейчас видят риги обоих игроков.</summary>
        public static string Describe(CinemachineFreeLook p1Rig, CinemachineFreeLook p2Rig)
        {
            return $"P1 rig[{DescribeRig(p1Rig)}] P2 rig[{DescribeRig(p2Rig)}]";
        }

        private static string DescribeRig(CinemachineFreeLook rig)
        {
            if (rig == null) return "null";
            return $"x=\"{rig.m_XAxis.m_InputAxisName}\":{rig.m_XAxis.Value:F1} " +
                   $"y=\"{rig.m_YAxis.m_InputAxisName}\":{rig.m_YAxis.Value:F2} " +
                   $"provider={rig.m_XAxis.HasInputProvider}";
        }
    }
}
