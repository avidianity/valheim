using System;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace ValheimQoL
{
    internal static class SlotBags
    {
        private static readonly ConditionalWeakTable<Inventory, object> Extended =
            new ConditionalWeakTable<Inventory, object>();

        internal static bool Active(Inventory inv)
        {
            object marker;
            return inv != null && inv.GetHeight() == 6 && Extended.TryGetValue(inv, out marker);
        }

        internal static void Mark(Inventory inv)
        {
            Extended.GetOrCreateValue(inv);
        }
    }

    [HarmonyPatch]
    internal static class SlotStorage
    {
        private const string Key = "avidianity.slots.v1";

        internal static bool Active(Inventory inv)
        {
            return SlotBags.Active(inv);
        }

        // Player.Load can put items beyond row four before OnSpawned applies
        // the saved row count. Leave custom backpacks and slot records intact.
        private static bool CanExtend(Player player, Inventory inv)
        {
            if (inv.GetWidth() != 8 || inv.GetHeight() != 4) return false;
            string value;
            int rows;
            if (player.TryGetUniqueKeyValue("invrows", out value) &&
                (!Int32.TryParse(value, out rows) || rows != 4)) return false;
            foreach (var item in inv.GetAllItems())
                if ((uint)item.m_gridPos.x >= 8 || (uint)item.m_gridPos.y >= 4) return false;
            return true;
        }

        private static void Extend(Inventory inv)
        {
            SlotBags.Mark(inv);
            inv.SetHeight(6);
            Plugin.MarkDirty();
        }

        [ThreadStatic] private static Player saving;
        private static readonly System.Reflection.MethodInfo UpdateWeight =
            AccessTools.Method(typeof(Inventory), "UpdateTotalWeight");

        [HarmonyPostfix, HarmonyPatch(typeof(Player), "Awake")]
        private static void Watch(Player __instance)
        {
            var inv = __instance.GetInventory();
            if (inv != null) inv.m_onChanged += Plugin.MarkDirty;
        }

        private struct SaveState
        {
            internal bool Entered;
            internal Player Previous;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Player), "Save")]
        private static void Begin(Player __instance, out SaveState __state)
        {
            __state = new SaveState { Entered = true, Previous = saving };
            saving = __instance;
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(Player), "Save")]
        private static void End(SaveState __state)
        {
            if (__state.Entered) saving = __state.Previous;
        }

        // Serialize two snapshots without removing anything from the live inventory.
        [HarmonyPrefix, HarmonyPatch(typeof(Inventory), "Save")]
        private static bool Split(Inventory __instance, ZPackage __0)
        {
            if (!saving || saving.GetInventory() != __instance ||
                !Active(__instance)) return true;
            long started = Diagnostics.StartTimer();
            try { SaveSplit(__instance, __0); }
            catch
            {
                Diagnostics.Event(DiagEvent.InventoryFailure, 1);
                throw;
            }
            finally { Diagnostics.Elapsed(DiagEvent.SlotTiming, started); }
            return false;
        }

        private static void SaveSplit(Inventory inventory, ZPackage package)
        {
            var audit = InventoryDiagnostics.Begin(inventory);
            var bag = new Inventory("Bag", null, 8, 4);
            var slots = new Inventory("Slots", null, 8, 6);
            foreach (var item in inventory.GetAllItems())
                (item.m_gridPos.y < 4 ? bag : slots).GetAllItems().Add(item);
            if (slots.NrOfItems() == 0) saving.m_customData.Remove(Key);
            else
            {
                var data = new ZPackage();
                slots.Save(data);
                saving.m_customData[Key] = SlotSnapshot.Encode(data.GetArray(), slots.NrOfItems());
            }
            bag.Save(package);
            if (audit != null) audit.Saved(bag, slots);
        }

        // Loading can bypass Valheim's position checks. Reject the entire snapshot
        // before mutating the backpack if even one item cannot be restored safely.
        private static bool InExtraRows(Vector2i pos)
        {
            return pos.x >= 0 && pos.x < 8 && pos.y >= 4 && pos.y < 6;
        }

        private static bool ValidStack(ItemDrop.ItemData item)
        {
            return item != null && item.m_shared != null && item.m_stack > 0 &&
                item.m_stack <= item.m_shared.m_maxStackSize;
        }

        private static bool ValidSnapshot(Inventory bag, Inventory slots, int expected)
        {
            if (expected < 1 || expected > 16 || slots.NrOfItems() != expected) return false;
            int occupied = 0;
            foreach (var item in slots.GetAllItems())
            {
                if (!ValidStack(item)) return false;
                var p = item.m_gridPos;
                if (!InExtraRows(p)) return false;
                int bit = 1 << ((p.y - 4) * 8 + p.x);
                if ((occupied & bit) != 0 || bag.GetItemAt(p.x, p.y) != null) return false;
                occupied |= bit;
            }
            return true;
        }

        // Loading a changed prefab can clamp the stack or reset its variant.
        private static bool MatchesSavedItem(ItemDrop.ItemData item, ItemDrop.ItemData saved)
        {
            return item != null && item.m_stack == saved.m_stack && item.m_variant == saved.m_variant;
        }

        private static bool MatchesRecords(Inventory slots, ZPackage data)
        {
            data.SetPos(0);
            var version = (global::Version.Item)data.ReadInt();
            int count = data.ReadUShort();
            if (count != slots.NrOfItems()) return false;
            for (int i = 0; i < count; ++i)
            {
                var record = ItemDrop.ItemData.Load(data, version);
                var saved = record.Item2;
                var item = slots.GetItemAt(saved.m_gridPos.x, saved.m_gridPos.y);
                if (!MatchesSavedItem(item, saved) || !item.m_dropPrefab ||
                    item.m_dropPrefab != ObjectDB.instance.GetItemPrefab(record.Item1)) return false;
            }
            return data.GetPos() == data.Size();
        }

        private static Inventory ReadSlots(Inventory inv, string value, ref int stage, ref int expected, ref int loaded)
        {
            var snapshot = SlotSnapshot.Decode(value);
            expected = snapshot.Count;
            stage = 2;
            var slots = new Inventory("Slots", null, 8, 6);
            var data = new ZPackage(snapshot.Bytes);
            // Inventory.AddItem toggles this flag around Instantiate without a finally.
            bool previous = ZNetView.m_forceDisableInit;
            try { slots.Load(data); }
            finally
            {
                if (ZNetView.m_forceDisableInit != previous) ZNetView.m_forceDisableInit = previous;
            }
            loaded = slots.NrOfItems();
            stage = 3;
            if (data.GetPos() != snapshot.Bytes.Length || !ValidSnapshot(inv, slots, snapshot.Count) ||
                !MatchesRecords(slots, data))
                throw new FormatException("Missing, changed or misplaced slot items");
            if (snapshot.Recovered)
            {
                Diagnostics.Event(DiagEvent.SlotBackup, loaded);
                ZLog.LogWarning("ValheimQoL restored slots from the matching backup.");
            }
            return slots;
        }

        private static void NotifyDeferred(Player player)
        {
            if (!ZNet.instance || player != Player.m_localPlayer) return;
            if (player.m_customData == null || !player.m_customData.ContainsKey(Key)) return;
            if (Diagnostics.Allows(DiagEvent.SlotDeferred))
            {
                int count;
                try { count = SlotSnapshot.Decode(player.m_customData[Key]).Count; }
                catch (Exception) { count = 0; }
                Diagnostics.Event(DiagEvent.SlotDeferred, FeatureHandshake.CompatibleWorld ? 2 : 1, count);
            }
            ZLog.LogWarning("ValheimQoL kept dedicated slot items safely in save data on this world.");
            player.Message(MessageHud.MessageType.Center, "Dedicated slots kept safely in save data on this world.");
        }

        // Player.Load reads custom data just before re-equipping the saved items.
        [HarmonyPrefix, HarmonyPatch(typeof(Player), "EquipInventoryItems")]
        private static void Restore(Player __instance)
        {
            var inv = __instance.GetInventory();
            if (!FeatureHandshake.CompatibleWorld || !CanExtend(__instance, inv))
            {
                NotifyDeferred(__instance);
                return;
            }
            string value;
            if (__instance.m_customData.TryGetValue(Key, out value))
            {
                int stage = 1, expected = 0, loaded = 0;
                Inventory slots;
                InventoryDiagnostics audit;
                long started = Diagnostics.StartTimer();
                try
                {
                    slots = ReadSlots(inv, value, ref stage, ref expected, ref loaded);
                    audit = InventoryDiagnostics.Begin(inv, slots);
                    inv.GetAllItems().AddRange(slots.GetAllItems());
                }
                catch (Exception)
                {
                    Diagnostics.Event(DiagEvent.SlotRejected, stage, expected, loaded);
                    ZLog.LogWarning("ValheimQoL kept unreadable slot data for recovery.");
                    return;
                }
                finally { Diagnostics.Elapsed(DiagEvent.SlotTiming, started); }
                __instance.m_customData.Remove(Key);
                UpdateWeight.Invoke(inv, null);
                if (audit != null) audit.Restored(inv, slots);
            }
            else if (!Plugin.EnabledSlots) return;
            Extend(inv);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Player), "OnSpawned")]
        private static void Spawn(Player __instance)
        {
            var inv = __instance.GetInventory();
            if (Plugin.EnabledSlots && FeatureHandshake.CompatibleWorld && !__instance.m_customData.ContainsKey(Key) &&
                CanExtend(__instance, inv)) Extend(inv);
            Plugin.MarkDirty();
        }

        // Keep the saved vanilla row count. Prevent DropInvalidItems during respawn.
        [HarmonyPrefix, HarmonyPatch(typeof(Player), "SetInventorySize")]
        private static bool KeepRows(Player __instance)
        {
            return !Active(__instance.GetInventory());
        }

        // Block vanilla trader row upgrades before coins or one-time m_buyKey are consumed.
        [HarmonyPrefix, HarmonyPatch(typeof(StoreGui), "BuySelectedItem")]
        private static bool BlockRowUpgrade(Trader.TradeItem ___m_selectedItem)
        {
            var player = Player.m_localPlayer;
            if (___m_selectedItem == null || ___m_selectedItem.m_incrementKey != "invrows" || !player) return true;
            if (!Active(player.GetInventory()) &&
                (player.m_customData == null || !player.m_customData.ContainsKey(Key))) return true;
            player.Message(MessageHud.MessageType.Center,
                "Disable and empty dedicated slots before buying backpack rows.");
            return false;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Container), "Awake")]
        private static void Grave(Container __instance, ref int ___m_height)
        {
            if (___m_height < 6 && __instance.GetComponent<TombStone>() && FeatureHandshake.CompatibleWorld) ___m_height = 6;
        }
    }
}
