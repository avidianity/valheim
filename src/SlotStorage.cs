using System;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace ValheimQoL
{
    [HarmonyPatch]
    internal static class SlotStorage
    {
        private const string Key = "avidianity.slots.v1";
        private static readonly ConditionalWeakTable<Inventory, object> Extended =
            new ConditionalWeakTable<Inventory, object>();

        internal static bool Active(Inventory inv)
        {
            object marker;
            return inv != null && inv.GetHeight() == 6 && Extended.TryGetValue(inv, out marker);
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
            Extended.GetOrCreateValue(inv);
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

        [HarmonyPrefix, HarmonyPatch(typeof(Player), "Save")]
        private static void Begin(Player __instance, out Player __state)
        {
            __state = saving;
            saving = __instance;
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(Player), "Save")]
        private static void End(Player __state) { saving = __state; }

        // Serialize two snapshots without removing anything from the live inventory.
        [HarmonyPrefix, HarmonyPatch(typeof(Inventory), "Save")]
        private static bool Split(Inventory __instance, ZPackage __0)
        {
            if (!saving || saving.GetInventory() != __instance ||
                !Active(__instance)) return true;
            var bag = new Inventory("Bag", null, 8, 4);
            var slots = new Inventory("Slots", null, 8, 6);
            foreach (var item in __instance.GetAllItems())
                (item.m_gridPos.y < 4 ? bag : slots).GetAllItems().Add(item);
            if (slots.NrOfItems() == 0) saving.m_customData.Remove(Key);
            else
            {
                var data = new ZPackage();
                slots.Save(data);
                saving.m_customData[Key] = SlotSnapshot.Encode(data.GetArray(), slots.NrOfItems());
            }
            bag.Save(__0);
            return false;
        }

        // Loading can bypass Valheim's position checks. Reject the entire snapshot
        // before mutating the backpack if even one item cannot be restored safely.
        private static bool InExtraRows(Vector2i pos)
        {
            return pos.x >= 0 && pos.x < 8 && pos.y >= 4 && pos.y < 6;
        }

        private static bool ValidSnapshot(Inventory bag, Inventory slots, int expected)
        {
            if (expected < 1 || expected > 16 || slots.NrOfItems() != expected) return false;
            int occupied = 0;
            foreach (var item in slots.GetAllItems())
            {
                var p = item.m_gridPos;
                if (!InExtraRows(p)) return false;
                int bit = 1 << ((p.y - 4) * 8 + p.x);
                if ((occupied & bit) != 0 || bag.GetItemAt(p.x, p.y) != null) return false;
                occupied |= bit;
            }
            return true;
        }

        // Player.Load reads custom data just before re-equipping the saved items.
        [HarmonyPrefix, HarmonyPatch(typeof(Player), "EquipInventoryItems")]
        private static void Restore(Player __instance)
        {
            var inv = __instance.GetInventory();
            if (!FeatureHandshake.CompatibleWorld) return;
            if (!CanExtend(__instance, inv)) return;
            string value;
            if (__instance.m_customData.TryGetValue(Key, out value))
            {
                try
                {
                    var snapshot = SlotSnapshot.Decode(value);
                    var slots = new Inventory("Slots", null, 8, 6);
                    var data = new ZPackage(snapshot.Bytes);
                    slots.Load(data);
                    if (data.GetPos() != snapshot.Bytes.Length || !ValidSnapshot(inv, slots, snapshot.Count))
                        throw new FormatException("Missing or misplaced slot items");
                    if (snapshot.Recovered) ZLog.LogWarning("ValheimQoL restored slots from the matching backup.");
                    inv.GetAllItems().AddRange(slots.GetAllItems());
                }
                catch (Exception error)
                {
                    ZLog.LogWarning("ValheimQoL kept unreadable slot data for recovery: " + error);
                    return;
                }
                __instance.m_customData.Remove(Key);
                UpdateWeight.Invoke(inv, null);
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

        [HarmonyPrefix, HarmonyPatch(typeof(Container), "Awake")]
        private static void Grave(Container __instance, ref int ___m_height)
        {
            if (___m_height < 6 && __instance.GetComponent<TombStone>() && FeatureHandshake.CompatibleWorld) ___m_height = 6;
        }
    }
}
