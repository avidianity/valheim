using System;
using Item = ItemDrop.ItemData;

namespace ValheimQoL
{
    // Dry run of Inventory.MoveAll. The actual transfer stays with the game,
    // including ownership, weight updates and removal from the grave.
    internal sealed class GraveRecovery
    {
        private readonly Item[] cells;
        private readonly int[] room;

        private GraveRecovery(bool enabled)
        {
            cells = new Item[enabled ? 44 : 32];
            room = new int[cells.Length];
        }

        internal static bool Fits(Inventory bag, Inventory grave, bool enabled)
        {
            var plan = new GraveRecovery(enabled);
            if (!plan.ReadBag(bag)) return false;
            var items = grave.GetAllItems();
            var remaining = new int[items.Count];
            for (int i = 0; i < items.Count; i++)
            {
                remaining[i] = plan.PlaceAtSource(items[i]);
                if (remaining[i] < 0) return false;
            }
            for (int i = 0; i < items.Count; i++)
                if (remaining[i] > 0 && !plan.PlaceRemaining(items[i], remaining[i])) return false;
            return true;
        }

        private bool ReadBag(Inventory bag)
        {
            foreach (Item item in bag.GetAllItems())
            {
                int cell = Cell(item.m_gridPos);
                if (cell < 0) return false;
                if (cell >= cells.Length) continue;
                if (cells[cell] != null) return false;
                Reserve(cell, item, item.m_stack);
                if (cell >= 32 && !Slots.Accepts(cell - 32, item)) room[cell] = 0;
            }
            return true;
        }

        private void Reserve(int cell, Item item, int amount)
        {
            cells[cell] = item;
            room[cell] = Math.Max(0, item.m_shared.m_maxStackSize - amount);
        }

        // First pass tries original coordinates, even for hotbar food.
        private int PlaceAtSource(Item item)
        {
            int cell = Cell(item.m_gridPos);
            int amount = item.m_stack;
            if (cell < 0 || amount < 1 || amount > item.m_shared.m_maxStackSize) return -1;
            if (cell >= cells.Length || (cell >= 32 && !Slots.Accepts(cell - 32, item))) return amount;
            if (cells[cell] == null)
            {
                Reserve(cell, item, amount);
                return 0;
            }
            if (cells[cell].IsSameType(item)) amount -= Merge(ref room[cell], amount);
            return amount;
        }

        // Automatic placement merges stacks before taking an empty cell.
        private bool PlaceRemaining(Item item, int amount)
        {
            for (int i = 0; i < cells.Length && amount > 0; i++)
                if (room[i] > 0 && cells[i].m_quality == item.m_quality && cells[i].IsSameType(item))
                    amount -= Merge(ref room[i], amount);
            if (amount == 0) return true;
            int dest = FreeCell(cells, item);
            if (dest < 0) return false;
            Reserve(dest, item, amount);
            return true;
        }

        private static int Cell(Vector2i pos)
        {
            return (uint)pos.x < 8 && (uint)pos.y < 6 ? pos.y * 8 + pos.x : -1;
        }

        private static int Merge(ref int room, int amount)
        {
            int added = Math.Min(room, amount);
            room -= added;
            return added;
        }

        private static int FreeCell(Item[] cells, Item item)
        {
            for (int i = 38; i < cells.Length; i++)
                if (cells[i] == null && Slots.Accepts(i - 32, item)) return i;
            return Array.IndexOf(cells, null, 0, 32);
        }
    }
}
