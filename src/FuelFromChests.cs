using System;
using HarmonyLib;
using UnityEngine;
using Item = ItemDrop.ItemData;

namespace ValheimQoL
{
    [HarmonyPatch]
    internal static class FuelFromChests
    {
        private static readonly Action<Fireplace, long> AddFuel =
            (Action<Fireplace, long>)Delegate.CreateDelegate(typeof(Action<Fireplace, long>),
                AccessTools.Method(typeof(Fireplace), "RPC_AddFuel"));
        private static Fireplace waiting;
        private static Container source;
        private static float deadline;
        private static float nextRequest;
        private static int targetHash, lastState;

        [HarmonyPostfix, HarmonyPatch(typeof(Fireplace), "Awake")]
        private static void Register(Fireplace __instance, ZNetView ___m_nview)
        {
            if (Plugin.ChestBuilding && __instance.m_canRefill && !__instance.m_infiniteFuel)
                QuickDeposit.Register(__instance, ___m_nview);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Fireplace), "Interact")]
        private static bool Interact(Fireplace __instance, Humanoid __0, bool __1, bool __2,
            ZNetView ___m_nview, float ___m_lastUseTime, ref bool __result)
        {
            var player = Player.m_localPlayer;
            if (!Plugin.ChestBuilding || !player || __0 != player || !QuickDeposit.CanDeposit()) return true;
            try { return TryInteract(__instance, ___m_nview, player, __1, __2, ___m_lastUseTime, ref __result); }
            catch (Exception error) { Failure(error); return false; }
        }

        private static bool TryInteract(Fireplace fire, ZNetView view, Player player,
            bool held, bool alternate, float lastUseTime, ref bool accepted)
        {
            if (held && (fire.m_holdRepeatInterval <= 0f ||
                Time.time - lastUseTime < fire.m_holdRepeatInterval)) return true;
            if (waiting == fire && Time.unscaledTime < deadline) return false;
            Reset();
            if (!CanFill(fire, view, player) || Toggle(fire, view, held, alternate)) return true;
            return UseStorage(fire, view, player, ref accepted);
        }

        private static bool Toggle(Fireplace fire, ZNetView view, bool held, bool alternate)
        {
            return fire.m_canTurnOff && !held && !alternate && Fuel(view) > 0f;
        }

        private static bool UseStorage(Fireplace fire, ZNetView view, Player player, ref bool accepted)
        {
            var chest = FindChest(player, fire);
            if (!chest) return true;
            bool ready = BuildChests.PrepareChest(chest, player, null);
            if (!view.HasOwner()) view.ClaimOwnership();
            if (!view.IsOwner()) view.InvokeRPC(QuickDeposit.Request);
            if (ready && view.IsOwner()) accepted = Fill(player, fire, view, chest);
            else Wait(fire, chest, view);
            return false;
        }

        private static Container FindChest(Player player, Fireplace fire)
        {
            Container stale = null;
            foreach (var chest in BuildChests.Nearby(player, false))
            {
                if (Find(chest, fire) == null) continue;
                var view = chest.GetComponent<ZNetView>();
                if (!view || !view.IsValid()) continue;
                if (ChestState.Current(chest, view.GetZDO().DataRevision)) return chest;
                stale = chest;
            }
            return stale;
        }

        private static float Fuel(ZNetView view)
        {
            return view.GetZDO().GetFloat(ZDOVars.s_fuel, 0f);
        }

        private static bool ValidTarget(Fireplace fire, ZNetView view, Player player)
        {
            if (!fire.m_canRefill || fire.m_infiniteFuel || !fire.m_fuelItem) return false;
            if (!view || !view.IsValid()) return QuickDeposit.Denied(fire, view, 5);
            return QuickDeposit.Allowed(fire, view, player);
        }

        private static bool CanFill(Fireplace fire, ZNetView view, Player player)
        {
            if (!ValidTarget(fire, view, player)) return false;
            var bag = player.GetInventory();
            if (bag == null || bag.HaveItem(fire.m_fuelItem.m_itemData.m_shared.m_name, true)) return false;
            var piece = fire.GetComponent<Piece>();
            return piece && piece.IsPlacedByPlayer() && Math.Ceiling(Fuel(view)) < fire.m_maxFuel;
        }

        private static Item Find(Container chest, Fireplace fire)
        {
            foreach (var item in chest.GetInventory().GetAllItems())
                if (item.m_dropPrefab && item.m_dropPrefab.name == fire.m_fuelItem.gameObject.name &&
                    item.m_worldLevel >= Game.m_worldLevel && item.m_stack > 0 && !item.m_equipped) return item;
            return null;
        }

        private static void Wait(Fireplace fire, Container chest, ZNetView view)
        {
            waiting = fire;
            source = chest;
            float now = Time.unscaledTime;
            deadline = now + 2f;
            nextRequest = now + 0.25f;
            var bag = chest ? chest.GetInventory() : null;
            if (bag != null)
            {
                BuildIntent.Current.Begin(now);
                BuildIntent.Current.Include(bag);
            }
            Track(view, chest.GetComponent<ZNetView>());
        }

        private static void Track(ZNetView view, ZNetView storage)
        {
            var target = Owned(view) ? storage : view;
            targetHash = target && target.IsValid() ? target.GetZDO().GetPrefab() : 0;
            lastState = Owned(target) ? 2 : 1;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(ZNet), "OnDestroy")]
        private static void OnNetDestroy(ZNet __instance)
        {
            if (__instance && ZNet.instance && !ReferenceEquals(ZNet.instance, __instance)) return;
            Reset();
        }

        private static void Reset()
        {
            if (!ReferenceEquals(waiting, null)) BuildChests.EndIntent();
            waiting = null;
            source = null;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Player), "UpdateHover")]
        private static void Retry(Player __instance)
        {
            if (ReferenceEquals(waiting, null) || __instance != Player.m_localPlayer) return;
            try { RetryPending(__instance, waiting, source); }
            catch (Exception error) { Failure(error); }
        }

        private static void RetryPending(Player player, Fireplace fire, Container chest)
        {
            if (!fire || !chest || !StillTargeting(player, fire))
            {
                Reset();
                return;
            }
            if (Time.unscaledTime >= deadline)
            {
                Reset();
                Diagnostics.Event(DiagEvent.AccessTimeout, 4, targetHash,
                    (int)Math.Min(60000f, (Time.unscaledTime - deadline + 2f) * 1000f), lastState);
                player.Message(MessageHud.MessageType.TopLeft, "Refuel timed out");
                return;
            }
            CompleteRetry(player, fire, chest);
        }

        private static void CompleteRetry(Player player, Fireplace fire, Container chest)
        {
            var view = fire.GetComponent<ZNetView>();
            var storage = chest.GetComponent<ZNetView>();
            Track(view, storage);
            if (!Owned(view) || !Owned(storage))
            {
                RequestOwnership(view, chest, storage, player);
                return;
            }
            if (!ChestState.Current(chest, storage.GetZDO().DataRevision)) return;
            Reset();
            if (!CanFill(fire, view, player)) return;
            if (BuildChests.PrepareChest(chest, player, null)) Fill(player, fire, view, chest);
            else QuickDeposit.Denied(fire, storage, chest.IsInUse() ? 3 : 4);
        }

        private static void RequestOwnership(ZNetView view, Container chest, ZNetView storage, Player player)
        {
            float now = Time.unscaledTime;
            if (now < nextRequest) return;
            nextRequest = now + 0.25f;
            if (view && view.IsValid() && !view.IsOwner())
            {
                if (!view.HasOwner()) view.ClaimOwnership();
                else view.InvokeRPC(QuickDeposit.Request);
            }
            if (storage && storage.IsValid() && !storage.IsOwner()) BuildChests.PrepareChest(chest, player, null);
        }

        private static bool StillTargeting(Player player, Fireplace fire)
        {
            var hover = player.GetHoverObject();
            return hover && hover.GetComponentInParent<Fireplace>() == fire &&
                QuickDeposit.CanDeposit() && !player.InAttack() && !player.InDodge();
        }

        private static bool Owned(ZNetView view) { return view && view.IsValid() && view.IsOwner(); }

        private static bool Fill(Player player, Fireplace fire, ZNetView view, Container chest)
        {
            var item = Find(chest, fire);
            var bag = chest.GetInventory();
            var zdo = view.GetZDO();
            float before = zdo.GetFloat(ZDOVars.s_fuel, 0f);
            bool accepted = false;
            if (item == null || !bag.RemoveItem(item, 1)) return false;
            // Run vanilla's owner handler synchronously. A full fire or lost ownership
            // must never cost the chest an item, even when an effect throws.
            try { if (Owned(view)) AddFuel(fire, zdo.GetOwner()); }
            finally
            {
                accepted = zdo.GetFloat(ZDOVars.s_fuel, 0f) > before;
                if (!accepted)
                {
                    var refund = item.Clone();
                    refund.m_stack = 1;
                    if (!bag.AddItem(refund)) throw new InvalidOperationException("Cannot restore rejected fuel");
                    Diagnostics.Count(DiagEvent.RefuelRejected);
                }
            }
            if (!accepted) return false;
            BuildChests.InvalidateMenus();
            Diagnostics.Count(DiagEvent.ChestRefuel);
            player.Message(MessageHud.MessageType.TopLeft, "Added " + item.m_shared.m_name + " from storage");
            return true;
        }

        private static void Failure(Exception error)
        {
            Reset();
            Diagnostics.Event(DiagEvent.DepositFailure, 1, 1, 0, 0);
            Plugin.Log.LogError(error);
        }
    }
}
