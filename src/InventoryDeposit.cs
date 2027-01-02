using System;
using System.Collections.Generic;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Item = ItemDrop.ItemData;

namespace ValheimQoL
{
    internal static partial class BuildChests
    {
        static partial void RegisterDeposit(Container chest, Piece piece, ZNetView view)
        {
            view.Register(DepositNearbyRequest, sender => Grant(chest, piece, view, sender, Scope.Deposit));
        }
    }

    // Press DepositKey in the Tab inventory to stack matching backpack items into every
    // accessible chest nearby. Chests owned by other peers are requested and filled on arrival.
    [HarmonyPatch]
    internal static class InventoryDeposit
    {
        private const float Patience = 2f;
        private const float RequestInterval = 0.25f;
        private const float ScanInterval = 0.25f;
        private const float FailurePause = 5f;

        private static readonly Action<InventoryGui, Player> UpdateBag =
            Bind<Action<InventoryGui, Player>>("UpdateInventory");
        private static readonly Action<InventoryGui, bool> UpdateCrafting =
            Bind<Action<InventoryGui, bool>>("UpdateCraftingPanel");
        private static readonly Action<InventoryGui, Item, Inventory, int> SetDrag =
            Bind<Action<InventoryGui, Item, Inventory, int>>("SetupDragItem");

        private static readonly List<NearbyChest> Pending = new List<NearbyChest>();
        private static int total, moved, updated, skipped, waits, nearby;
        private static float deadline, nextRequest, nextScan, pausedUntil;

        private static T Bind<T>(string method) where T : class
        {
            return Delegate.CreateDelegate(typeof(T), AccessTools.Method(typeof(InventoryGui), method)) as T;
        }

        // IsVisible stays true for a frame after Hide. m_shownFrames is cleared immediately.
        [HarmonyPostfix, HarmonyPatch(typeof(InventoryGui), "Update")]
        private static void Tick(InventoryGui __instance, int ___m_shownFrames, bool ___m_isSplitDropping)
        {
            if (Time.unscaledTime < pausedUntil) return;
            try { Advance(__instance, Player.m_localPlayer, ___m_shownFrames > 0, ___m_isSplitDropping); }
            catch (Exception error)
            {
                // A persistent fault must not log on every frame.
                pausedUntil = Time.unscaledTime + FailurePause;
                Cancel();
                DepositHint.Hide();
                Diagnostics.Event(DiagEvent.DepositFailure, 1);
                Plugin.Log.LogError(error);
            }
        }

        [HarmonyPrefix, HarmonyPatch(typeof(InventoryGui), "Hide")]
        private static void Close()
        {
            Cancel();
            DepositHint.Hide();
            nextScan = 0f;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(InventoryGui), "OnDestroy")]
        private static void OnGuiDestroy(InventoryGui __instance)
        {
            if (InventoryGui.instance && !ReferenceEquals(InventoryGui.instance, __instance)) return;
            EndSession();
        }

        [HarmonyPrefix, HarmonyPatch(typeof(ZNet), "StopAll")]
        private static void EndSession()
        {
            Close();
            DepositHint.Destroy();
            pausedUntil = 0f;
        }

        private static void Advance(InventoryGui gui, Player player, bool open, bool splitting)
        {
            if (!open || !Available(player)) { Close(); return; }
            // Pause behind dialogs. Chests that arrive meanwhile are filled once the dialog closes.
            if (SubPanelOpen(gui, splitting) || TextEntryActive()) { DepositHint.Hide(); return; }
            if (ZInput.GetKeyDown(Plugin.DepositKey, false)) Press(gui, player);
            else if (Pending.Count > 0) Continue(gui, player);
            ShowHint(gui, player);
        }

        private static bool Available(Player player)
        {
            return Plugin.InventoryDeposit && Plugin.DepositKey != KeyCode.None && InventoryGui.IsVisible() &&
                player && !player.IsDead() && !player.InCutscene() && !player.IsTeleporting() &&
                FeatureHandshake.CompatibleWorld;
        }

        private static bool SubPanelOpen(InventoryGui gui, bool splitting)
        {
            return splitting || gui.m_splitDialog.IsActive || gui.IsSkillsPanelOpen || gui.IsTrophisPanelOpen ||
                gui.IsAchievementsPanelOpen || gui.IsTextPanelOpen;
        }

        private static bool TextEntryActive()
        {
            if (Chat.instance && Chat.instance.IsChatDialogWindowVisible()) return true;
            if (global::Console.IsVisible() || TextInput.IsVisible() || Menu.IsVisible()) return true;
            var events = EventSystem.current;
            var selected = events ? events.currentSelectedGameObject : null;
            var field = selected ? selected.GetComponent<TMP_InputField>() : null;
            return field && field.isFocused;
        }

