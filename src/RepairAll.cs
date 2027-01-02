using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;
using Item = ItemDrop.ItemData;

namespace ValheimQoL
{
    internal static class RepairBatch
    {
        // Match InventoryGui.RepairOneItem's skill award per item. Only the
        // notification, station effect and interface refresh are batched.
        internal static int Apply(List<Item> worn, Func<Item, bool> eligible, Action<float> award, out int skipped)
        {
            int repaired = 0;
            skipped = 0;
            foreach (var item in worn)
            {
                if (!eligible(item)) { skipped++; continue; }
                float maximum = item.GetMaxDurability();
                if (maximum <= 0f || item.m_durability >= maximum) continue;
                award(1f - item.m_durability / maximum);
                item.m_durability = maximum;
                ++repaired;
            }
            return repaired;
        }
    }

    [HarmonyPatch]
    internal static class RepairAll
    {
        private static InventoryGui owner;
        private static RectTransform root, original;
        private static Button button;
        private static Image glow;
        private static bool failed;
        private static Func<Item, bool> canRepair;
        private static Action refresh;
        private static Action<bool> refreshCrafting;

        private static T Bind<T>(string method) where T : class
        {
            return Delegate.CreateDelegate(typeof(T), owner, AccessTools.Method(typeof(InventoryGui), method)) as T;
        }

        private static bool AtStation(Button stock)
        {
            return stock.gameObject.activeSelf && Player.m_localPlayer && Player.m_localPlayer.GetCurrentCraftingStation();
        }

        [HarmonyPostfix, HarmonyPatch(typeof(InventoryGui), "UpdateRepair")]
        private static void Sync(InventoryGui __instance, Button ___m_repairButton, Transform ___m_repairPanel,
            Image ___m_repairButtonGlow, Transform ___m_repairPanelSelection)
        {
            if (owner != __instance)
            {
                Clear();
                owner = __instance;
            }
            if (failed || !___m_repairButton) return;
            if (!AtStation(___m_repairButton))
            {
                if (root && root.gameObject.activeSelf) root.gameObject.SetActive(false);
                return;
            }
            try
            {
                if (!root) Create(___m_repairButton, ___m_repairPanel, ___m_repairButtonGlow, ___m_repairPanelSelection);
                Mirror(___m_repairButton, ___m_repairButtonGlow);
            }
            catch (Exception error)
            {
                Clear();
                owner = __instance;
                failed = true;
                Diagnostics.Event(DiagEvent.RepairFailure, 1);
                Plugin.Log.LogWarning("Could not add Repair All button: " + error.Message);
            }
        }

        private static void Create(Button stock, Transform panel, Image light, Transform selection)
        {
            canRepair = Bind<Func<Item, bool>>("CanRepair");
            refresh = Bind<Action>("UpdateRepair");
            refreshCrafting = Bind<Action<bool>>("UpdateCraftingPanel");

            // Keep the native frame when it belongs exclusively to this button.
            bool framed = panel && stock.transform.IsChildOf(panel) &&
                panel.GetComponentsInChildren<Button>(true).Length == 1;
            original = (RectTransform)(framed ? panel : stock.transform);
            root = UnityEngine.Object.Instantiate(original, original.parent, false);
            root.name = "ValheimQoL_RepairAll";
            button = root.GetComponentInChildren<Button>(true);
            button.onClick = new Button.ButtonClickedEvent();
            button.onClick.AddListener(Clicked);
            button.navigation = new Navigation { mode = Navigation.Mode.None };
            DisableGamePadHints();
            ConfigureClone(selection, light);
        }

        private static void DisableGamePadHints()
        {
            foreach (var input in root.GetComponentsInChildren<UIGamePad>(true))
            {
                input.enabled = false;
                if (input.m_hint && input.m_hint.transform.IsChildOf(root))
                    input.m_hint.SetActive(false);
            }
        }

        private static void ConfigureClone(Transform selection, Image light)
        {
            foreach (var tip in root.GetComponentsInChildren<UITooltip>(true))
            {
                tip.m_gamepadFocusObject = null;
                tip.m_topic = "Repair all";
                tip.m_text = "Repair all eligible items";
            }
            var highlight = Counterpart(selection);
            if (highlight && !button.transform.IsChildOf(highlight)) highlight.gameObject.SetActive(false);
            var icon = light ? Counterpart(light.transform) : null;
            glow = icon ? icon.GetComponent<Image>() : null;
        }

        private static Transform Counterpart(Transform source)
        {
            if (!source || !source.IsChildOf(original)) return null;
            if (source == original) return root;
            return Counterpart(source.parent).GetChild(source.GetSiblingIndex());
        }

        private static void Mirror(Button stock, Image light)
        {
            float height = Mathf.Max(original.rect.height, ((RectTransform)stock.transform).rect.height);
            Vector2 position = original.anchoredPosition + Vector2.down * (height * original.localScale.y + 4f);
            if (root.anchoredPosition != position) root.anchoredPosition = position;
            if (!root.gameObject.activeSelf) root.gameObject.SetActive(true);
            button.interactable = stock.interactable;
            if (glow && light)
            {
                if (glow.gameObject.activeSelf != light.gameObject.activeSelf)
                    glow.gameObject.SetActive(light.gameObject.activeSelf);
                glow.color = light.color;
            }
        }

        private static void Clicked()
        {
            var player = Player.m_localPlayer;
            if (!owner || !player || !button || !button.IsInteractable()) return;
            var station = player.GetCurrentCraftingStation();
            if (!station || !station.m_canRepair || !station.InUseDistance(player) || !station.CheckUsable(player, false))
            {
                Diagnostics.Event(DiagEvent.RepairAll, 0, 0, 0, 1);
                return;
            }
            try
            {
                Repair(player, station);
                refresh();
                refreshCrafting(false);
            }
            catch (Exception error)
            {
                Diagnostics.Event(DiagEvent.RepairFailure, 2);
                Plugin.Log.LogError(error);
            }
        }

        private static void Repair(Player player, CraftingStation station)
        {
            var worn = new List<Item>();
            player.GetInventory().GetWornItems(worn);
            int skipped;
            int count = RepairBatch.Apply(worn, canRepair,
                amount => player.RaiseSkill(Skills.SkillType.Crafting, amount), out skipped);
            Diagnostics.Event(DiagEvent.RepairAll, count, worn.Count, skipped, worn.Count == 0 ? 2 : count < worn.Count ? 3 : 0);
            if (count == 0) return;
            station.m_repairItemDoneEffects.Create(station.transform.position, Quaternion.identity);
            player.Message(MessageHud.MessageType.Center, "Repaired " + count + (count == 1 ? " item" : " items"));
        }

        [HarmonyPrefix, HarmonyPatch(typeof(InventoryGui), "OnDestroy")]
        private static void Destroy(InventoryGui __instance)
        {
            if (owner == __instance) Clear();
        }

        private static void Clear()
        {
            if (root) UnityEngine.Object.Destroy(root.gameObject);
            root = original = null;
            owner = null;
            button = null;
            glow = null;
            canRepair = null;
            refresh = null;
            refreshCrafting = null;
            failed = false;
        }
    }
}
