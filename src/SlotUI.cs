using System.Collections.Generic;
using System.Reflection.Emit;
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
        private static float lastStep;
        private static bool resizeReady, navigationReady;

        [HarmonyPrefix, HarmonyPatch(typeof(InventoryGui), "OnDestroy")]
        private static void Detach()
        {
            firstSlot = null;
            lastWidth = lastStep = 0f;
        }

        private static bool HasPanel(InventoryGrid grid)
        {
            return resizeReady && navigationReady && SlotStorage.Active(grid.GetInventory()) &&
                InventoryGui.instance && InventoryGui.instance.m_playerGrid == grid;
        }

        // UpdateGui writes the height every frame. Correct that write at the source
        // so the layout never oscillates between six and four rows.
        [HarmonyTranspiler, HarmonyPatch(typeof(InventoryGrid), "UpdateGui")]
        private static IEnumerable<CodeInstruction> Resize(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var resize = AccessTools.Method(typeof(RectTransform), "SetSizeWithCurrentAnchors");
            int at = code.FindIndex(c => c.Calls(resize));
            resizeReady = at >= 0 && at == code.FindLastIndex(c => c.Calls(resize));
            if (!resizeReady)
            {
                Diagnostics.Event(DiagEvent.SlotLayoutFallback, 1);
                Plugin.Log.LogWarning("Unknown inventory resize code. Keeping the original grid layout.");
                return code;
            }
            code[at].opcode = OpCodes.Call;
            code[at].operand = AccessTools.Method(typeof(SlotUI), "SetGridSize");
            code.Insert(at, new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(code[at]));
            return code;
        }

        private static void SetGridSize(RectTransform root, RectTransform.Axis axis, float size, InventoryGrid grid)
        {
            if (axis == RectTransform.Axis.Vertical && root == grid.m_gridRoot && HasPanel(grid))
            {
                size = 4 * grid.m_elementSpace;
                if (Mathf.Approximately(root.rect.height, size)) return;
            }
            root.SetSizeWithCurrentAnchors(axis, size);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(InventoryGrid), "UpdateGui")]
        private static void Layout(InventoryGrid __instance, List<InventoryElement> ___m_elements)
        {
            if (___m_elements.Count != 48 || !HasPanel(__instance)) return;

            // Keep vanilla's list order and click handlers. Only the visuals move.
            float step = __instance.m_elementSpace;
            for (int i = 44; i < 48; i++)
            {
                InventoryElement cell = ___m_elements[i];
                if (cell.gameObject.activeSelf != cell.m_used)
                    cell.gameObject.SetActive(cell.m_used);
            }

            float width = InventoryGui.instance.m_player.rect.width;
            if (firstSlot == ___m_elements[32] && width == lastWidth && step == lastStep) return;
            PlaceCells(___m_elements, width, step);
            firstSlot = ___m_elements[32];
            lastWidth = width;
            lastStep = step;
        }

        private static void PlaceCells(List<InventoryElement> cells, float width, float step)
        {
            // Leave room for the armor and weight indicators on the right edge.
            Vector2 origin = new Vector2(width + 100f, ((RectTransform)cells[0].transform).anchoredPosition.y);
            for (int i = 0; i < 16; i++)
            {
                RectTransform rect = (RectTransform)cells[32 + i].transform;
                Vector2i cell = PanelCell(i);
                rect.anchoredPosition = origin + step * new Vector2(cell.x, -cell.y);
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

        private static Vector2i PanelCell(int index)
        {
            return index < 12 ? new Vector2i(index % 3, index / 3) : new Vector2i(3, index - 12);
        }

        // Leave vanilla focus checks, selection/scroll updates and button actions intact.
        // Branch over only the directional block, after the old selection was saved.
        [HarmonyTranspiler, HarmonyPatch(typeof(InventoryGrid), "UpdateGamepad")]
        private static IEnumerable<CodeInstruction> Directions(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var code = new List<CodeInstruction>(instructions);
            var selected = AccessTools.Field(typeof(InventoryGrid), "m_selected");
            var jump = AccessTools.Field(typeof(InventoryGrid), "jumpToNextContainer");
            var changed = AccessTools.Method(typeof(Vector2i), "op_Inequality");
            int start = code.FindIndex(c => c.opcode == OpCodes.Ldstr && Equals(c.operand, "JoyDPadLeft"));
            int end = code.FindIndex(c => c.Calls(changed)) - 3;
            navigationReady = selected != null && selected.FieldType == typeof(Vector2i) &&
                jump != null && jump.FieldType == typeof(bool) && end > start &&
                SelectionSequence(code, start - 3, selected, OpCodes.Stloc_0) &&
                SelectionSequence(code, end, selected, OpCodes.Ldloc_0) &&
                end + 3 == code.FindLastIndex(c => c.Calls(changed));
            if (!navigationReady)
            {
                Diagnostics.Event(DiagEvent.SlotLayoutFallback, 2);
                Plugin.Log.LogWarning("Unknown controller navigation code. Keeping the original grid layout.");
                return code;
            }
            Label compare = generator.DefineLabel();
            code[end].labels.Add(compare);
            code.InsertRange(start, new[] {
                new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(code[start]),
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Ldflda, selected),
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Ldflda, jump),
                new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(SlotUI), "Navigate")),
                new CodeInstruction(OpCodes.Brtrue, compare)
            });
            return code;
        }

        private static bool SelectionSequence(List<CodeInstruction> code, int index,
            System.Reflection.FieldInfo selected, OpCode local)
        {
            return index >= 0 && code[index].opcode == OpCodes.Ldarg_0 &&
                code[index + 1].LoadsField(selected) && code[index + 2].opcode == local;
        }

        private static int Pressed(string dpad, string stick)
        {
            return ZInput.GetButtonDown(dpad) || ZInput.GetButtonDown(stick) ? 1 : 0;
        }

        private static bool Navigate(InventoryGrid grid, ref Vector2i pos, ref bool jump)
        {
            if ((pos.y < 3 && pos.x < 7) || !HasPanel(grid)) return false;
            int dx = Pressed("JoyDPadRight", "JoyLStickRight") - Pressed("JoyDPadLeft", "JoyLStickLeft");
            int dy = Pressed("JoyDPadDown", "JoyLStickDown") - Pressed("JoyDPadUp", "JoyLStickUp");
            UpdateContainerJump(grid, pos, dx, dy, ref jump);
            var next = Move(grid.GetInventory(), pos, dx, dy);
            if ((dx != 0 || dy != 0) && pos != next) Diagnostics.Count(DiagEvent.SlotControllerMove);
            pos = next;
            return true;
        }

        // MoveToUpperInventoryGrid updates only X. After tabbing away from the
        // panel, Y can be a storage row and wide chests can supply X beyond the backpack.
        [HarmonyPrefix, HarmonyPatch(typeof(InventoryGrid), "SetGamepadSelection")]
        private static void ReturnFromContainer(InventoryGrid __instance, ref Vector2i __0)
        {
            if (HasPanel(__instance)) __0 = BackpackSelection(__0);
        }

        private static Vector2i BackpackSelection(Vector2i pos)
        {
            return new Vector2i(System.Math.Min(7, pos.x), System.Math.Min(3, pos.y));
        }

        // Like vanilla, require releasing Down before moving from the last row into a chest.
        private static void UpdateContainerJump(InventoryGrid grid, Vector2i pos, int dx, int dy, ref bool jump)
        {
            if (pos.y == 3 && dx == 0 && dy == 1 && jump && grid.OnMoveToLowerInventoryGrid != null)
            {
                Diagnostics.Count(DiagEvent.SlotControllerJump);
                grid.OnMoveToLowerInventoryGrid(pos);
            }
            if (dy != 0) jump = false;
            else if (pos.y == 3 && !ZInput.GetButton("JoyDPadDown") && !ZInput.GetButton("JoyLStickDown"))
                jump = true;
        }

        private static Vector2i Move(Inventory inventory, Vector2i pos, int dx, int dy)
        {
            if (pos.y >= 4)
            {
                pos = PanelCell((pos.y - 4) * 8 + pos.x);
                pos.x += 8;
            }
            // The fourth panel column only exists on rows with a recovery item.
            pos.x = System.Math.Max(0, System.Math.Min(11, pos.x + dx));
            if (pos.x == 11 && inventory.GetItemAt(4 + pos.y, 5) == null) pos.x = 10;
            int row = System.Math.Max(0, System.Math.Min(3, pos.y + dy));
            if (pos.x != 11 || inventory.GetItemAt(4 + row, 5) != null) pos.y = row;
            if (pos.x < 8) return pos;
            int index = pos.x == 11 ? 12 + pos.y : 3 * pos.y + pos.x - 8;
            return new Vector2i(index % 8, 4 + index / 8);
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
