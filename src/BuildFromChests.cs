using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    [HarmonyPatch]
    internal static class BuildFromChests
    {
        private static PieceTable hammer;
        private static readonly Dictionary<string, int> available = new Dictionary<string, int>();
        private static float nextCount;
        [ThreadStatic] private static Inventory checking;

        [HarmonyPostfix, HarmonyPatch(typeof(ZNetScene), "Awake")]
        private static void Initialize(ZNetScene __instance)
        {
            available.Clear();
            nextCount = 0;
            var tool = __instance.GetPrefab("Hammer");
            hammer = tool ? tool.GetComponent<ItemDrop>().m_itemData.m_shared.m_buildPieces : null;
        }

        private static bool Building(Player player)
        {
            return Plugin.ChestBuilding && player && player == Player.m_localPlayer &&
                hammer && player.GetBuildTool() == hammer && FeatureHandshake.CompatibleWorld;
        }

        // Change material queries only inside hammer requirements and the build HUD.
        // Vanilla still checks station type, discovery, DLC, stamina and placement.
        [HarmonyPrefix, HarmonyPatch(typeof(Player), "HaveRequirements", typeof(Piece), typeof(Player.RequirementMode))]
        private static void Requirements(Player __instance, Player.RequirementMode __1, out Inventory __state)
        {
            __state = checking;
            checking = __1 != Player.RequirementMode.IsKnown && Building(__instance) ? __instance.GetInventory() : null;
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(Player), "HaveRequirements", typeof(Piece), typeof(Player.RequirementMode))]
        private static void EndRequirements(Inventory __state) { checking = __state; }

        [HarmonyPrefix, HarmonyPatch(typeof(Hud), "SetupPieceInfo")]
        private static void Preview(out Inventory __state)
        {
            __state = checking;
            Player player = Player.m_localPlayer;
            checking = Building(player) ? player.GetInventory() : null;
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(Hud), "SetupPieceInfo")]
        private static void EndPreview(Inventory __state) { checking = __state; }

        [HarmonyPostfix, HarmonyPatch(typeof(Inventory), "CountItems", typeof(string), typeof(int), typeof(bool))]
        private static void Count(Inventory __instance, string __0, int __1, bool __2, ref int __result)
        {
            if (checking == __instance && __1 == -1 && __2 && __0 != null) __result += Available(__0);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Inventory), "HaveItem", typeof(string), typeof(bool))]
        private static void Have(Inventory __instance, string __0, bool __1, ref bool __result)
        {
            if (!__result && checking == __instance && __1 && __0 != null) __result = Available(__0) > 0;
        }

        private static int Available(string name)
        {
            if (Time.unscaledTime >= nextCount)
            {
                nextCount = Time.unscaledTime + 0.3f;
                available.Clear();
                foreach (Container chest in BuildChests.Nearby(Player.m_localPlayer, false))
                    if (chest) AddContents(chest.GetInventory());
            }
            int total;
            return available.TryGetValue(name, out total) ? total : 0;
        }

        private static void AddContents(Inventory inventory)
        {
            foreach (var item in inventory.GetAllItems())
            {
                if (item.m_worldLevel < Game.m_worldLevel) continue;
                string name = item.m_shared.m_name;
                int count;
                available.TryGetValue(name, out count);
                available[name] = count + item.m_stack;
            }
        }

        // Vanilla checks the backpack just before recording build stats and
        // spawning the piece. Keep the game's own bypass and tagging rules.
        [ThreadStatic] private static BuildPayment active;
        [ThreadStatic] private static Piece.Requirement[] costs;

        [HarmonyPostfix, HarmonyPatch(typeof(Inventory), "ItemCheated", typeof(Piece.Requirement[]), typeof(int), typeof(bool))]
        private static void IncludeChestMaterials(Inventory __instance, Piece.Requirement[] __0, ref bool __result)
        {
            if (!__result && active != null && __0 == costs && Player.m_localPlayer &&
                __instance == Player.m_localPlayer.GetInventory())
                __result = active.HasCheatedMaterials();
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(Player), "TryPlacePiece")]
        private static void EndPlacement(BuildPayment __state)
        {
            if (__state == null || active != __state) return;
            BuildChests.EndIntent();
            active = null;
            costs = null;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Player), "TryPlacePiece"), HarmonyPriority(Priority.Last)]
        private static bool BeforePlace(Player __instance, Piece __0, out BuildPayment __state)
        {
            __state = null;
            if (!Building(__instance) || __instance.PlacementCostDisabled ||
                ZoneSystem.instance.GetGlobalKey(__0.FreeBuildKey())) return true;
            if (!PlanPayment(__instance, __0, out __state)) return false;
            if (__state != null)
            {
                active = __state;
                costs = __0.m_resources;
            }
            return true;
        }

        private static bool PlanPayment(Player player, Piece piece, out BuildPayment plan)
        {
            plan = null;
            var payment = new BuildPayment();
            foreach (var resource in piece.m_resources)
                if (resource.m_resItem && !resource.m_upgraderResource)
                    payment.Require(resource.m_resItem.m_itemData.m_shared.m_name, resource.GetAmount(0));

            var sources = new List<Inventory>();
            var bag = player.GetInventory();
            if (payment.Plan(bag, sources)) return true;
            var chests = BuildChests.Nearby(player, true);
            foreach (var chest in chests) sources.Add(chest.GetInventory());
            if (!payment.Plan(bag, sources)) return Reject(player, "$msg_missingrequirement");
            if (!PrepareSources(chests, player, payment, sources))
                return Reject(player, "Waiting for chest access. Try building again.");
            if (!payment.Plan(bag, sources)) return Reject(player, "$msg_missingrequirement");
            plan = payment;
            return true;
        }

        private static bool PrepareSources(List<Container> chests, Player player, BuildPayment payment, List<Inventory> sources)
        {
            bool ready = true;
            BuildChests.RegisterIntent(chests, payment);
            sources.Clear();
            foreach (Container chest in chests)
            {
                if (!payment.Uses(chest.GetInventory())) continue;
                if (BuildChests.PrepareChest(chest, player)) sources.Add(chest.GetInventory());
                else ready = false;
            }
            return ready;
        }

        private static bool Reject(Player player, string reason)
        {
            nextCount = 0;
            player.Message(MessageHud.MessageType.TopLeft, reason);
            return false;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Player), "TryPlacePiece")]
        private static void AfterPlace(bool __result, BuildPayment __state)
        {
            if (__state == null) return;
            var charges = __state.Finish(__result);
            if (charges == null) return;
            foreach (var draw in charges)
                draw.Source.RemoveItem(draw.Name, draw.Amount, -1, true);
            nextCount = 0;
        }
    }
}
