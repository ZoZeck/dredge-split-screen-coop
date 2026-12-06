using UnityEngine;
using Winch.Core;

namespace DredgeSplitScreen
{
    /// <summary>
    /// Если при включении коопа P1 стоит у причала (игра загружается у причала,
    /// и F10 почти всегда жмут там), лодка P2 появляется у ТОГО ЖЕ причала на
    /// свободном месте и сразу пришвартована (решение владельца 2026-12-06).
    ///
    /// Делается так же, как игра ставит лодку при загрузке сейва
    /// (GameSceneInitializer.LoadPlayer): лодка — на место DockPOI.dockSlots[i],
    /// затем Player.Dock(dock, i, …) от имени P2 — у P2 поднимается его
    /// интерфейс причала. Место — ближайшее к P1 из свободных (не то, где стоит
    /// P1). Свободного нет или P1 не у причала — остаётся поиск открытой воды
    /// рядом (CoopBoat.FindSpawn).
    ///
    /// Выполняется через несколько кадров после клонирования — после Start
    /// клона и привязки ввода P2 (CoopBoat.Tick).
    /// </summary>
    internal static class CoopStartDock
    {
        public static int DockedSlot = -1;

        public static void TryDockSecondary()
        {
            DockedSlot = -1;
            var p1 = CoopBoat.Primary; var p2 = CoopBoat.Secondary;
            if (p1 == null || p2 == null || !p1.IsDocked || p1.CurrentDock == null) return;

            DockPOI poi = null;
            foreach (var d in Object.FindObjectsOfType<DockPOI>())
                if (d.dock == p1.CurrentDock) { poi = d; break; }
            if (poi == null || poi.dockSlots == null || poi.dockSlots.Length == 0)
            {
                WinchCore.Log.Info($"[SplitScreen] start dock: no DockPOI for {p1.CurrentDock.name}");
                return;
            }

            // Место P1 — ближайшее к его лодке; P2 — ближайшее к P1 из остальных.
            int p1Slot = -1; float best = float.MaxValue;
            for (int i = 0; i < poi.dockSlots.Length; i++)
            {
                if (poi.dockSlots[i] == null) continue;
                float d = Flat(poi.dockSlots[i].position - p1.transform.position);
                if (d < best) { best = d; p1Slot = i; }
            }
            int slot = -1; best = float.MaxValue;
            for (int i = 0; i < poi.dockSlots.Length; i++)
            {
                if (i == p1Slot || poi.dockSlots[i] == null) continue;
                float d = Flat(poi.dockSlots[i].position - poi.dockSlots[p1Slot].position);
                if (d < best) { best = d; slot = i; }
            }
            if (slot < 0)
            {
                WinchCore.Log.Info($"[SplitScreen] start dock: {poi.name} has no free slot (P1 at {p1Slot}) — P2 stays in open water");
                return;
            }

            var t = poi.dockSlots[slot];
            var pos = new Vector3(t.position.x, p2.transform.position.y, t.position.z);
            // Нос — как у P1 относительно его места (обычно вдоль причала).
            var rot = Quaternion.LookRotation(Vector3.Dot(p1.transform.forward, poi.dockSlots[p1Slot].forward) >= 0f ? t.forward : -t.forward);
            var rb = p2.GetComponent<Rigidbody>();
            if (rb != null) { rb.velocity = Vector3.zero; rb.angularVelocity = Vector3.zero; rb.position = pos; rb.rotation = rot; }
            p2.transform.SetPositionAndRotation(pos, rot);

            using (CoopContext.As(Seat.P2))
                p2.Dock(poi.dock, slot, true);
            DockedSlot = slot;
            WinchCore.Log.Info($"[SplitScreen] start dock: P2 docked at {poi.name} slot {slot} (P1 at {p1Slot}) ({pos.x:F1},{pos.z:F1})");
        }

        private static float Flat(Vector3 v) { v.y = 0f; return v.magnitude; }
    }
}