        private static void ShowHint(InventoryGui gui, Player player)
        {
            if (Pending.Count > 0)
            {
                DepositHint.Show(gui, total - Pending.Count, total);
                return;
            }
            if (Time.unscaledTime >= nextScan)
            {
                nextScan = Time.unscaledTime + ScanInterval;
                nearby = BuildChests.NearbyInRange(player, Plugin.InventoryDepositRange).Count;
            }
            if (nearby > 0) DepositHint.Show(gui, DepositHint.Idle, nearby);
            else DepositHint.Hide();
        }

        private static void Press(InventoryGui gui, Player player)
        {
            if (Pending.Count == 0)
            {
                Begin(gui, player);
                return;
            }
            if (moved == 0) Notify(player, "Deposit cancelled");
            Cancel();
        }

        private static void Begin(InventoryGui gui, Player player)
        {
            moved = updated = skipped = waits = 0;
            var chests = BuildChests.NearbyInRange(player, Plugin.InventoryDepositRange);
            total = chests.Count;
            foreach (var target in chests)
            {
                if (target.View.IsOwner() && ChestState.Current(target.Chest, target.View.GetZDO().DataRevision))
                    Transfer(gui, player, target);
                else Pending.Add(target);
            }
            Refresh(gui, player, 0);
            if (Pending.Count == 0 || !QuickDeposit.HasDepositableItems(player)) Finish(player);
            else Await();
        }

        private static void Await()
        {
            waits = Pending.Count;
            deadline = Time.unscaledTime + Patience;
            nextRequest = 0f;
            BuildIntent.Current.Begin(Time.unscaledTime);
            foreach (var target in Pending) BuildIntent.Current.Include(target.Chest.GetInventory());
            RequestPending();
        }

        private static void RequestPending()
        {
            if (Time.unscaledTime < nextRequest) return;
            nextRequest = Time.unscaledTime + RequestInterval;
            foreach (var target in Pending)
                if (!target.View.IsOwner()) BuildChests.RequestDeposit(target.View);
        }

        private static void Continue(InventoryGui gui, Player player)
        {
            int before = moved;
            Pending.RemoveAll(target => Settle(gui, player, target));
            Refresh(gui, player, before);
            if (Pending.Count == 0 || !QuickDeposit.HasDepositableItems(player)) Finish(player);
            else if (Time.unscaledTime >= deadline)
            {
                Expire();
                Finish(player);
            }
            else RequestPending();
        }

        // True once the chest needs no further waiting, whether it was filled or lost.
        private static bool Settle(InventoryGui gui, Player player, NearbyChest target)
        {
            if (!BuildChests.CanDeposit(target, player, Plugin.InventoryDepositRange))
            {
                skipped++;
                return true;
            }
            if (!target.View.IsOwner() || !QuickDeposit.Synced(target.Chest, target.View)) return false;
            Transfer(gui, player, target);
            return true;
        }

        private static void Transfer(InventoryGui gui, Player player, NearbyChest target)
        {
            // Like vanilla Place Stacks, let go of a dragged stack before it can leave the backpack.
            SetDrag(gui, null, null, 1);
            int count = QuickDeposit.DepositNearby(player, target.Chest, target.View,
                () => BuildChests.CanDeposit(target, player, Plugin.InventoryDepositRange));
            if (count <= 0) return;
            moved += count;
            updated++;
        }

        // An open chest is in use and never a target, so the container grid cannot be stale.
        private static void Refresh(InventoryGui gui, Player player, int before)
        {
            if (moved == before) return;
            BuildChests.InvalidateMenus();
            UpdateBag(gui, player);
            UpdateCrafting(gui, false);
        }

        private static void Expire()
        {
            var view = Pending[0].View;
            skipped += Pending.Count;
            Diagnostics.Event(DiagEvent.AccessTimeout, 3, view.GetZDO().GetPrefab(),
                (int)Math.Min(60000f, (Time.unscaledTime - deadline + Patience) * 1000f), view.IsOwner() ? 2 : 1);
        }

        private static void Finish(Player player)
        {
            End();
            Notify(player, Summary());
        }

        private static void Cancel()
        {
            if (Pending.Count == 0) return;
            End();
            if (moved > 0) Notify(Player.m_localPlayer, Summary());
        }

        private static void End()
        {
            if (waits > 0) BuildChests.EndIntent();
            Pending.Clear();
            nextScan = 0f;
            Diagnostics.Event(DiagEvent.InventoryDeposit, moved, updated, skipped, waits);
        }

