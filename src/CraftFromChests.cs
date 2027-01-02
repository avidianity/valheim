using System;
using System.Collections.Generic;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    // The menu reads a short-lived index. A craft always starts from a new
    // scan, then rechecks only the chests it will actually charge.
    internal sealed class CraftStock
    {
        // Avoid boxing composite keys on the game's Mono runtime.
        private struct Key : IEquatable<Key>
        {
            private readonly string name;
            private readonly int quality;
            internal Key(string name, int quality) { this.name = name; this.quality = quality; }
            public bool Equals(Key other) { return quality == other.quality && name == other.name; }
            public override int GetHashCode() { return name.GetHashCode() ^ quality; }
        }

        private struct Amount
        {
            internal int Count;
            internal ItemDrop.ItemData Example;
        }

        private readonly Dictionary<Key, Amount> amounts =
            new Dictionary<Key, Amount>();

        internal void Clear() { amounts.Clear(); }

        internal void Add(Inventory inventory)
        {
            foreach (var item in inventory.GetAllItems())
            {
                if (item.m_quality < 0 || item.m_worldLevel < Game.m_worldLevel || item.m_stack <= 0) continue;
                Include(item, item.m_quality);
                Include(item, -1);
            }
        }

        private void Include(ItemDrop.ItemData item, int quality)
        {
            var key = new Key(item.m_shared.m_name, quality);
            Amount value;
            amounts.TryGetValue(key, out value);
            value.Count += item.m_stack;
            if (value.Example == null) value.Example = item;
            amounts[key] = value;
        }

        private Amount Find(string name, int quality)
        {
            Amount value;
            amounts.TryGetValue(new Key(name, quality), out value);
            return value;
        }

        internal int Count(string name, int quality) { return Find(name, quality).Count; }
        internal ItemDrop.ItemData Example(string name, int quality) { return Find(name, quality).Example; }
    }

    // Keep the original, cancellable timer alive only for an unpaid attempt.
    // No background worker or delayed callback can craft after the menu closes.
    internal sealed class CraftWait
    {
        private float deadline, next, resume = -1f;
        private BuildPayment expected;
        internal bool Pending { get { return deadline > 0f; } }
        internal bool Expired(float now) { return Pending && now >= deadline; }

        internal void Clear() { deadline = next = 0f; resume = -1f; expected = null; }

        internal bool Changed(BuildPayment plan) { return expected != null && plan != null && !expected.SameCost(plan); }

        internal bool Due(float now, float timer)
        {
            resume = -1f;
            if (!Pending || now >= next || now >= deadline) return true;
            resume = timer;
            return false;
        }

        internal bool Defer(float now, float timer, BuildPayment plan, bool allowEmpty = false)
        {
            if (timer < 0f || (Pending && now >= deadline)) return false;
            if (!Pending)
            {
                if (plan == null && !allowEmpty) return false;
                expected = plan;
                deadline = now + 2f;
            }
            else if (expected == null && plan != null) expected = plan;
            next = now + 0.25f;
            resume = timer;
            return true;
        }

        internal float FinishFrame(float timer)
        {
            if (timer < 0f && resume >= 0f) timer = resume;
            resume = -1f;
            return timer;
        }
    }

    [HarmonyPatch]
    internal static class CraftFromChests
    {
        private static readonly CraftStock stock = new CraftStock();
        private static readonly List<Inventory> sources = new List<Inventory>();
        private static CraftingStation cached;
        private static float expires;
        private static bool paymentView;
        private static BuildPayment active;
        private static readonly CraftWait wait = new CraftWait();
        private static object waitingAt;
        private static float requestedAt;
        private static int targetHash, lastState;
        private static Attempt current, pending;

        private struct Attempt
        {
            internal int Hash, Level, Batches;

            internal void Report(int outcome)
            {
                if (Level != 0) Diagnostics.Event(DiagEvent.CraftResult, Hash, Level, Batches, outcome);
                Level = 0;
            }
        }

        [HarmonyPrefix, HarmonyPatch(typeof(InventoryGui), "OnCraftPressed")]
        private static void NewCraft() { ResetWait(); }

        [HarmonyPrefix, HarmonyPatch(typeof(InventoryGui), "OnCraftCancelPressed")]
        private static void CancelCraft() { ResetWait(); }

        [HarmonyPrefix, HarmonyPatch(typeof(InventoryGui), "Hide")]
        private static void HideMenu() { ResetWait(); }

        private static void ResetWait()
        {
            if (wait.Pending) BuildIntent.Current.Clear();
            wait.Clear();
            waitingAt = null;
            pending = default(Attempt);
        }

        // UpdateRecipe sets the timer to -1 immediately after DoCrafting,
        // even when a prefix blocked it while ownership was in flight.
        [HarmonyPostfix, HarmonyPatch(typeof(InventoryGui), "UpdateRecipe")]
        private static void Resume(ref float ___m_craftTimer)
        {
            if (!wait.Pending) return;
            ___m_craftTimer = wait.FinishFrame(___m_craftTimer);
            if (___m_craftTimer < 0f) ResetWait();
        }

        [HarmonyPrefix, HarmonyPatch(typeof(ZNetScene), "OnDestroy")]
        private static void OnSceneDestroy(ZNetScene __instance)
        {
            if (__instance && ZNetScene.instance && !ReferenceEquals(ZNetScene.instance, __instance)) return;
            Close();
        }

        private static void Close()
        {
            ResetWait();
            cached = null;
            sources.Clear();
            Invalidate();
        }

        internal static void Invalidate()
        {
            paymentView = false;
            if (expires == 0f) return;
            expires = 0;
            stock.Clear();
        }

        private static CraftingStation Station(Player player)
        {
            if (!Plugin.ChestCrafting || !player || player != Player.m_localPlayer) return null;
            var station = player.GetCurrentCraftingStation();
            return station && station.InUseDistance(player) && FeatureHandshake.CompatibleWorld ? station : null;
        }

        private static List<Container> Scan(Player player, CraftingStation station, bool paying)
        {
            stock.Clear();
            var chests = BuildChests.Nearby(player, paying, station);
            foreach (var chest in chests) stock.Add(chest.GetInventory());
            cached = station;
            paymentView = paying;
            expires = Time.unscaledTime + 0.25f;
            return chests;
        }

        private static bool Preview(Inventory bag)
        {
            var player = Player.m_localPlayer;
            var station = Station(player);
            if (!station || player.GetInventory() != bag) return false;
            if (cached != station || Time.unscaledTime >= expires) Scan(player, station, false);
            return true;
        }

        private static int Count(Inventory bag, string name, int quality, bool world)
        {
            int carried;
            return Combined(bag, name, quality, world, out carried);
        }

        private static int Combined(Inventory bag, string name, int quality, bool world, out int carried)
        {
            carried = bag.CountItems(name, quality, world);
            return world && name != null && Preview(bag) ? carried + stock.Count(name, quality) : carried;
        }

        // Vanilla writes the localized name before counting this ingredient.
        // Cache one breakdown per visible row instead of formatting every frame.
        private sealed class Breakdown
        {
            private string label, text;
            private int bag, chests;

            internal string Format(string title, int carried, int stored)
            {
                if (text == null || title != label || carried != bag || stored != chests)
                {
                    label = title;
                    bag = carried;
                    chests = stored;
                    text = title + "\nCarried " + bag + " + nearby chests " + chests + " = " + (bag + chests);
                }
                return text;
            }
        }

        private static readonly Dictionary<UITooltip, Breakdown> tips = new Dictionary<UITooltip, Breakdown>();

        [HarmonyPrefix, HarmonyPatch(typeof(InventoryGui), "OnDestroy")]
        private static void ClearTips() { tips.Clear(); }

        private static int DisplayCount(Inventory bag, string name, int quality, bool world, Transform row)
        {
            if (BuildFromChests.Checking) return bag.CountItems(name, quality, world);
            int carried;
            int total = Combined(bag, name, quality, world, out carried);
            var player = Player.m_localPlayer;
            if (!Station(player) || player.GetInventory() != bag) return total;
            var tip = row.GetComponent<UITooltip>();
            if (!tip) return total;
            Breakdown entry;
            if (!tips.TryGetValue(tip, out entry)) tips.Add(tip, entry = new Breakdown());
            tip.m_text = entry.Format(tip.m_text, carried, total - carried);
            return total;
        }

        // Vanilla uses this item's quality to calculate the output for
        // alternative-ingredient recipes. Never add chest stacks to the bag.
        private static ItemDrop.ItemData Ingredient(Inventory bag, string name, int quality, bool prefab)
        {
            var item = bag.GetItem(name, quality, prefab);
            return item == null && name != null && !prefab && Preview(bag) ? stock.Example(name, quality) : item;
        }

        private static BuildPayment Costs(Player player, Recipe recipe, bool upgrader, int level, int batches)
        {
            var plan = new BuildPayment { Requirements = recipe.m_resources };
            if (recipe.m_requireOnlyOneIngredient)
            {
                int amount, extra;
                var item = player.GetFirstRequiredItem(player.GetInventory(), recipe, level, out amount, out extra, batches);
                if (item == null || amount <= 0) return null;
                plan.Quality = item.m_quality;
                plan.Require(item.m_shared.m_name, amount);
                return plan;
            }
            foreach (var resource in recipe.m_resources)
            {
                if (!resource.m_resItem || resource.m_upgraderResource != upgrader) continue;
                plan.Require(resource.m_resItem.m_itemData.m_shared.m_name, checked(resource.GetAmount(level) * batches));
            }
            return plan;
        }

        private struct State
        {
            internal bool Entered;
            internal BuildPayment Previous;
            internal Attempt PreviousAttempt;
            internal long Start;
        }

        private static bool RetryDue(Player player, CraftingStation station, float timer)
        {
            float now = Time.unscaledTime;
            if (wait.Expired(now)) return Timeout(player);
            if (!wait.Due(now, timer)) return false;
            if (station && ReferenceEquals(station, waitingAt) && station.CheckUsable(player, false)) return true;
            current.Report(6);
            ResetWait();
            return false;
        }

        private static bool Timeout(Player player)
        {
            if (wait.Pending)
                Diagnostics.Event(DiagEvent.AccessTimeout, 2, targetHash,
                    (int)Math.Min(60000f, (Time.unscaledTime - requestedAt) * 1000f), lastState);
            current.Report(4);
            ResetWait();
            player.Message(MessageHud.MessageType.TopLeft, "Chest access timed out. Try crafting again.");
            return false;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(InventoryGui), "DoCrafting")]
        private static bool Begin(Player __0, Recipe ___m_craftRecipe, ItemDrop.ItemData ___m_craftUpgradeItem,
            bool ___m_multiCrafting, int ___m_multiCraftAmount, float ___m_craftTimer, out State __state)
        {
            __state = new State { Entered = true, Previous = active, PreviousAttempt = current };
            current = pending;
            active = null;
            var station = Station(__0);
            if (wait.Pending && !RetryDue(__0, station, ___m_craftTimer)) return false;
            if (!station || !___m_craftRecipe || __0.NoCostCheat() || ZoneSystem.instance.GetGlobalKey(GlobalKeys.NoCraftCost))
                return true;
            __state.Start = Diagnostics.StartTimer();
            int level = ___m_craftUpgradeItem == null ? 1 : ___m_craftUpgradeItem.m_quality + 1;
            int batches = ___m_multiCrafting ? ___m_multiCraftAmount : 1;
            current = new Attempt { Level = level, Batches = batches, Hash = OutputHash(___m_craftRecipe.m_item) };
            if (batches < 1) { current.Report(3); return false; }
            var chests = Scan(__0, station, true);
            var plan = Costs(__0, ___m_craftRecipe, station.m_upgrader, level, batches);
            return Authorize(__0, station, chests, plan, ___m_craftTimer);
        }

        private static int OutputHash(ItemDrop output)
        {
            return output ? (output.m_itemData.m_shared.m_name ?? "").GetStableHashCode() : 0;
        }

        private static bool Authorize(Player player, CraftingStation station, List<Container> chests,
            BuildPayment plan, float timer)
        {
            if (wait.Changed(plan))
            {
                pending.Report(5);
                ResetWait();
                player.Message(MessageHud.MessageType.TopLeft, "Ingredients changed. Check the recipe and try again.");
                return false;
            }
            bool waiting = BuildChests.SkippedStale;
            if (PrepareCraft(player, station, chests, plan, ref waiting))
            {
                ResetWait();
                return true;
            }
            if (!waiting || (!wait.Pending && plan == null && !BuildChests.SkippedStale)) return Missing(player);
            return WaitForAccess(player, station, timer, plan, BuildChests.SkippedStale);
        }

        private static bool WaitForAccess(Player player, CraftingStation station, float timer, BuildPayment plan, bool allowEmpty)
        {
            bool first = !wait.Pending;
            if (wait.Defer(Time.unscaledTime, timer, plan, allowEmpty))
            {
                waitingAt = station;
                pending = current;
                if (first) requestedAt = Time.unscaledTime;
                var chest = BuildChests.PendingSource;
                var view = chest ? chest.GetComponent<ZNetView>() : null;
                targetHash = view && view.IsValid() ? view.GetZDO().GetPrefab() : 0;
                lastState = view && view.IsOwner() ? 2 : 1;
                if (first) Diagnostics.Count(DiagEvent.CraftWaiting);
                return false;
            }
            return Timeout(player);
        }

        private static bool PrepareCraft(Player player, CraftingStation station, List<Container> chests, BuildPayment plan,
            ref bool waiting)
        {
            if (plan == null) return false;
            var bag = player.GetInventory();
            sources.Clear();
            bool planned;
            try
            {
                foreach (var chest in chests) sources.Add(chest.GetInventory());
                planned = plan.Plan(bag, sources);
            }
            finally { sources.Clear(); }
            if (!planned) return false;
            if (!plan.UsesChests) return true;
            if (!BuildFromChests.PrepareSources(chests, player, plan, station))
            {
                waiting = true;
                return false;
            }
            active = plan;
            return true;
        }

        private static bool Missing(Player player)
        {
            current.Report(3);
            ResetWait();
            Diagnostics.Count(DiagEvent.CraftMissing);
            player.Message(MessageHud.MessageType.TopLeft, "$msg_missingrequirement");
            return false;
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(InventoryGui), "DoCrafting")]
        private static void End(State __state, Exception __exception)
        {
            if (!__state.Entered) return;
            // Includes aborted attempts and ownership retries with no debit.
            if (paymentView) Invalidate();
            if (active != null) BuildChests.EndIntent();
            active = __state.Previous;
            if (__exception != null)
            {
                current.Report(7);
                ResetWait();
                Diagnostics.Event(DiagEvent.CraftFailure);
            }
            current = __state.PreviousAttempt;
            Diagnostics.Elapsed(DiagEvent.CraftTiming, __state.Start);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Inventory), "ItemCheated", typeof(Piece.Requirement[]), typeof(int), typeof(bool))]
        private static void Provenance(Inventory __instance, Piece.Requirement[] __0, ref bool __result)
        {
            if (!__result && active != null && active.Requirements == __0 && __instance == Player.m_localPlayer.GetInventory())
                __result = active.HasCheatedMaterials();
        }

        private static void Commit()
        {
            // A payment scan excludes chests awaiting a revision. Even when
            // the backpack covered the entire cost, discard that scan before
            // vanilla rebuilds the recipe list for the next craft.
            if (paymentView) Invalidate();
            if (active == null) { current.Report(1); return; }
            var draws = active.Finish(true);
            if (draws == null) return;
            BuildFromChests.Debit(draws);
            current.Report(2);
            Diagnostics.Count(DiagEvent.CraftPaid);
        }

        // Replace exactly the two vanilla payment sites. An interrupted
        // craft or a failed inventory insertion never reaches either one.
        private static void Consume(Player player, Piece.Requirement[] costs, int level, int quality, int batches)
        {
            player.ConsumeResources(costs, level, quality, batches);
            Commit();
        }

        private static void ConsumeOne(Inventory bag, string name, int count, int quality, bool world)
        {
            bag.RemoveItem(name, count, quality, world);
            Commit();
        }

        private static int Replace(List<CodeInstruction> code, Type type, string method, Type[] args, string wrapper)
        {
            var original = AccessTools.Method(type, method, args);
            var sites = code.FindAll(c => c.Calls(original));
            if (sites.Count != 1) throw new InvalidOperationException("Review crafting call to " + method);
            sites[0].opcode = OpCodes.Call;
            sites[0].operand = AccessTools.Method(typeof(CraftFromChests), wrapper);
            return code.IndexOf(sites[0]);
        }

        [HarmonyTranspiler, HarmonyPatch(typeof(InventoryGui), "DoCrafting")]
        private static IEnumerable<CodeInstruction> Payment(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            Replace(code, typeof(Player), "ConsumeResources", null, "Consume");
            Replace(code, typeof(Inventory), "RemoveItem", new[] { typeof(string), typeof(int), typeof(int), typeof(bool) }, "ConsumeOne");
            return code;
        }

        // Limit these substitutions to vanilla crafting calls. Other users of
        // Inventory.CountItems such as trading, building and quests stay local.
        [HarmonyTranspiler, HarmonyPatch(typeof(Player), "HaveRequirementItems")]
        private static IEnumerable<CodeInstruction> Counts(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            Replace(code, typeof(Inventory), "CountItems", null, "Count");
            return code;
        }

        [HarmonyTranspiler, HarmonyPatch(typeof(InventoryGui), "SetupRequirement")]
        private static IEnumerable<CodeInstruction> Display(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            int index = Replace(code, typeof(Inventory), "CountItems", null, "DisplayCount");
            code.Insert(index, new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(code[index]));
            return code;
        }

        [HarmonyTranspiler, HarmonyPatch(typeof(Player), "GetFirstRequiredItem")]
        private static IEnumerable<CodeInstruction> Choice(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(Counts(instructions));
            Replace(code, typeof(Inventory), "GetItem", new[] { typeof(string), typeof(int), typeof(bool) }, "Ingredient");
            return code;
        }
    }
}
