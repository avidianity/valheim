using System;
using HarmonyLib;
using Item = ItemDrop.ItemData;
using Kind = ItemDrop.ItemData.ItemType;

namespace ValheimQoL
{
    [HarmonyPatch]
    internal static class Slots
    {
        private static readonly Kind[] Gear = {
            Kind.Helmet, Kind.Chest, Kind.Legs, Kind.Shoulder, Kind.Utility, Kind.Trinket
        };

        private static bool Local(Inventory inv)
        {
            return SlotStorage.Active(inv) &&
                Player.m_localPlayer != null && Player.m_localPlayer.GetInventory() == inv;
        }

        private static int Index(Vector2i pos)
        {
            return (pos.y - 4) * 8 + pos.x;
        }

        private static Vector2i Position(int index)
        {
            return new Vector2i(index % 8, 4 + index / 8);
        }

        internal static bool Accepts(int index, Item item)
        {
            if (index < 0 || index >= 12 || item == null || item.m_shared == null) return false;
            var data = item.m_shared;
            if (index < 6) return Gear[index] == data.m_itemType;
            if (index < 9) return IsFood(data);
            return data.m_itemType == Kind.Ammo || data.m_itemType == Kind.AmmoNonEquipable;
        }

        private static bool IsFood(Item.SharedData data)
        {
            return data.m_itemType == Kind.Consumable &&
                (data.m_food > 0 || data.m_foodStamina > 0 || data.m_foodEitr > 0);
        }

        private static bool Allowed(Inventory inv, Vector2i pos, Item item)
        {
            return pos.y < 4 || !Local(inv) || (Plugin.EnabledSlots &&
                pos.x >= 0 && pos.x < 8 && Accepts(Index(pos), item));
        }

        // Check the reverse move before vanilla removes the dragged item for a swap.
        internal static bool CanDrop(InventoryGrid grid, Inventory from, Item item, Vector2i pos)
        {
            Inventory target = grid.GetInventory();
            if (target == null || item == null) return false;
            if (Allowed(target, pos, item))
            {
                Item other = target.GetItemAt(pos.x, pos.y);
                if (other == null || CanMerge(item, other) || Allowed(from, item.m_gridPos, other)) return true;
            }
            Diagnostics.Count(DiagEvent.SlotDropBlocked);
            return false;
        }

        // Merging even part of a stack never moves the destination back into
        // the source. Check both qualities against the grid's swap rules.
        private static bool CanMerge(Item item, Item other)
        {
            return other.m_shared.m_maxStackSize > other.m_stack &&
                item.m_quality == other.m_quality && other.IsSameType(item);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(InventoryGrid), "DropItem")]
        private static bool BeforeDrop(InventoryGrid __instance, Inventory __0, Item __1, Vector2i __3)
        {
            return CanDrop(__instance, __0, __1, __3);
        }

        // OnSelectedItem re-equips the old item after DropItem. Queue normal use only
        // after that work is done, using the actual item clone now in the destination.
        private static Item droppedGear;

        private static readonly System.Reflection.MethodInfo SetupDrag =
            AccessTools.Method(typeof(InventoryGui), "SetupDragItem");
        private static readonly System.Reflection.MethodInfo SetSplitDropping =
            AccessTools.PropertySetter(typeof(InventoryGui), "IsSplitDropping");

        [HarmonyPriority(Priority.First)]
        [HarmonyPrefix, HarmonyPatch(typeof(InventoryGui), "OnSelectedItem")]
        private static bool StartSelection(InventoryGui __instance, InventoryGrid __0, Vector2i __2,
            Item ___m_dragItem, Inventory ___m_dragInventory)
        {
            droppedGear = null;
            // DropItem reports success on a no-op, after vanilla has already
            // cleared equip actions. Cancel before either of those steps.
            if (___m_dragItem == null || !Local(___m_dragInventory) ||
                !CancelSameCell(___m_dragInventory, ___m_dragItem, __0.GetInventory(), __2, Plugin.EnabledSlots)) return true;
            // The setter also clears drop focus on both grids.
            SetSplitDropping.Invoke(__instance, new object[] { false });
            SetupDrag.Invoke(__instance, new object[] { null, null, 1 });
            return false;
        }

