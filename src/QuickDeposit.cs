using System;
using HarmonyLib;
using UnityEngine;
using Item = ItemDrop.ItemData;

namespace ValheimQoL
{
    [HarmonyPatch]
    internal static class QuickDeposit
    {
        internal const string Request = "ValheimQoL.DepositAccess";
        // Use the exact view selected by vanilla Awake, including parent
        // smelter views and containers with a root override.
        private static readonly System.Reflection.FieldInfo ChestView = AccessTools.Field(typeof(Container), "m_nview");
        private static readonly System.Reflection.FieldInfo MachineView = AccessTools.Field(typeof(Smelter), "m_nview");

        // Defer Humanoid reflection until a live Player is checked so static
        // initialization does not eagerly load Character interfaces.
        private static class HiddenHand
        {
            internal static readonly System.Reflection.FieldInfo Left = AccessTools.Field(typeof(Humanoid), "m_hiddenLeftItem");
            internal static readonly System.Reflection.FieldInfo Right = AccessTools.Field(typeof(Humanoid), "m_hiddenRightItem");
        }
        private static readonly Func<Container, long, bool> CheckAccess =
            (Func<Container, long, bool>)Delegate.CreateDelegate(typeof(Func<Container, long, bool>),
                AccessTools.Method(typeof(Container), "CheckAccess"));
        private static readonly Action<Container> RefreshStorage =
            (Action<Container>)Delegate.CreateDelegate(typeof(Action<Container>),
                AccessTools.Method(typeof(Container), "CheckForChanges"));
        private const float HoverGrace = 0.30f;
        private static int consumedFrame = -1;
        private static Component pending;
        private static float until;
        private static float nextRequest;
        private static float hoverLostAt;
        private static int targetKind, pendingHash, lastState;
        private static KeyCode cachedHintKey = KeyCode.None;
        private static string cachedChestHint;
        private static string cachedInputHint;
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ZNetView, object> RegisteredViews =
            new System.Runtime.CompilerServices.ConditionalWeakTable<ZNetView, object>();
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Container, object> ValidContainers =
            new System.Runtime.CompilerServices.ConditionalWeakTable<Container, object>();
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Switch, Smelter> SwitchMachines =
            new System.Runtime.CompilerServices.ConditionalWeakTable<Switch, Smelter>();
        private static readonly object Marker = new object();

        [HarmonyPostfix, HarmonyPatch(typeof(Container), "Awake")]
        private static void Chest(Container __instance, ZNetView ___m_nview)
        {
            if (!Storage(__instance)) return;
            ValidContainers.Remove(__instance);
            ValidContainers.Add(__instance, Marker);
            Register(__instance, ___m_nview);
        }