        private static void Notify(Player player, string text)
        {
            if (player) player.Message(MessageHud.MessageType.TopLeft, text);
        }

        private static string Summary()
        {
            if (total == 0) return "No accessible chests nearby";
            string busy = skipped > 0 ? " (" + skipped + " busy)" : "";
            if (moved == 0) return "No matching items for nearby chests" + busy;
            return "Deposited " + moved + (moved == 1 ? " item into " : " items into ") +
                DepositHint.Chests(updated) + busy;
        }
    }

    // Bottom-center prompt under the inventory root. Text changes only when its numbers do.
    internal static class DepositHint
    {
        internal const int Idle = -1;
        private const int PillSize = 32;
        private static GameObject root;
        private static TMP_Text label;
        private static Sprite pill;
        private static KeyCode shownKey;
        private static int shownDone, shownTotal;

        internal static string Chests(int count)
        {
            return count + (count == 1 ? " chest" : " chests");
        }

        internal static void Show(InventoryGui gui, int done, int total)
        {
            if (!root) Create(gui);
            if (shownKey != Plugin.DepositKey || shownDone != done || shownTotal != total)
            {
                shownKey = Plugin.DepositKey;
                shownDone = done;
                shownTotal = total;
                label.text = Describe(done, total);
                ((RectTransform)root.transform).sizeDelta = new Vector2(label.preferredWidth + PillSize, PillSize);
            }
            if (!root.activeSelf) root.SetActive(true);
        }

        internal static void Hide()
        {
            if (root && root.activeSelf) root.SetActive(false);
        }

        internal static void Destroy()
        {
            if (root) UnityEngine.Object.Destroy(root);
            root = null;
            label = null;
        }

        private static string Describe(int done, int total)
        {
            string prefix = "[<color=yellow><b>" + shownKey + "</b></color>] ";
            if (done == Idle) return prefix + "Deposit Nearby (" + Chests(total) + ")";
            return prefix + "Depositing... (" + done + "/" + total + ") \u00B7 Press " + shownKey + " to cancel";
        }

        private static void Create(InventoryGui gui)
        {
            shownKey = KeyCode.None;
            root = new GameObject("ValheimQoL.DepositHint");
            var area = root.AddComponent<RectTransform>();
            area.SetParent(gui.m_inventoryRoot, false);
            area.anchorMin = area.anchorMax = area.pivot = new Vector2(0.5f, 0f);
            area.anchoredPosition = new Vector2(0f, 24f);
            root.layer = gui.m_weight.gameObject.layer;
            var backdrop = root.AddComponent<Image>();
            backdrop.sprite = Pill();
            backdrop.type = Image.Type.Sliced;
            backdrop.color = new Color(0f, 0f, 0f, 0.6f);
            backdrop.raycastTarget = false;
            label = CloneLabel(gui.m_weight, area);
        }

        // Cloning a vanilla label keeps the game's font, material, outline and shadow.
        private static TMP_Text CloneLabel(TMP_Text source, Transform parent)
        {
            var copy = UnityEngine.Object.Instantiate(source.gameObject, parent, false);
            copy.SetActive(true);
            var text = copy.GetComponent<TMP_Text>();
            var area = text.rectTransform;
            area.anchorMin = Vector2.zero;
            area.anchorMax = Vector2.one;
            area.offsetMin = area.offsetMax = Vector2.zero;
            text.raycastTarget = false;
            text.richText = true;
            text.enableAutoSizing = false;
            text.fontSize = 18f;
            text.alignment = TextAlignmentOptions.Center;
            text.textWrappingMode = TextWrappingModes.NoWrap;
            return text;
        }

        // A white disc sliced through its center stretches into a pill of any width.
        private static Sprite Pill()
        {
            if (pill) return pill;
            const float radius = PillSize / 2f;
            var pixels = new Color32[PillSize * PillSize];
            for (int i = 0; i < pixels.Length; i++)
            {
                float x = i % PillSize + 0.5f - radius, y = i / PillSize + 0.5f - radius;
                float edge = Mathf.Clamp01(radius - Mathf.Sqrt(x * x + y * y));
                pixels[i] = new Color32(255, 255, 255, (byte)(255f * edge));
            }
            var texture = new Texture2D(PillSize, PillSize, TextureFormat.RGBA32, false);
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            pill = Sprite.Create(texture, new Rect(0, 0, PillSize, PillSize), new Vector2(0.5f, 0.5f),
                100f, 0, SpriteMeshType.FullRect, new Vector4(radius, radius, radius, radius));
            return pill;
        }
    }
}
