using System.Collections.Generic;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace ValheimQoL
{
    // A transfer may merge stacks or leave some items behind. Compare units by
    // category and upgrade level. Only aggregate numbers leave this class.
    [HarmonyPatch]
    internal sealed class InventoryDiagnostics
    {
        private readonly Dictionary<long, long> balance = new Dictionary<long, long>();
        private readonly HashSet<long> occupied = new HashSet<long>();
        private readonly int firstStacks, firstUnits, secondUnits;
        private readonly long started;
        private int faults;
        private bool completed;

        private InventoryDiagnostics(Inventory first, Inventory second)
        {
            started = Diagnostics.StartTimer();
            firstStacks = first.NrOfItems();
            firstUnits = Scan(first, 1, first.GetHeight());
            if (second != null) secondUnits = Scan(second, 1, second.GetHeight());
        }

        internal static InventoryDiagnostics Begin(Inventory first, Inventory second = null)
        {
            return Diagnostics.Enabled && first != null ? new InventoryDiagnostics(first, second) : null;
        }

        private int Scan(Inventory inventory, int sign, int height)
        {
            occupied.Clear();
            int units = 0;
            foreach (var item in inventory.GetAllItems())
            {
                if (item == null || item.m_shared == null)
                {
                    faults |= 1;
                    continue;
                }
                if (item.m_stack <= 0 || item.m_stack > item.m_shared.m_maxStackSize) faults |= 1;
                var p = item.m_gridPos;
                if ((uint)p.x >= inventory.GetWidth() || (uint)p.y >= height) faults |= 2;
                else if (!occupied.Add(((long)p.y << 32) | (uint)p.x)) faults |= 4;
                long previous;
                int quality = item.m_shared.m_maxQuality > 1 ? item.m_quality : 0;
                long kind = ((long)item.m_shared.m_itemType << 32) | (uint)quality;
                balance.TryGetValue(kind, out previous);
                balance[kind] = previous + (long)sign * item.m_stack;
                units += item.m_stack;
            }
            return units;
        }

        private void Check(int phase, int after)
        {
            foreach (long delta in balance.Values)
                if (delta != 0) faults |= 8;
            if (faults != 0)
                Diagnostics.Event(DiagEvent.InventoryIntegrity, phase, faults, firstUnits + secondUnits, after);
        }

        internal void Saved(Inventory bag, Inventory slots)
        {
            int normal = Scan(bag, -1, 4);
            int extra = Scan(slots, -1, 6);
            Check(1, normal + extra);
            Diagnostics.Event(DiagEvent.SlotSave, bag.NrOfItems(), slots.NrOfItems(), normal, extra);
        }

        internal void Restored(Inventory bag, Inventory slots)
        {
            // Extend runs after restore, so the live bag still reports four rows.
            Check(2, Scan(bag, -1, 6));
            Diagnostics.Event(DiagEvent.SlotRestore, firstStacks, slots.NrOfItems(), firstUnits, secondUnits);
        }

        private static readonly ConditionalWeakTable<Inventory, object> Graves = new ConditionalWeakTable<Inventory, object>();

        [HarmonyPostfix, HarmonyPatch(typeof(Container), "Awake")]
        private static void TrackGrave(Container __instance)
        {
            if (!Diagnostics.Enabled || !__instance.GetComponent<TombStone>()) return;
            var inventory = __instance.GetInventory();
            if (inventory != null) Graves.GetOrCreateValue(inventory);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Inventory), "MoveAll")]
        private static void BeforeTake(Inventory __instance, Inventory __0, out InventoryDiagnostics __state)
        {
            object marker;
            __state = SlotStorage.Active(__instance) || (__0 != null && Graves.TryGetValue(__0, out marker))
                ? Begin(__0, __instance) : null;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Inventory), "MoveInventoryToGrave")]
        private static void BeforeDeath(Inventory __instance, Inventory __0, out InventoryDiagnostics __state)
        {
            __state = SlotStorage.Active(__0) ? Begin(__0, __instance) : null;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Inventory), "MoveAll")]
        private static void AfterTake(Inventory __instance, Inventory __0, InventoryDiagnostics __state)
        {
            if (__state != null) __state.Finish(__0, __instance, false);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Inventory), "MoveInventoryToGrave")]
        private static void AfterDeath(Inventory __instance, Inventory __0, InventoryDiagnostics __state)
        {
            if (__state != null) __state.Finish(__0, __instance, true);
        }

        private void Finish(Inventory source, Inventory destination, bool death)
        {
            completed = true;
            int left = Scan(source, -1, source.GetHeight());
            int received = Scan(destination, -1, destination.GetHeight());
            Check(death ? 4 : 3, left + received);
            if (death)
                Diagnostics.Event(DiagEvent.InventoryDeath, firstStacks, source.NrOfItems(), firstUnits, left);
            else
                Diagnostics.Event(DiagEvent.InventoryTake, firstUnits, left, secondUnits, received);
            object marker;
            if (death || Graves.TryGetValue(source, out marker)) Diagnostics.Elapsed(DiagEvent.GraveTiming, started);
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(Inventory), "MoveAll")]
        private static void EndTake(InventoryDiagnostics __state, System.Exception __exception)
        {
            if (__exception != null && __state != null && !__state.completed) Diagnostics.Event(DiagEvent.InventoryFailure, 3);
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(Inventory), "MoveInventoryToGrave")]
        private static void EndDeath(InventoryDiagnostics __state, System.Exception __exception)
        {
            if (__exception != null && __state != null && !__state.completed) Diagnostics.Event(DiagEvent.InventoryFailure, 4);
        }
    }
}
