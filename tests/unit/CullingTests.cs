namespace DredgeSplitScreen
{
    internal static partial class Program
    {
        // Пороги поясов как у игры: 0 — рядом (виден всегда), 1 — средне (по видимости), дальше — погашен.
        private static readonly float[] Bands = { 60f, 150f };

        [Test]
        private static void Cull_EachBoatSeesItsSurroundings_FarApart()
        {
            // Замечание 29: лодки разошлись на 800 м. Объект в 30 м от P2 и в 830 м от P1 —
            // рядом с P2, значит, виден. Раньше (якорь посередине, запас 120 м) гас.
            Eq(0, CoopRules.CullBand(830f, 30f, 5f, Bands), "рядом с P2");
            Eq(0, CoopRules.CullBand(30f, 830f, 5f, Bands), "рядом с P1");
            Eq(1, CoopRules.CullBand(900f, 100f, 0f, Bands), "средне от P2");
            Eq(2, CoopRules.CullBand(500f, 400f, 0f, Bands), "далеко от обеих — погашен");
        }

        [Test]
        private static void Cull_RadiusCountsToSurface()
        {
            Eq(0, CoopRules.CullBand(100f, 100f, 50f, Bands), "большой объект: до поверхности 50 м");
            Eq(0, CoopRules.CullBand(10f, 10f, 50f, Bands), "лодка внутри сферы — расстояние 0");
        }
    }
}
