using System;
using System.Collections.Generic;
using HarmonyLib;
using System.Reflection.Emit;
using UnityEngine;

namespace ValheimQoL
{
    [HarmonyPatch]
    internal static class BuildFromChests
    {
        private static PieceTable hammer, cultivator;
        private static readonly Dictionary<string, int> available = new Dictionary<string, int>();
        private static readonly List<Inventory> sources = new List<Inventory>();
        private static float nextCount;
        private static bool cachedPlanting;
        private static Container waiting;
        private static float requestedAt;
        private struct CheckState
        {
            internal bool Entered;
            internal bool Previewing;
            internal Inventory Bag;
            internal bool Planting;
        }
        [ThreadStatic] private static CheckState checking;
        internal static bool Checking { get { return checking.Bag != null || checking.Previewing; } }

        internal static void ClearWorld()
        {
            hammer = cultivator = null;
            waiting = null;
            available.Clear();
            sources.Clear();
            nextCount = 0;
            cachedPlanting = false;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(ZNetScene), "Awake")]
        private static void Initialize(ZNetScene __instance)
        {
            available.Clear();
            nextCount = 0;
            cachedPlanting = false;
            var tool = __instance.GetPrefab("Hammer");
            hammer = tool ? tool.GetComponent<ItemDrop>().m_itemData.m_shared.m_buildPieces : null;
            var plant = __instance.GetPrefab("Cultivator");
            cultivator = plant ? plant.GetComponent<ItemDrop>().m_itemData.m_shared.m_buildPieces : null;
        }

        private static bool ActiveTool(Player player, out bool planting)
        {
            planting = false;
            if (!player || player != Player.m_localPlayer || !FeatureHandshake.CompatibleWorld) return false;
            var tool = player.GetBuildTool();
            if (!tool) return false;
            if (Plugin.ChestPlanting && tool == cultivator)
            {
                planting = true;
                return true;
            }
            return Plugin.ChestBuilding && tool == hammer;
        }

