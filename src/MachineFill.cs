using System;
using HarmonyLib;
using UnityEngine;
using Item = ItemDrop.ItemData;

namespace ValheimQoL
{
    internal static class MachineFill
    {
        // These are the same owner-side mutations used by RPC_AddOre and
        // RPC_AddFuel. One effect and inventory change per batch avoid a
        // burst of RPCs and notifications for every piece of wood.
        private static readonly Func<Smelter, int> Queued = Bind<Func<Smelter, int>>("GetQueueSize");
        private static readonly Func<Smelter, float> Fuel = Bind<Func<Smelter, float>>("GetFuel");
        private static readonly Action<Smelter, float> SetFuel = Bind<Action<Smelter, float>>("SetFuel");
        private static readonly Action<Smelter, string, bool> Queue = Bind<Action<Smelter, string, bool>>("QueueOre");

        private static T Bind<T>(string name) where T : class
        {
            return (T)(object)Delegate.CreateDelegate(typeof(T), AccessTools.Method(typeof(Smelter), name));
        }

        internal static int Capacity(int maximum, float used)
        {
            if (maximum <= 0 || !(used >= 0f && used < maximum)) return 0;
            return maximum - (int)Math.Ceiling(used);
        }

        internal static int Load(Inventory bag, Smelter machine, Switch input, ZNetView view)
        {
            // One snapshot per press, even for machines with many conversions.
            var items = bag.GetAllItems().ToArray();
            bool fuel = input == machine.m_addWoodSwitch;
            int moved = 0;
            if (fuel && machine.m_fuelItem)
                moved = Transfer(machine, bag, items, machine.m_fuelItem, true, view);
            else if (input == machine.m_addOreSwitch)
                moved = LoadInputs(machine, bag, items, view);
            if (moved > 0)
            {
                Diagnostics.Count(fuel ? DiagEvent.FuelLoaded : DiagEvent.InputLoaded, moved);
                var effects = fuel ? machine.m_fuelAddedEffects : machine.m_oreAddedEffects;
                effects.Create(machine.transform.position, machine.transform.rotation);
            }
            return moved;
        }

        private static int LoadInputs(Smelter machine, Inventory bag, Item[] items, ZNetView view)
        {
            int moved = 0;
            foreach (var conversion in machine.m_conversion)
            {
                if (!Owned(view) || Queued(machine) >= machine.m_maxOre) break;
                if (!conversion.m_from) continue;
                moved += Transfer(machine, bag, items, conversion.m_from, false, view);
            }
            return moved;
        }

        private static int Transfer(Smelter machine, Inventory bag, Item[] items, ItemDrop source, bool fuel, ZNetView view)
        {
            string prefab = source.gameObject.name;
            int moved = 0;
            foreach (var item in items)
            {
                if (!Matches(bag, item, prefab)) continue;
                if (!Owned(view)) break;
                float used = Used(machine, fuel);
                if (!Compatible(view, item, fuel, used)) continue;
                int count = Math.Min(item.m_stack, Capacity(fuel ? machine.m_maxFuel : machine.m_maxOre, used));
                if (count == 0) break;
                int accepted = Add(machine, bag, item, prefab, fuel, used, count, view);
                moved += accepted;
                if (accepted < count) break;
            }
            return moved;
        }

        private static bool Matches(Inventory bag, Item item, string prefab)
        {
            return QuickDeposit.InPack(bag, item) && item.m_dropPrefab && item.m_dropPrefab.name == prefab &&
                bag.ContainsItem(item);
        }

        private static bool Owned(ZNetView view)
        {
            return view && view.IsValid() && view.IsOwner();
        }

        private static float Used(Smelter machine, bool fuel)
        {
            return fuel ? Fuel(machine) : Queued(machine);
        }

        // Vanilla stores a single provenance flag for the entire queue.
        private static bool Compatible(ZNetView view, Item item, bool fuel, float used)
        {
            return fuel || used == 0 || view.GetZDO().GetBool(ZDOVars.s_cheatedQueued, false) == item.m_cheated;
        }

        private static int Add(Smelter machine, Inventory bag, Item item, string prefab,
            bool fuel, float used, int count, ZNetView view)
        {
            if (!Owned(view)) return 0;
            if (!bag.RemoveItem(item, count)) return 0;
            // Inventory callbacks run synchronously and can invalidate the handoff.
            if (!Owned(view) || Used(machine, fuel) != used || !Compatible(view, item, fuel, used))
            {
                Refund(bag, item, count, 0);
                return 0;
            }
            int accepted = 0;
            try
            {
                if (fuel) SetFuel(machine, used + count);
                else for (int i = 0; i < count; ++i) Queue(machine, prefab, item.m_cheated);
            }
            finally
            {
                float current = Used(machine, fuel);
                accepted = Math.Max(0, Math.Min(count, (int)Math.Round(current - used)));
                if (accepted < count) Refund(bag, item, count, accepted);
            }
            return accepted;
        }

        private static void Refund(Inventory bag, Item item, int count, int accepted)
        {
            var refund = item.Clone();
            refund.m_stack = count - accepted;
            Diagnostics.Event(DiagEvent.DepositFailure, 2, count, accepted, 0);
            if (!bag.AddItem(refund)) throw new InvalidOperationException("Unable to restore rejected input");
        }
    }
}
