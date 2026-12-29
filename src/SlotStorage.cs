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
                saving.m_customData[Key] = slots.NrOfItems() + ":" + data.GetBase64();
            }
            bag.Save(__0);
            return false;
        }

        // Player.Load reads custom data just before re-equipping the saved items.
        [HarmonyPrefix, HarmonyPatch(typeof(Player), "EquipInventoryItems")]
        private static void Restore(Player __instance)
        {
            var inv = __instance.GetInventory();
            if (inv.GetWidth() != 8 || inv.GetHeight() != 4) return;
            string value;
            if (__instance.m_customData.TryGetValue(Key, out value))
            {
                try
                {
                    var parts = value.Split(':');
                    var slots = new Inventory("Slots", null, 8, 6);
                    slots.Load(new ZPackage(Convert.FromBase64String(parts[1])));
                    if (slots.NrOfItems() != int.Parse(parts[0]) ||
                        slots.GetAllItems().Exists(i => i.m_gridPos.y < 4))
                        throw new FormatException("Missing or misplaced slot items");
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
            if (Plugin.EnabledSlots && !__instance.m_customData.ContainsKey(Key) &&
                inv.GetWidth() == 8 && inv.GetHeight() == 4) Extend(inv);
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
            if (___m_height < 6 && __instance.GetComponent<TombStone>()) ___m_height = 6;
        }
    }
}
