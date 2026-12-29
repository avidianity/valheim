using System.Collections.Generic;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace ValheimQoL
{
    [HarmonyPatch]
    internal static class SlotUI
    {
        private static readonly string[] Labels = {
            "Helmet", "Chest", "Legs", "Cape", "Utility", "Trinket",
            "Food 1", "Food 2", "Food 3", "Ammo 1", "Ammo 2", "Ammo 3"
        };

        private static InventoryElement firstSlot;
        private static float lastWidth;

        [HarmonyPostfix, HarmonyPatch(typeof(InventoryGrid), "UpdateGui")]
        private static void Layout(InventoryGrid __instance, List<InventoryElement> ___m_elements)
        {
            InventoryGui gui = InventoryGui.instance;
            if (!gui || gui.m_playerGrid != __instance ||
                ___m_elements.Count != 48 || !SlotStorage.Active(__instance.GetInventory())) return;

            // Keep vanilla's list order and click handlers. Only the visuals move.
            float step = __instance.m_elementSpace;
            __instance.m_gridRoot.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, 4 * step);
            for (int i = 44; i < 48; i++)
            {
                InventoryElement cell = ___m_elements[i];
                if (cell.gameObject.activeSelf != cell.m_used)
                    cell.gameObject.SetActive(cell.m_used);
            }

            float width = gui.m_player.rect.width;
            if (firstSlot == ___m_elements[32] && width == lastWidth) return;
            PlaceCells(___m_elements, width, step);
            firstSlot = ___m_elements[32];
            lastWidth = width;
        }

        private static void PlaceCells(List<InventoryElement> cells, float width, float step)
        {
            // Leave room for the armor and weight indicators on the right edge.
            Vector2 origin = new Vector2(width + 100f, ((RectTransform)cells[0].transform).anchoredPosition.y);
            for (int i = 0; i < 16; i++)
            {
                RectTransform rect = (RectTransform)cells[32 + i].transform;
                rect.anchoredPosition = origin + step * new Vector2(i < 12 ? i % 3 : 3, -(i < 12 ? i / 3 : i - 12));
                if (i >= 12) continue;

                Label(rect, i);
            }
        }

        private static void Label(RectTransform rect, int i)
        {
            TMP_Text label = rect.Find("binding").GetComponent<TMP_Text>();
            RectTransform area = label.rectTransform;
            area.anchorMin = Vector2.zero;
            area.anchorMax = Vector2.one;
            area.offsetMin = new Vector2(3f, 0f);
            area.offsetMax = new Vector2(-3f, -2f);
            label.alignment = TextAlignmentOptions.Top;
            label.enableAutoSizing = true;
            label.fontSizeMin = 9f;
            label.fontSizeMax = 14f;
            label.raycastTarget = false;
            label.text = Labels[i];
            label.enabled = true;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(InventoryGrid), "GetGamepadSelectedElement")]
        private static void SkipHidden(InventoryGrid __instance, ref Vector2i ___m_selected)
        {
            var pos = ___m_selected;
            if (pos.y != 5 || pos.x < 4) return;
            var inv = __instance.GetInventory();
            if (SlotStorage.Active(inv) && inv.GetItemAt(pos.x, pos.y) == null)
                ___m_selected.x = 3;
        }

        // Vanilla unequips both items before DropItem checks the destination.
        [HarmonyPrefix, HarmonyPatch(typeof(InventoryGui), "OnSelectedItem")]
        private static bool Validate(InventoryGrid grid, Vector2i pos, GameObject ___m_dragGo,
            Inventory ___m_dragInventory, ItemDrop.ItemData ___m_dragItem)
        {
            return !___m_dragGo || ___m_dragItem == null ||
                Slots.CanDrop(grid, ___m_dragInventory, ___m_dragItem, pos);
        }
    }
}
