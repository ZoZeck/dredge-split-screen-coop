using HarmonyLib;
using UnityEngine;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Шов посередине каждой половины на воде (замечание владельца 2026-12-06).
    ///
    /// PlanarReflections (отражения на воде, из URP Boat Attack) перед каждой
    /// камерой рендерит отражение отдельной камерой в текстуру и отдаёт её
    /// шейдеру воды. Камеру отражений он настраивает Camera.CopyFrom(камера
    /// игрока) — и вместе со всем копирует rect половины экрана (0,0,½,1 или
    /// ½,0,½,1). Отражение ложилось только в половину текстуры, а вода читает
    /// текстуру целиком по координатам своей половины — посередине половины
    /// получался стык, свет и отражения расходились.
    ///
    /// Здесь после настройки камере отражений возвращается полный кадр: текстура
    /// и так создаётся по размеру половины (GetDescriptor берёт pixelWidth
    /// камеры игрока), так что пропорции совпадают.
    /// </summary>
    [HarmonyPatch(typeof(PlanarReflections), "UpdateReflectionCamera")]
    internal static class CoopReflections
    {
        // В игре поле статическое: одна камера отражений на всех.
        private static readonly AccessTools.FieldRef<Camera> ReflectionCamera =
            AccessTools.StaticFieldRefAccess<Camera>(AccessTools.Field(typeof(PlanarReflections), "_reflectionCamera"));

        public static Rect LastRect;
        /// <summary>Тест: выключить исправление, чтобы сравнить.</summary>
        public static bool Enabled = true;

        private static void Postfix(PlanarReflections __instance)
        {
            var cam = ReflectionCamera();
            if (cam == null || !Enabled) return;
            if (cam.rect != new Rect(0f, 0f, 1f, 1f)) cam.rect = new Rect(0f, 0f, 1f, 1f);
            LastRect = cam.rect;
        }
    }
}