        private static bool CancelSameCell(Inventory from, Item item, Inventory target, Vector2i pos, bool enabled)
        {
            if (pos.y < 4 || from != target || item.m_gridPos != pos) return false;
            // Gear triggers auto-equip and read-only cells fail validation.
            // Leave valid food and ammo stacks to vanilla.
            int index = Index(pos);
            return !enabled || index < Gear.Length || !Accepts(index, item);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(InventoryGrid), "DropItem")]
        private static void AfterDrop(InventoryGrid __instance, Vector2i __3, bool __result)
        {
            if (!__result || !Plugin.EnabledSlots || __3.y != 4 || __3.x >= 6) return;
            Inventory inv = __instance.GetInventory();
            if (Local(inv)) droppedGear = inv.GetItemAt(__3.x, __3.y);
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(InventoryGui), "OnSelectedItem")]
        private static void FinishSelection(Exception __exception)
        {
            Item item = droppedGear;
            droppedGear = null;
            if (__exception != null) return;
            Player player = Player.m_localPlayer;
            if (item != null && player != null && player.GetInventory().ContainsItem(item) &&
                !player.IsItemEquiped(item) && !player.IsEquipActionQueued(item))
                player.UseItem(player.GetInventory(), item, true);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Humanoid), "EquipItem")]
        private static void Equipped(Humanoid __instance) { EquipmentChanged(__instance); }

        [HarmonyPostfix, HarmonyPatch(typeof(Humanoid), "UnequipItem")]
        private static void EquipmentChanged(Humanoid __instance)
        {
            if (__instance == Player.m_localPlayer) Plugin.MarkDirty();
        }

        private static uint OccupiedMask(Inventory inv)
        {
            uint occupied = 0;
            foreach (Item item in inv.GetAllItems())
            {
                var p = item.m_gridPos;
                if ((uint)p.y < 4 && (uint)p.x < 8)
                    occupied |= 1u << (8 * p.y + p.x);
            }
            return occupied;
        }

        private static Vector2i NormalSpace(Inventory inv, bool topFirst)
        {
            // GetItemAt scans the item list. Build a map once per lookup instead
            // of rescanning it for each of the 32 backpack cells.
            uint occupied = OccupiedMask(inv);
            if (occupied != uint.MaxValue)
                for (int i = 0; i < 32; ++i)
                {
                    int row = i >> 3;
                    int y = topFirst ? row : 3 - row;
                    int x = i & 7;
                    if ((occupied & (1u << (8 * y + x))) == 0) return new Vector2i(x, y);
                }
            return new Vector2i(-1, -1);
        }

        // A pickup can use food/ammo storage. Spare armour stays in the backpack
        // until equipped, so the backpack's advertised capacity matches placement.
        private static int SpecialtySpace(Inventory inv, Item item, out Vector2i first)
        {
            first = new Vector2i(-1, -1);
            if (!Plugin.EnabledSlots) return 0;
            int start = Accepts(6, item) ? 6 : Accepts(9, item) ? 9 : -1;
            if (start < 0) return 0;
            int count = 0;
            for (int i = start; i < start + 3; ++i)
            {
                Vector2i pos = Position(i);
                if (inv.GetItemAt(pos.x, pos.y) != null) continue;
                if (count++ == 0) first = pos;
            }
            return count;
        }

        internal static void Refresh(Player player)
        {
            if (player == null || !Plugin.EnabledSlots) return;
            Inventory inv = player.GetInventory();
            if (!Local(inv)) return;
            foreach (Item item in inv.GetAllItems())
            {
                if (!item.m_equipped) continue;
                if (SwapQueued(player, inv, item)) Plugin.MarkDirty();
                else MoveGear(inv, item);
            }
            foreach (Item item in inv.GetAllItems()) SortStack(inv, item);
        }

        private static bool SwapQueued(Player player, Inventory inv, Item item)
        {
            int index = Array.IndexOf(Gear, item.m_shared.m_itemType);
            if (index < 0) return false;
            Vector2i dest = Position(index);
            Item old = inv.GetItemAt(dest.x, dest.y);
            return old != null && old != item && player.IsEquipActionQueued(old);
        }

        // Swap coordinates, preserving item identity and queued actions even at capacity.
        private static void MoveGear(Inventory inv, Item item)
        {
            int index = Array.IndexOf(Gear, item.m_shared.m_itemType);
            if (index < 0) return;
            Vector2i dest = Position(index);
            Item old = inv.GetItemAt(dest.x, dest.y);
            if (old == item) return;
            if (old != null)
            {
                if (!Allowed(inv, item.m_gridPos, old)) return;
                old.m_gridPos = item.m_gridPos;
            }
            item.m_gridPos = dest;
            Diagnostics.Count(DiagEvent.SlotGearMoved);
        }

        private static void SortStack(Inventory inv, Item item)
        {
            Vector2i pos = item.m_gridPos;
            if (pos.y == 0 || (pos.y >= 4 && Allowed(inv, pos, item))) return;
            Vector2i dest;
            if (SpecialtySpace(inv, item, out dest) == 0 && pos.y >= 4)
                dest = NormalSpace(inv, false);
            if (dest.x < 0) return;
            item.m_gridPos = dest;
            Diagnostics.Count(DiagEvent.SlotStackMoved);
        }

        // In both vanilla AddItem paths, TopFirst(item) immediately supplies
        // FindEmptySlot's only argument. Retain the item for that one lookup.
        [ThreadStatic] private static Item incoming;

        [HarmonyPostfix, HarmonyPatch(typeof(Inventory), "TopFirst")]
        private static void RememberItem(Inventory __instance, Item __0)
        {
            incoming = Local(__instance) ? __0 : null;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Inventory), "FindEmptySlot")]
        private static bool FindSpace(Inventory __instance, bool __0, ref Vector2i __result)
        {
            Item item = incoming;
            incoming = null;
            if (!Local(__instance)) return true;
            if (SpecialtySpace(__instance, item, out __result) == 0)
                __result = NormalSpace(__instance, __0);
            return false;
        }

        // DoCrafting removes the old item before AddItem searches for an ordinary
        // free cell. Recheck after the crafting timer, before anything is consumed.
        [HarmonyPrefix, HarmonyPriority(Priority.High), HarmonyPatch(typeof(InventoryGui), "DoCrafting")]
        private static bool CheckUpgrade(Player __0, Item ___m_craftUpgradeItem)
        {
            var inv = __0.GetInventory();
            if (!Local(inv) || !WouldLoseUpgrade(inv, ___m_craftUpgradeItem)) return true;
            Diagnostics.Count(DiagEvent.SlotUpgradeBlocked);
            __0.Message(MessageHud.MessageType.Center, "$inventory_needspace");
            return false;
        }

        private static bool WouldLoseUpgrade(Inventory inv, Item upgrade)
        {
            return upgrade != null && upgrade.m_gridPos.y >= 4 && Free(inv) == 0;
        }

        private static int Free(Inventory inv)
        {
            int count = 32;
            foreach (Item item in inv.GetAllItems())
                if (item.m_gridPos.y < 4) --count;
            return Math.Max(0, count);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Inventory), "GetEmptySlots")]
        private static void EmptySlots(Inventory __instance, ref int __result)
        {
            if (Local(__instance)) __result = Free(__instance);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Inventory), "HaveEmptySlot")]
        private static void HasSpace(Inventory __instance, ref bool __result)
        {
            if (Local(__instance)) __result = Free(__instance) > 0;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Inventory), "CanAddItem", typeof(Item), typeof(int))]
        private static void CanAdd(Inventory __instance, Item __0, int __1, ref bool __result)
        {
            if (!__result || !Local(__instance)) return;
            Vector2i first;
            int slots = Free(__instance) + SpecialtySpace(__instance, __0, out first);
            int existing = 0;
            foreach (Item stack in __instance.GetAllItems())
                if (WritableStack(stack, Plugin.EnabledSlots) && CanMerge(__0, stack))
                    existing += stack.m_shared.m_maxStackSize - stack.m_stack;
            __result = existing + slots * __0.m_shared.m_maxStackSize >= (__1 > 0 ? __1 : __0.m_stack);
        }

        // Legacy items in recovery cells or incompatible slots can only be moved out.
        private static bool WritableStack(Item stack, bool enabled)
        {
            var pos = stack.m_gridPos;
            return pos.y < 4 || (enabled && (uint)pos.x < 8 && Accepts(Index(pos), stack));
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Inventory), "FindFreeStackItem")]
        private static void RecoveryStack(Inventory __instance, string __0, int __1, float __2, ref Item __result)
        {
            if (__result == null || WritableStack(__result, Plugin.EnabledSlots) || !Local(__instance)) return;
            __result = FindWritableStack(__instance, __0, __1, __2, Plugin.EnabledSlots);
        }

        private static Item FindWritableStack(Inventory inv, string name, int quality, float level, bool enabled)
        {
            foreach (Item stack in inv.GetAllItems())
                if (WritableStack(stack, enabled) && stack.m_shared.m_name == name && stack.m_quality == quality &&
                    stack.m_worldLevel == level && stack.m_stack < stack.m_shared.m_maxStackSize) return stack;
            return null;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(TombStone), "EasyFitInInventory")]
        private static bool GraveFit(Player __0, Container ___m_container, ref bool __result)
        {
            Inventory bag = __0.GetInventory();
            if (!Local(bag)) return true;
            Inventory grave = ___m_container.GetInventory();
            long start = Diagnostics.StartTimer();
            bool weight = bag.GetTotalWeight() + grave.GetTotalWeight() <= __0.GetMaxCarryWeight();
            __result = weight && GraveRecovery.Fits(bag, grave, Plugin.EnabledSlots);
            Diagnostics.Event(DiagEvent.GraveFit, !weight ? 2 : __result ? 1 : 0,
                bag.NrOfItems(), grave.NrOfItems(), Plugin.EnabledSlots ? 1 : 0);
            Diagnostics.Elapsed(DiagEvent.GraveTiming, start);
            return false;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Inventory), "MoveItemToThis", typeof(Inventory),
            typeof(Item), typeof(int), typeof(int), typeof(int))]
        private static bool MoveAt(Inventory __instance, Item __1, int __3, int __4)
        {
            return Allowed(__instance, new Vector2i(__3, __4), __1);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Inventory), "AddItem", typeof(Item), typeof(Vector2i))]
        private static bool AddAt(Inventory __instance, Item __0, Vector2i __1, ref bool __result)
        {
            if (Allowed(__instance, __1, __0)) return true;
            __result = __instance.AddItem(__0);
            return false;
        }

        // Take All tries original coordinates before retrying via automatic placement.
        // Scope this guard to that operation so save loading never discards legacy items.
        [ThreadStatic] private static Inventory takingInto;

        private struct TakeState
        {
            internal bool Entered;
            internal Inventory Previous;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Inventory), "MoveAll")]
        private static void BeginTake(Inventory __instance, out TakeState __state)
        {
            __state = new TakeState { Entered = true, Previous = takingInto };
            takingInto = Local(__instance) ? __instance : null;
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(Inventory), "MoveAll")]
        private static void EndTake(TakeState __state)
        {
            if (__state.Entered) takingInto = __state.Previous;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Inventory), "AddItem", typeof(Item), typeof(int),
            typeof(int), typeof(int), typeof(bool))]
        private static bool TakeAt(Inventory __instance, Item __0, int __2, int __3)
        {
            return __instance != takingInto || Allowed(__instance, new Vector2i(__2, __3), __0);
        }
    }
}
