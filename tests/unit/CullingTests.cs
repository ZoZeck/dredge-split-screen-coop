namespace DredgeSplitScreen
{
    internal static partial class Program
    {
        // Band thresholds as in the game: 0 — near (always visible), 1 — medium (by visibility), beyond — turned off.
        private static readonly float[] Bands = { 60f, 150f };

        [Test]
        private static void Cull_EachBoatSeesItsSurroundings_FarApart()
        {
            // Boats 800 m apart: an object 30 m from P2 and 830 m from P1 is near P2, so it's visible.
            Eq(0, CoopRules.CullBand(830f, 30f, 5f, Bands), "near P2");
            Eq(0, CoopRules.CullBand(30f, 830f, 5f, Bands), "near P1");
            Eq(1, CoopRules.CullBand(900f, 100f, 0f, Bands), "medium distance from P2");
            Eq(2, CoopRules.CullBand(500f, 400f, 0f, Bands), "far from both — culled");
        }

        [Test]
        private static void Cull_RadiusCountsToSurface()
        {
            Eq(0, CoopRules.CullBand(100f, 100f, 50f, Bands), "large object: 50 m to its surface");
            Eq(0, CoopRules.CullBand(10f, 10f, 50f, Bands), "boat inside the sphere — distance 0");
        }
    }
}