        // Cargo shares the vehicle's network view. A child named piece_chest
        // alone does not identify an ordinary chest or an authorized vehicle.
        private static bool Storage(Container chest)
        {
            if (!chest) return false;
            var root = chest.m_rootObjectOverride;
            if (root)
            {
                switch (Utils.GetPrefabName(root.gameObject))
                {
                    case "Cart":
                    case "Sled":
                        return chest.m_wagon && chest.m_wagon.m_container == chest &&
                            chest.m_wagon.gameObject == root.gameObject;
                    case "Karve":
                    case "VikingShip":
                    case "VikingShip_Ashlands":
                        var ship = root.GetComponent<Ship>();
                        return ship && chest.GetComponentInParent<Ship>() == ship;
                    default: return false;
                }
            }
            if (BuildChests.IsChest(chest)) return true;
            switch (Utils.GetPrefabName(chest.gameObject))
            {
                case "piece_pot1": case "piece_pot2": case "piece_pot3":
                case "piece_pot1_red": case "piece_pot2_red": case "piece_pot3_red":
                case "piece_pot1_cracked": case "piece_pot2_cracked": case "piece_pot3_cracked":
                case "piece_gift1": case "piece_gift2": case "piece_gift3": return true;
                default: return false;
            }
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Smelter), "Awake")]
        private static void Machine(Smelter __instance, ZNetView ___m_nview)
        {
            if (__instance.m_addOreSwitch)
            {
                SwitchMachines.Remove(__instance.m_addOreSwitch);
                SwitchMachines.Add(__instance.m_addOreSwitch, __instance);
            }
            if (__instance.m_addWoodSwitch)
            {
                SwitchMachines.Remove(__instance.m_addWoodSwitch);
                SwitchMachines.Add(__instance.m_addWoodSwitch, __instance);
            }
            Register(__instance, ___m_nview);
        }

        internal static void Register(Component target, ZNetView view)
        {
            if (!view || !view.IsValid()) return;
            object existing;
            if (RegisteredViews.TryGetValue(view, out existing)) return;
            RegisteredViews.Add(view, target);
            view.Register(Request, sender => Grant(target, view, sender));
        }

        private static bool CanGrant(Component target, ZNetView view, long sender)
        {
            return FeatureHandshake.CompatibleWorld && target && view && view.IsValid() && view.IsOwner() && sender != 0;
        }

        private static bool ChestBusy(Component target, ZDO zdo, long sender)
        {
            var chest = target as Container;
            if (!chest) return false;
            Inventory source = chest.GetInventory();
            long owner = zdo.GetOwner();
            float now = Time.unscaledTime;
            return ChestState.IsLoading(chest) || BuildIntent.Current.Keep(source, owner, sender, now) ||
                BuildIntent.Deposit.Keep(source, owner, sender, now);
        }

        // Only transfer ownership. The requesting client must still be at
        // the same input and recheck capacity before moving any items.
        private static void Grant(Component target, ZNetView view, long sender)
        {
            if (!CanGrant(target, view, sender)) { Denied(target, view, 1); return; }
            var player = BuildChests.Requester(sender);
            if (!Allowed(target, view, player)) return;
            var zdo = view.GetZDO();
            if (ChestBusy(target, zdo, sender)) { Denied(target, view, 3); return; }
            ZDOMan.instance.ForceSendZDO(sender, zdo.m_uid);
            zdo.SetOwner(sender);
        }

        internal static bool Denied(Component target, ZNetView view, int reason)
        {
            bool valid = view && view.IsValid();
            int owner = valid && view.HasOwner() ? (view.IsOwner() ? 1 : 2) : 0;
            Diagnostics.Event(DiagEvent.AccessDenied, target is Fireplace ? 4 : 3, reason,
                valid ? view.GetZDO().GetPrefab() : 0, owner);
            return false;
        }

        internal static bool Allowed(Component target, ZNetView view, Player player)
        {
            if (!player || player.IsDead() || player.IsTeleporting() || player.GetPlayerID() == 0)
                return Denied(target, view, 1);
            if (!InRange(target, player)) return Denied(target, view, 4);
            if (!BuildChests.WardAccess(player, target.transform.position)) return Denied(target, view, 5);
            if (target is Container) return Accessible((Container)target, view, player);
            var wagon = view.GetComponent<Vagon>();
            return !wagon || !wagon.InUse() || Denied(target, view, 2);
        }

        private static bool InRange(Component target, Player player)
        {
            float limit = player.m_maxInteractDistance + 2f;
            var origin = player.transform.position;
            if (Vector3.Distance(origin, target.transform.position) <= limit) return true;
            var machine = target as Smelter;
            if (!machine) return false;
            return (machine.m_addOreSwitch && Vector3.Distance(origin, machine.m_addOreSwitch.transform.position) <= limit) ||
                (machine.m_addWoodSwitch && Vector3.Distance(origin, machine.m_addWoodSwitch.transform.position) <= limit);
        }

        private static bool VehicleAvailable(Container chest, ZNetView view)
        {
            if (chest.m_rootObjectOverride && chest.m_rootObjectOverride != view) return false;
            if (chest.m_wagon) return !chest.m_wagon.InUse();
            if (!chest.m_rootObjectOverride) return true;
            var ship = view.GetComponent<Ship>();
            return ship && (!ship.m_shipControlls || !ship.m_shipControlls.HaveValidUser());
        }

        private static bool Accessible(Container chest, ZNetView view, Player player)
        {
            if (!VehicleAvailable(chest, view) || chest.IsInUse() || view.GetZDO().GetInt(ZDOVars.s_inUse, 0) != 0)
                return Denied(chest, view, 2);
            var piece = view.GetComponent<Piece>();
            if (!piece || !piece.IsPlacedByPlayer() || chest.GetInventory() == null) return Denied(chest, view, 6);
            return CheckAccess(chest, player.GetPlayerID()) || Denied(chest, view, 5);
        }

        private static bool IsCachedStorage(Container chest)
        {
            if (!chest) return false;
            object found;
            return ValidContainers.TryGetValue(chest, out found) || Storage(chest);
        }

        private static Smelter MachineAt(Switch input)
        {
            Smelter cached;
            if (SwitchMachines.TryGetValue(input, out cached)) return cached ? cached : null;
            var machine = input.GetComponentInParent<Smelter>();
            return machine && (machine.m_addOreSwitch == input || machine.m_addWoodSwitch == input) ? machine : null;
        }

        private static Component Target(GameObject hovered)
        {
            if (!hovered) return null;
            var use = hovered.GetComponentInParent<Interactable>();
            var input = use as Switch;
            if (input && MachineAt(input)) return input;
            var cart = use as Vagon;
            var chest = cart ? cart.m_container : use as Container;
            return Storage(chest) ? chest : null;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Container), "GetHoverText")]
        private static void ChestHint(Container __instance, ref string __result)
        {
            if (Plugin.DepositKey != KeyCode.None && IsCachedStorage(__instance) && FeatureHandshake.CompatibleWorld)
                __result += CachedHint(true);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Vagon), "GetHoverText")]
        private static void CartHint(Vagon __instance, ref string __result)
        {
            ChestHint(__instance.m_container, ref __result);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Switch), "GetHoverText")]
        private static void InputHint(Switch __instance, ref string __result)
        {
            if (Plugin.DepositKey != KeyCode.None && MachineAt(__instance) && FeatureHandshake.CompatibleWorld)
                __result += CachedHint(false);
        }

        private static string CachedHint(bool chest)
        {
            if (cachedHintKey != Plugin.DepositKey)
            {
                cachedHintKey = Plugin.DepositKey;
                string prefix = "\n[<color=yellow><b>" + cachedHintKey + "</b></color>] ";
                cachedChestHint = prefix + "Stack matching items";
                cachedInputHint = prefix + "Fill input";
            }
            return chest ? cachedChestHint : cachedInputHint;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Player), "StartGuardianPower")]
        private static bool Power(Player __instance)
        {
            return __instance != Player.m_localPlayer || consumedFrame != Time.frameCount;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(ZNetScene), "OnDestroy")]
        private static void OnSceneDestroy(ZNetScene __instance)
        {
            if (__instance && ZNetScene.instance && !ReferenceEquals(ZNetScene.instance, __instance)) return;
            Reset();
        }

        private static void Reset() { pending = null; consumedFrame = -1; hoverLostAt = 0f; }

        [HarmonyPostfix, HarmonyPatch(typeof(Player), "UpdateHover")]
        private static void Hover(Player __instance)
        {
            if (Plugin.DepositKey == KeyCode.None || __instance != Player.m_localPlayer) return;
            bool pressed = ZInput.GetKeyDown(Plugin.DepositKey, false);
            if (!pressed && ReferenceEquals(pending, null)) return;
            try { Handle(__instance, pressed); }
            catch (Exception e)
            {
                pending = null;
                hoverLostAt = 0f;
                Diagnostics.Event(DiagEvent.DepositFailure, 1, targetKind, 0, 0);
                Plugin.Log.LogError(e);
            }
        }

        private static bool KeepDuringHoverLoss(Component previous)
        {
            float now = Time.unscaledTime;
            if (hoverLostAt == 0f) hoverLostAt = now + HoverGrace;
            if (now < hoverLostAt && now < until)
            {
                pending = previous;
                return true;
            }
            hoverLostAt = 0f;
            Diagnostics.Event(DiagEvent.DepositCancelled, now >= until ? 2 : 1);
            return false;
        }

        private static void KeepDuringAction(Player player, Component previous)
        {
            if (!previous) return;
            if (Time.unscaledTime >= until)
            {
                Timeout(player, 3);
                return;
            }
            pending = previous;
        }

        private static bool ConsumePendingMismatch(Component previous, Component input, bool allowed, bool pressed)
        {
            if (!previous) return false;
            if (pressed)
            {
                if (input != previous) Diagnostics.Event(DiagEvent.DepositCancelled, 3);
                return false;
            }
            if (!allowed)
            {
                hoverLostAt = 0f;
                Diagnostics.Event(DiagEvent.DepositCancelled, 3);
                return true;
            }
            if (input == previous) return false;
            KeepDuringHoverLoss(previous);
            return true;
        }

        private static Component TakePending()
        {
            var previous = pending;
            pending = null;
            if (!ReferenceEquals(previous, null) && !previous)
            {
                hoverLostAt = 0f;
                Diagnostics.Event(DiagEvent.DepositCancelled, 4);
                return null;
            }
            return previous;
        }

        private static void Handle(Player player, bool pressed)
        {
            var previous = TakePending();
            bool allowed = CanDeposit();
            var input = allowed ? Target(player.GetHoverObject()) : null;
            if (ConsumePendingMismatch(previous, input, allowed, pressed)) return;
            hoverLostAt = 0f;
            if (!input || (!pressed && input != previous)) return;
            if (pressed) consumedFrame = Time.frameCount;
            if (player.InAttack() || player.InDodge()) { KeepDuringAction(player, input == previous ? previous : null); return; }
            Deposit(player, input, pressed);
        }

        internal static bool CanDeposit()
        {
            return !InventoryGui.IsVisible() && !BuildCamera.Active && Plugin.CameraInputAllowed() &&
                FeatureHandshake.CompatibleWorld;
        }

        private static bool HasValidView(ZNetView view)
        {
            return view && view.IsValid() && view.HasOwner();
        }

        private static int StorageKind(Container chest)
        {
            return !chest ? 1 : chest.m_wagon ? 2 : chest.m_rootObjectOverride ? 3 : 0;
        }

        private static void Deposit(Player player, Component input, bool pressed)
        {
            targetKind = StorageKind(input as Container);
            Component root = input is Switch ? (Component)MachineAt((Switch)input) : input;
            var view = (ZNetView)(root is Container ? ChestView : MachineView).GetValue(root);
            if (!(HasValidView(view) ? Allowed(root, view, player) : Denied(root, view, 1)))
            {
                Diagnostics.Count(DiagEvent.DepositBlocked);
                player.Message(MessageHud.MessageType.TopLeft, "Storage unavailable");
                return;
            }
            if (!Ready(player, input, view, pressed)) return;
            long timer = Diagnostics.StartTimer();
            var chest = root as Container;
            int moved = chest ? DepositChest(player, chest, view) :
                MachineFill.Load(player.GetInventory(), (Smelter)root, (Switch)input, view);
            Report(player, root, input, view, moved);
            Diagnostics.Elapsed(DiagEvent.DepositTiming, timer);
            player.Message(MessageHud.MessageType.TopLeft, moved > 0 ? "Deposited " + moved : "No matching items or space");
        }

        private static void Report(Player player, Component root, Component input, ZNetView view, int moved)
        {
            if (!Diagnostics.Allows(DiagEvent.QuickDeposit)) return;
            int remaining = 0, reason = 0;
            var bag = player.GetInventory();
            foreach (var item in bag.GetAllItems())
            {
                int skip = root is Container ? ChestSkip(player, (Container)root, item) :
                    MachineSkip(bag, (Smelter)root, input, view, item);
                if (skip == 0) continue;
                remaining++;
                reason = Math.Max(reason, skip);
            }
            Diagnostics.Event(DiagEvent.QuickDeposit, StorageKind(root as Container), moved, remaining,
                moved == 0 && remaining == 0 ? 1 : reason);
        }

        private static int ChestSkip(Player player, Container chest, Item item)
        {
            var inventory = chest.GetInventory();
            if (!inventory.ContainsItemByName(item.m_shared.m_name)) return 0;
            if (!InPack(player.GetInventory(), item) || Protected(player, item)) return 3;
            if (item.m_cheated)
                foreach (var stack in inventory.GetAllItems())
                    if (!stack.m_cheated && stack.IsSameType(item) && stack.m_stack < stack.m_shared.m_maxStackSize) return 4;
            return 2;
        }

        private static int MachineSkip(Inventory bag, Smelter machine, Component input, ZNetView view, Item item)
        {
            bool fuel = input == machine.m_addWoodSwitch;
            if (!MachineMatch(machine, item.m_dropPrefab, fuel)) return 0;
            if (!InPack(bag, item)) return 3;
            if (!fuel && view && view.IsValid() && view.GetZDO().GetBool(ZDOVars.s_cheatedQueued, false) != item.m_cheated)
                return 4;
            return 2;
        }

        private static bool MachineMatch(Smelter machine, GameObject prefab, bool fuel)
        {
            if (!prefab) return false;
            if (fuel) return machine.m_fuelItem && machine.m_fuelItem.gameObject == prefab;
            foreach (var conversion in machine.m_conversion)
                if (conversion.m_from && conversion.m_from.gameObject == prefab) return true;
            return false;
        }

        private static void Timeout(Player player, int state)
        {
            Diagnostics.Count(DiagEvent.DepositTimeout);
            Diagnostics.Event(DiagEvent.AccessTimeout, 3, pendingHash,
                (int)Math.Min(60000f, (Time.unscaledTime - until + 2f) * 1000f), state);
            player.Message(MessageHud.MessageType.TopLeft, "Access timed out");
        }

        private static bool OwnsCurrent(Container chest, ZNetView view)
        {
            return chest && view && view.IsValid() && view.IsOwner() &&
                ChestState.Current(chest, view.GetZDO().DataRevision);
        }

        private static bool ReadyOwned(Player player, Container chest, ZNetView view)
        {
            if (!chest || ChestState.Current(chest, view.GetZDO().DataRevision)) return true;
            return Synced(chest, view) && Allowed(chest, view, player);
        }

        // Movement and ownership changes can advance the revision before
        // the next scheduled container refresh. Never re-enter a load.
        internal static bool Synced(Container chest, ZNetView view)
        {
            if (OwnsCurrent(chest, view)) return true;
            if (ChestState.IsLoading(chest)) return false;
            RefreshStorage(chest);
            return OwnsCurrent(chest, view);
        }

        private static bool Ready(Player player, Component input, ZNetView view, bool pressed)
        {
            float now = Time.unscaledTime;
            if (pressed)
            {
                until = now + 2f;
                pendingHash = view.GetZDO().GetPrefab();
                nextRequest = now;
            }
            if (now >= until)
            {
                Timeout(player, lastState);
                return false;
            }
            if (view.IsOwner())
            {
                if (ReadyOwned(player, input as Container, view)) return true;
            }
            else if (pressed || now >= nextRequest)
            {
                nextRequest = now + 0.25f;
                view.InvokeRPC(Request);
            }
            if (pressed) Diagnostics.Count(DiagEvent.DepositWaiting);
            lastState = view.IsOwner() ? 2 : 1;
            pending = input;
            return false;
        }

        // Match Valheim's native Place Stacks (Inventory.StackAll): any matching
        // unequipped item in the regular backpack, including Haldor-expanded rows
        // when Dedicated Slots is inactive, while leaving equipped gear and active
        // dedicated slots (rows 4-5) untouched.
        internal static bool InPack(Inventory bag, Item item)
        {
            if (bag == null || item == null) return false;
            int rows = SlotBags.Active(bag) ? 4 : bag.GetHeight();
            return item.m_gridPos.y >= 0 && item.m_gridPos.y < rows && item.m_stack > 0 &&
                item.m_worldLevel >= Game.m_worldLevel && !item.m_equipped;
        }

        // Protect sheathed hand items (R / swimming) and mid-equip queue items so
        // quick-depositing never leaves ghost back visuals or stale action timers.
        internal static bool Protected(Player player, Item item)
        {
            if (!player || item == null) return false;
            if (player.IsEquipActionQueued(item)) return true;
            return (HiddenHand.Left != null && ReferenceEquals(HiddenHand.Left.GetValue(player), item)) ||
                (HiddenHand.Right != null && ReferenceEquals(HiddenHand.Right.GetValue(player), item));
        }

        private static int DepositChest(Player player, Container chest, ZNetView view)
        {
            return DepositInto(player, chest, view, () => Allowed(chest, view, player), item => Protected(player, item));
        }

        // Nearby chests are beyond interaction reach, so the caller supplies the access rule.
        internal static int DepositNearby(Player player, Container chest, ZNetView view, Func<bool> allowed,
            System.Collections.Generic.Dictionary<Item, int> limits = null)
        {
            return DepositInto(player, chest, view, allowed, item => KeptNearby(player, item), limits);
        }

        // One press can reach every chest in a base. Unlike a deposit into one
        // chosen chest, which follows vanilla Place Stacks, it spares the hotbar.
        private static bool KeptNearby(Player player, Item item)
        {
            return item.m_gridPos.y == 0 || Protected(player, item);
        }

        private static int DepositInto(Player player, Container chest, ZNetView view, Func<bool> allowed,
            Predicate<Item> skip, System.Collections.Generic.Dictionary<Item, int> limits = null)
        {
            var inventory = chest.GetInventory();
            return StackFor(player.GetInventory(), inventory, () =>
                OwnsCurrent(chest, view) && inventory == chest.GetInventory() && allowed(), skip, limits);
        }

        internal static void SnapshotNearby(Player player, System.Collections.Generic.Dictionary<Item, int> target)
        {
            target.Clear();
            var bag = player.GetInventory();
            foreach (var item in bag.GetAllItems())
                if (InPack(bag, item) && !KeptNearby(player, item)) target[item] = item.m_stack;
        }

        internal static bool HasDepositableItems(Player player,
            System.Collections.Generic.Dictionary<Item, int> limits = null)
        {
            var bag = player.GetInventory();
            foreach (var item in bag.GetAllItems())
                if (InPack(bag, item) && !KeptNearby(player, item) && RemainingLimit(item, limits) > 0) return true;
            return false;
        }

        private static int RemainingLimit(Item item, System.Collections.Generic.Dictionary<Item, int> limits)
        {
            if (limits == null) return item.m_stack;
            int left;
            return limits.TryGetValue(item, out left) ? Math.Min(left, item.m_stack) : 0;
        }

        internal static int Stack(Inventory bag, Inventory chest, Func<bool> writable)
        {
            return StackFor(bag, chest, writable, null, null);
        }

        private static int StackFor(Inventory bag, Inventory chest, Func<bool> writable, Predicate<Item> skip,
            System.Collections.Generic.Dictionary<Item, int> limits)
        {
            if (bag == chest) return 0;
            int before = chest.CountItems(null, -1, true);
            foreach (var item in bag.GetAllItems().ToArray())
                if (InPack(bag, item) && (skip == null || !skip(item)) && chest.ContainsItemByName(item.m_shared.m_name))
                    MoveItem(bag, chest, item, writable, limits);
            int moved = chest.CountItems(null, -1, true) - before;
            Diagnostics.Count(DiagEvent.ChestStored, moved);
            return moved;
        }

        private static void MoveItem(Inventory bag, Inventory chest, Item item, Func<bool> writable,
            System.Collections.Generic.Dictionary<Item, int> limits)
        {
            int limit = RemainingLimit(item, limits);
            if (limit <= 0) return;
            int transferred = limit >= item.m_stack ? MoveStack(bag, chest, item, writable) :
                MoveCapped(bag, chest, item, limit, writable);
            if (limits != null && transferred > 0)
                limits[item] = Math.Max(0, limits[item] - transferred);
        }

        // Defer chest.m_onChanged until MoveItemToThis finishes removing from bag,
        // so a destination callback exception cannot leave a duplicated stack, and
        // run it in finally so a source callback exception still persists the chest.
        private static int RunMove(Inventory chest, Action move)
        {
            var onChanged = chest.m_onChanged;
            int before = chest.CountItems(null, -1, true);
            int added = 0;
            chest.m_onChanged = null;
            try
            {
                move();
                added = Math.Max(0, chest.CountItems(null, -1, true) - before);
            }
            finally
            {
                chest.m_onChanged = onChanged;
                if (onChanged != null && (added > 0 || chest.CountItems(null, -1, true) != before)) onChanged();
            }
            return added;
        }

        // Inventory callbacks can move another stack or close access between
        // transfers. Vanilla adds to the destination before debiting the bag.
        private static int MoveStack(Inventory bag, Inventory chest, Item item, Func<bool> writable)
        {
            if (chest.GetEmptySlots() > 0)
                return writable() && bag.ContainsItem(item) ? RunMove(chest, () => chest.MoveItemToThis(bag, item)) : 0;
            return FillPartialStacks(bag, chest, item, writable, item.m_stack);
        }

        private static int MoveCapped(Inventory bag, Inventory chest, Item item, int limit, Func<bool> writable)
        {
            int moved = FillPartialStacks(bag, chest, item, writable, limit);
            int rest = limit - moved;
            if (rest <= 0 || item.m_stack <= 0 || !writable() || !bag.ContainsItem(item)) return moved;
            int x, y;
            if (!FindEmptySlot(chest, out x, out y)) return moved;
            int count = Math.Min(rest, item.m_stack);
            return moved + RunMove(chest, () => chest.MoveItemToThis(bag, item, count, x, y));
        }

        private static bool FindEmptySlot(Inventory chest, out int x, out int y)
        {
            int width = chest.GetWidth(), height = chest.GetHeight();
            for (y = 0; y < height; y++)
                for (x = 0; x < width; x++)
                    if (chest.GetItemAt(x, y) == null) return true;
            x = y = -1;
            return false;
        }

        private static int FillPartialStacks(Inventory bag, Inventory chest, Item item, Func<bool> writable, int limit)
        {
            // A full grid can still absorb partial stacks. The generic move
            // attempts to place the remainder in slot (-1,-1) and logs a warning.
            int moved = 0;
            foreach (var stack in chest.GetAllItems().ToArray())
            {
                int room = stack.m_shared.m_maxStackSize - stack.m_stack;
                if (room <= 0 || !CanMerge(stack, item)) continue;
                if (!writable() || !bag.ContainsItem(item) || !chest.ContainsItem(stack)) return moved;
                int count = Math.Min(room, Math.Min(limit - moved, item.m_stack));
                moved += RunMove(chest, () => chest.MoveItemToThis(bag, item, count, stack.m_gridPos.x, stack.m_gridPos.y));
                if (moved >= limit || item.m_stack <= 0) return moved;
            }
            return moved;
        }

        private static bool CanMerge(Item stack, Item item)
        {
            // The targeted move does not propagate the source's cheat flag.
            return (!item.m_cheated || stack.m_cheated) && stack.IsSameType(item) &&
                stack.m_quality == item.m_quality && stack.m_worldLevel == item.m_worldLevel;
        }
    }
}