        // Change material queries only inside hammer/cultivator requirements and the build HUD.
        // Vanilla still checks station type, discovery, DLC, stamina and placement.
        [HarmonyPrefix, HarmonyPatch(typeof(Player), "HaveRequirements", typeof(Piece), typeof(Player.RequirementMode))]
        private static void Requirements(Player __instance, Player.RequirementMode __1, out CheckState __state)
        {
            __state = checking;
            __state.Entered = true;
            bool planting;
            checking = __1 != Player.RequirementMode.IsKnown && ActiveTool(__instance, out planting)
                ? new CheckState { Bag = __instance.GetInventory(), Planting = planting }
                : default(CheckState);
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(Player), "HaveRequirements", typeof(Piece), typeof(Player.RequirementMode))]
        private static void EndRequirements(CheckState __state)
        {
            if (__state.Entered) checking = __state;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Hud), "SetupPieceInfo")]
        private static void Preview(out CheckState __state)
        {
            __state = checking;
            __state.Entered = true;
            Player player = Player.m_localPlayer;
            bool planting;
            checking = ActiveTool(player, out planting)
                ? new CheckState { Previewing = true, Bag = player.GetInventory(), Planting = planting }
                : new CheckState { Previewing = true };
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(Hud), "SetupPieceInfo")]
        private static void EndPreview(CheckState __state)
        {
            if (__state.Entered) checking = __state;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Inventory), "CountItems", typeof(string), typeof(int), typeof(bool))]
        private static void Count(Inventory __instance, string __0, int __1, bool __2, ref int __result)
        {
            if (checking.Bag == __instance && __1 == -1 && __2 && __0 != null) __result += Available(__0);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Inventory), "HaveItem", typeof(string), typeof(bool))]
        private static void Have(Inventory __instance, string __0, bool __1, ref bool __result)
        {
            if (!__result && checking.Bag == __instance && __1 && __0 != null) __result = Available(__0) > 0;
        }

        internal static void Invalidate() { nextCount = 0; }

        private static int Available(string name)
        {
            if (Time.unscaledTime >= nextCount || cachedPlanting != checking.Planting)
            {
                nextCount = Time.unscaledTime + 0.3f;
                cachedPlanting = checking.Planting;
                available.Clear();
                foreach (Container chest in BuildChests.Nearby(Player.m_localPlayer, false, null, cachedPlanting))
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
        [ThreadStatic] private static bool activePlanting;
        [ThreadStatic] private static Piece attempted;

        private struct PlacementState
        {
            internal bool Entered;
            internal BuildPayment Previous;
            internal bool PreviousPlanting;
            internal Piece PreviousPiece;
            internal long Start;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Inventory), "ItemCheated", typeof(Piece.Requirement[]), typeof(int), typeof(bool))]
        private static void IncludeChestMaterials(Inventory __instance, Piece.Requirement[] __0, ref bool __result)
        {
            if (!__result && active != null && __0 == active.Requirements && Player.m_localPlayer &&
                __instance == Player.m_localPlayer.GetInventory())
                __result = active.HasCheatedMaterials();
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Player), "TryPlacePiece")]
        private static void BeginPlacement(out PlacementState __state)
        {
            __state = new PlacementState
            {
                Entered = true, Previous = active, PreviousPlanting = activePlanting, PreviousPiece = attempted,
                Start = Diagnostics.StartTimer()
            };
            attempted = null;
            active = null;
            activePlanting = false;
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(Player), "TryPlacePiece")]
        private static void EndPlacement(PlacementState __state, Exception __exception)
        {
            if (!__state.Entered) return;
            bool planned = active != null;
            bool planting = activePlanting;
            if (__exception != null) Result(6, 0);
            attempted = __state.PreviousPiece;
            if (planned) BuildChests.EndIntent();
            active = __state.Previous;
            activePlanting = __state.PreviousPlanting;
            if (!planned) return;
            if (!planting) Diagnostics.Elapsed(DiagEvent.BuildTiming, __state.Start);
            if (__exception != null) Diagnostics.Event(DiagEvent.BuildFailure, 2);
        }

        // Only the valid arm jumps past all vanilla placement errors. Gate
        // that jump before the game records stats or instantiates a piece.
        [HarmonyTranspiler, HarmonyPatch(typeof(Player), "TryPlacePiece")]
        private static IEnumerable<CodeInstruction> GatePlacement(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            int index = code.FindIndex(x => x.opcode == OpCodes.Switch) + 1;
            if (index == 0 || index >= code.Count || code[index].opcode != OpCodes.Br ||
                !code.Exists(x => x.labels.Contains((Label)code[index].operand) && x.opcode == OpCodes.Ldstr && (string)x.operand == "Placed "))
                throw new InvalidOperationException("Unable to identify the valid placement branch");
            var jump = code[index];
            jump.opcode = OpCodes.Brtrue;
            code.InsertRange(index, new[] {
                new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(jump),
                new CodeInstruction(OpCodes.Ldarg_1),
                new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(BuildFromChests), "AuthorizeBuild"))
            });
            code.InsertRange(index + 4, new[] { new CodeInstruction(OpCodes.Ldc_I4_0), new CodeInstruction(OpCodes.Ret) });
            return code;
        }

        private static bool AuthorizeBuild(Player player, Piece piece)
        {
            bool planting;
            if (!ActiveTool(player, out planting) || player.PlacementCostDisabled ||
                ZoneSystem.instance.GetGlobalKey(piece.FreeBuildKey())) return true;
            try
            {
                activePlanting = planting;
                attempted = piece;
                bool allowed = PlanPayment(player, piece, planting, out active);
                if (allowed) waiting = null;
                return allowed;
            }
            catch (Exception)
            {
                Diagnostics.Event(DiagEvent.BuildFailure, 1);
                Result(6, 0);
                throw;
            }
        }

        private static bool PlanPayment(Player player, Piece piece, bool planting, out BuildPayment plan)
        {
            plan = null;
            var payment = new BuildPayment();
            foreach (var resource in piece.m_resources)
                if (resource.m_resItem && !resource.m_upgraderResource)
                    payment.Require(resource.m_resItem.m_itemData.m_shared.m_name, resource.GetAmount(0));

            sources.Clear();
            var bag = player.GetInventory();
            if (payment.Plan(bag, sources)) return true;
            var chests = BuildChests.Nearby(player, true, null, planting);
            bool planned;
            try
            {
                foreach (var chest in chests) sources.Add(chest.GetInventory());
                planned = payment.Plan(bag, sources);
            }
            finally { sources.Clear(); }
            if (!planned)
                return BuildChests.SkippedStale
                    ? Reject(player, WaitMessage(planting), DiagEvent.ChestWaiting)
                    : Reject(player, "$msg_missingrequirement", DiagEvent.BuildMissing);
            if (!PrepareSources(chests, player, payment, null, planting))
                return Reject(player, WaitMessage(planting), DiagEvent.ChestWaiting);
            payment.Requirements = piece.m_resources;
            plan = payment;
            return true;
        }

        private static string WaitMessage(bool planting)
        {
            return planting ? "Waiting for chest access. Try planting again." : "Waiting for chest access. Try building again.";
        }

        internal static bool PrepareSources(List<Container> chests, Player player, BuildPayment payment,
            CraftingStation station = null, bool planting = false)
        {
            bool ready = true;
            BuildChests.RegisterIntent(chests, payment);
            foreach (Container chest in chests)
            {
                if (!payment.Uses(chest.GetInventory())) continue;
                if (!BuildChests.PrepareChest(chest, player, station, planting)) ready = false;
            }
            return ready;
        }

        private static bool Reject(Player player, string reason, DiagEvent code)
        {
            bool deferred = code == DiagEvent.ChestWaiting;
            var target = deferred ? BuildChests.PendingSource : null;
            if (target != waiting) requestedAt = Time.unscaledTime;
            waiting = target;
            Result(deferred ? 5 : 4, 0);
            Diagnostics.Count(code);
            nextCount = 0;
            player.Message(MessageHud.MessageType.TopLeft, reason);
            return false;
        }

        // Placement is manual. Observe the outstanding request without replaying the action.
        [HarmonyPostfix, HarmonyPatch(typeof(Player), "UpdateHover")]
        private static void ObserveWait(Player __instance)
        {
            if (ReferenceEquals(waiting, null) || __instance != Player.m_localPlayer || Time.unscaledTime < requestedAt + 2f) return;
            var chest = waiting;
            waiting = null;
            if (!chest) return;
            var view = chest.GetComponent<ZNetView>();
            if (!view || !view.IsValid()) return;
            if (view.IsOwner() && ChestState.Current(chest, view.GetZDO().DataRevision)) return;
            Diagnostics.Event(DiagEvent.AccessTimeout, 1, view.GetZDO().GetPrefab(),
                (int)Math.Min(60000f, (Time.unscaledTime - requestedAt) * 1000f), view.IsOwner() ? 2 : 1);
        }

        private static void Result(int outcome, int used)
        {
            if (!ReferenceEquals(attempted, null))
                Diagnostics.Event(DiagEvent.BuildResult, (attempted.m_name ?? "").GetStableHashCode(), outcome, used, 0);
            attempted = null;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Player), "TryPlacePiece")]
        private static void AfterPlace(bool __result)
        {
            if (active == null)
            {
                Result(__result ? 1 : 3, 0);
                return;
            }
            var charges = active.Finish(__result);
            if (charges == null)
            {
                if (!__result) Diagnostics.Count(DiagEvent.BuildBlocked);
                Result(3, 0);
                return;
            }
            Debit(charges);
            int used = 0;
            for (int i = 0; i < charges.Count; i++)
                if (!HasLaterDraw(charges, i)) used++;
            Result(2, used);
            Diagnostics.Count(activePlanting ? DiagEvent.PlantPaid : DiagEvent.BuildPlaced);
        }

        private static void ApplyDraw(BuildPayment.Draw draw, bool defer, ref HashSet<Inventory> deferred)
        {
            if (defer) (deferred ?? (deferred = new HashSet<Inventory>())).Add(draw.Source);
            int before = Measure(draw);
            Remove(draw, defer);
            if (!defer && deferred != null) deferred.Remove(draw.Source);
            Diagnostics.Count(DiagEvent.ChestDebit);
            if (before < 0) return;
            int after = Measure(draw);
            if (after >= 0 && before - after != draw.Amount)
                Diagnostics.Event(DiagEvent.ChestMismatch, draw.Amount, before - after);
        }

        private static void SaveDeferredSource(Inventory source)
        {
            if (source.m_onChanged == null) return;
            try { source.m_onChanged(); }
            catch (Exception)
            {
                try { source.m_onChanged(); }
                catch (Exception error)
                {
                    Diagnostics.Event(DiagEvent.BuildFailure, 3);
                    Diagnostics.Event(DiagEvent.ChestSaveFailed, source.NrOfItems(), 0, 0, 0);
                    Plugin.Log.LogError(error);
                }
            }
        }

        private static void FlushDeferred(HashSet<Inventory> deferred)
        {
            if (deferred == null) return;
            foreach (var source in deferred) SaveDeferredSource(source);
        }

        internal static void Debit(List<BuildPayment.Draw> charges)
        {
            HashSet<Inventory> deferred = null;
            try
            {
                for (int i = 0; i < charges.Count; i++)
                    ApplyDraw(charges[i], HasLaterDraw(charges, i), ref deferred);
            }
            finally
            {
                FlushDeferred(deferred);
                BuildChests.InvalidateMenus();
            }
        }

        private static bool HasLaterDraw(List<BuildPayment.Draw> charges, int index)
        {
            var source = charges[index].Source;
            for (int i = index + 1; i < charges.Count; i++)
                if (charges[i].Source == source) return true;
            return false;
        }

        // Defer Inventory.m_onChanged (Container.Save + ZDO serialization) until
        // the final draw from each chest in a multi-material debit.
        private static void Remove(BuildPayment.Draw draw, bool deferChanged)
        {
            if (!deferChanged)
            {
                draw.Source.RemoveItem(draw.Name, draw.Amount, draw.Quality, true);
                return;
            }
            var onChanged = draw.Source.m_onChanged;
            draw.Source.m_onChanged = null;
            try { draw.Source.RemoveItem(draw.Name, draw.Amount, draw.Quality, true); }
            finally { draw.Source.m_onChanged = onChanged; }
        }

        // RemoveItem returns void. Mirror its stack filter without invoking
        // patched CountItems or changing payment if inspection is unavailable.
        private static int Measure(BuildPayment.Draw draw)
        {
            if (!Diagnostics.Allows(DiagEvent.ChestMismatch)) return -1;
            try
            {
                int total = 0;
                foreach (var item in draw.Source.GetAllItems())
                    if (item.m_shared.m_name == draw.Name && (draw.Quality < 0 || item.m_quality == draw.Quality) &&
                        item.m_worldLevel >= Game.m_worldLevel)
                        total = checked(total + item.m_stack);
                return total;
            }
            catch (Exception) { return -1; }
        }
    }
}
