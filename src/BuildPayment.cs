using System;
using System.Collections.Generic;

namespace ValheimQoL
{
    // Vanilla consumes carried items after TryPlacePiece succeeds. Plan only
    // the shortfall, without moving stacks through the player's backpack.
    internal sealed class BuildPayment
    {
        internal sealed class Draw
        {
            internal Inventory Source;
            internal string Name;
            internal int Amount;
            internal int Quality;

            // Inventory.RemoveItem(name, amount, -1, true) walks the backing
            // list in order and stops as soon as the requested amount is met.
            internal bool UsesCheatedStack()
            {
                int remaining = Amount;
                foreach (var item in Source.GetAllItems())
                {
                    if (item.m_shared.m_name != Name || item.m_worldLevel < Game.m_worldLevel ||
                        (Quality >= 0 && item.m_quality != Quality) || item.m_stack <= 0) continue;
                    if (item.m_cheated) return true;
                    remaining -= item.m_stack;
                    if (remaining <= 0) break;
                }
                return false;
            }
        }

        private readonly Dictionary<string, int> costs = new Dictionary<string, int>();
        private readonly List<Draw> draws = new List<Draw>();
        private bool ready;
        internal Piece.Requirement[] Requirements;
        // Alternative recipes consume a single selected quality. Ordinary costs use any quality.
        internal int Quality = -1;

        internal void Require(string name, int count)
        {
            if (count <= 0) return;
            int previous;
            costs.TryGetValue(name, out previous);
            costs[name] = checked(previous + count);
        }

        // Chest ownership and stack locations may change while waiting.
        // A retry may only pay for the same ingredients and grade.
        internal bool SameCost(BuildPayment other)
        {
            if (other == null || Requirements != other.Requirements || Quality != other.Quality ||
                costs.Count != other.costs.Count) return false;
            foreach (var cost in costs)
            {
                int amount;
                if (!other.costs.TryGetValue(cost.Key, out amount) || amount != cost.Value) return false;
            }
            return true;
        }

        internal bool Plan(Inventory bag, List<Inventory> sources)
        {
            ready = false;
            draws.Clear();
            foreach (var cost in costs)
            {
                int missing = cost.Value - bag.CountItems(cost.Key, Quality, true);
                if (missing > 0 && !Allocate(sources, cost.Key, missing)) return false;
            }
            ready = true;
            return true;
        }

        private bool Allocate(List<Inventory> sources, string name, int missing)
        {
            foreach (Inventory source in sources)
            {
                int amount = Math.Min(missing, source.CountItems(name, Quality, true));
                if (amount == 0) continue;
                draws.Add(new Draw { Source = source, Name = name, Amount = amount, Quality = Quality });
                missing -= amount;
                if (missing == 0) return true;
            }
            return false;
        }

        // Match vanilla's name, quality and world-level checks, but only
        // inspect materials actually sourced from each selected chest.
        internal bool HasCheatedMaterials()
        {
            if (!ready) return false;
            foreach (var draw in draws)
                if (draw.UsesCheatedStack()) return true;
            return false;
        }

        internal bool UsesChests { get { return draws.Count > 0; } }

        internal bool Uses(Inventory inventory)
        {
            foreach (var draw in draws)
                if (draw.Source == inventory) return true;
            return false;
        }

        internal List<Draw> Finish(bool placed)
        {
            if (!ready) return null;
            ready = false;
            return placed ? draws : null;
        }
    }
}
