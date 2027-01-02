using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    [HarmonyPatch]
    internal static partial class BuildChests
    {
        private const string CraftRequest = "ValheimQoL.RequestCraftChest";
        private const string PlantRequest = "ValheimQoL.RequestPlantChest";
        private const string FuelRequest = "ValheimQoL.RequestFuelChest";
        private const string Request = "ValheimQoL.RequestBuildChest";
        private const string DepositNearbyRequest = "ValheimQoL.DepositNearbyAccess";
        // Upper bound of InventoryDepositRange. The owner cannot see the requester's setting.
        private const float DepositLimit = 40f;
        private const float PlantRange = 20f;
        private enum Scope { Build = 1, Craft = 2, Deposit = 3, Fuel = 4, Plant = 5 }
        private static readonly HashSet<string> ChestPrefabs = new HashSet<string>
        {
            "piece_chest_wood", "piece_chest", "piece_chest_blackmetal", "piece_chest_grausten",
            "piece_chest_barrel", "piece_chest_warderobe", "piece_chest_treasure"
        };
        private static readonly List<CraftingStation> Stations =
            (List<CraftingStation>)AccessTools.Field(typeof(CraftingStation), "m_allStations").GetValue(null);
        private struct ChestEntry
        {
            internal Container Chest;
            internal Piece Piece;
        }
        private static readonly Dictionary<ZNetView, ChestEntry> Storage = new Dictionary<ZNetView, ChestEntry>();
        private static readonly HashSet<ZNetView> Open = new HashSet<ZNetView>();
        private static readonly List<Container> Cached = new List<Container>();
        private static readonly List<Container> Remote = new List<Container>();
        private static readonly List<StationRange> ScanRanges = new List<StationRange>();
        private static readonly List<NearbyChest> InRange = new List<NearbyChest>();
        private static BuildIntent Intent { get { return BuildIntent.Current; } }
        private static readonly Func<PrivateArea, bool> Enabled =
            (Func<PrivateArea, bool>)Delegate.CreateDelegate(typeof(Func<PrivateArea, bool>),
                AccessTools.Method(typeof(PrivateArea), "IsEnabled"));
        private static readonly Func<PrivateArea, long, bool> Permitted =
            (Func<PrivateArea, long, bool>)Delegate.CreateDelegate(typeof(Func<PrivateArea, long, bool>),
                AccessTools.Method(typeof(PrivateArea), "IsPermitted"));
        private static readonly List<PrivateArea> Wards =
            (List<PrivateArea>)AccessTools.Field(typeof(PrivateArea), "m_allAreas").GetValue(null);

        [HarmonyPostfix, HarmonyPatch(typeof(Container), "Awake")]
        private static void Register(Container __instance, ZNetView ___m_nview, Piece ___m_piece)
        {
            // The creator is assigned after Awake when a new piece is built.
            // Nearby deposits need every chest tracked even when all material features are off.
            if (!___m_nview || !___m_nview.IsValid() || !___m_piece ||
                !ChestPrefabs.Contains(Utils.GetPrefabName(__instance.gameObject)) ||
                __instance.m_privacy != Container.PrivacySetting.Public || Storage.ContainsKey(___m_nview)) return;
            RegisterStorage(___m_nview, __instance, ___m_piece);
        }

        private static void RegisterStorage(ZNetView view, Container chest, Piece piece)
        {
            Storage.Add(view, new ChestEntry { Chest = chest, Piece = piece });
            if (view.GetZDO().GetInt(ZDOVars.s_inUse, 0) != 0) Open.Add(view);
            InvalidateMenus();
            if (Plugin.ChestBuilding) view.Register(Request, sender => Grant(chest, piece, view, sender, Scope.Build));
            if (Plugin.ChestBuilding) view.Register(FuelRequest, sender => Grant(chest, piece, view, sender, Scope.Fuel));
            if (Plugin.ChestCrafting) view.Register(CraftRequest, sender => Grant(chest, piece, view, sender, Scope.Craft));
            if (Plugin.ChestPlanting) view.Register(PlantRequest, sender => Grant(chest, piece, view, sender, Scope.Plant));
            RegisterDeposit(chest, piece, view);
        }

        // Implemented beside the feature in InventoryDeposit.cs. Peers can disable their own
        // hotkey independently, so every owner answers regardless of local settings.
        static partial void RegisterDeposit(Container chest, Piece piece, ZNetView view);

        [HarmonyPostfix, HarmonyPatch(typeof(ZNetView), "OnDestroy")]
        private static void Forget(ZNetView __instance)
        {
            if (!Storage.Remove(__instance)) return;
            Open.Remove(__instance);
            InvalidateMenus();
        }

        internal static void InvalidateMenus()
        {
            BuildFromChests.Invalidate();
            CraftFromChests.Invalidate();
        }

        // SetInUse updates the visual immediately. Remote changes also pass
        // through this path when the replicated chest state arrives.
        [HarmonyPostfix, HarmonyPatch(typeof(Container), "UpdateUseVisual")]
        private static void UseChanged(ZNetView ___m_nview)
        {
            if (!___m_nview || !Storage.ContainsKey(___m_nview) || !___m_nview.IsValid()) return;
            bool busy = ___m_nview.GetZDO().GetInt(ZDOVars.s_inUse, 0) != 0;
            if (busy ? Open.Add(___m_nview) : Open.Remove(___m_nview)) InvalidateMenus();
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Container), "OnContainerChanged")]
        private static void ContentsChanged(ZNetView ___m_nview)
        {
            if (___m_nview && Storage.ContainsKey(___m_nview)) InvalidateMenus();
        }

        private struct StationRange
        {
            internal Vector3 Center;
            internal float Radius;
        }

        private static void AddWorkbenchRanges(Player player, List<StationRange> ranges)
        {
            if (!Plugin.ChestBuilding || !CanAccess(player)) return;
            // Peers may enumerate overlapping workbenches in different orders.
            Vector3 position = player.transform.position;
            foreach (CraftingStation station in Stations)
            {
                if (!station || station.m_name != "$piece_workbench") continue;
                float radius = station.GetStationBuildRange();
                Vector3 center = station.transform.position;
                if (Utils.DistanceXZ(position, center) < radius)
                    ranges.Add(new StationRange { Center = center, Radius = radius });
            }
        }

        private static void AddPlantRanges(Player player, List<StationRange> ranges)
        {
            if (!Plugin.ChestPlanting || !CanAccess(player)) return;
            ranges.Add(new StationRange { Center = player.transform.position, Radius = PlantRange });
        }

        private static void AddCraftRanges(Player player, CraftingStation current, List<StationRange> ranges)
        {
            if (!Plugin.ChestCrafting || !CanAccess(player)) return;
            if (player == Player.m_localPlayer)
            {
                if (current && current == player.GetCurrentCraftingStation()) AddStation(player, current, ranges);
            }
            else
            {
                // Remote players do not replicate the selected menu. Require
                // interaction distance to a real station on the owner's peer.
                foreach (var station in Stations) AddStation(player, station, ranges);
            }
        }

        private static List<StationRange> ScopeRanges(Player player, Scope scope, CraftingStation station = null)
        {
            ScanRanges.Clear();
            if (scope == Scope.Craft) AddCraftRanges(player, station, ScanRanges);
            else if (scope == Scope.Plant) AddPlantRanges(player, ScanRanges);
            else AddWorkbenchRanges(player, ScanRanges);
            return ScanRanges;
        }

        private static Scope ScopeOf(CraftingStation station, bool planting)
        {
            return !ReferenceEquals(station, null) ? Scope.Craft : planting ? Scope.Plant : Scope.Build;
        }

        private static string RequestFor(Scope scope)
        {
            if (scope == Scope.Fuel) return FuelRequest;
            return scope == Scope.Craft ? CraftRequest : scope == Scope.Plant ? PlantRequest : Request;
        }

        private static bool CanAccess(Player player)
        {
            return FeatureHandshake.CompatibleWorld && player && !player.IsDead() && !player.IsTeleporting() && player.GetPlayerID() != 0;
        }

        private static void AddStation(Player player, CraftingStation station, List<StationRange> ranges)
        {
            if (!station || !station.InUseDistance(player)) return;
            ranges.Add(new StationRange {
                Center = station.transform.position, Radius = Mathf.Max(20f, station.GetStationBuildRange())
            });
        }

        private static bool Covered(List<StationRange> ranges, Vector3 position)
        {
            foreach (var range in ranges)
                if (Utils.DistanceXZ(position, range.Center) < range.Radius) return true;
            return false;
        }

        // PrivateArea.CheckAccess always tests the local player. For an incoming RPC,
        // mirror its rule that any overlapping ward can grant the requester access.
        internal static bool WardAccess(Player player, Vector3 position)
        {
            if (Wards.Count == 0) return true;
            if (player == Player.m_localPlayer) return PrivateArea.CheckAccess(position, 0f, false, false);
            bool protectedArea = false;
            long id = player.GetPlayerID();
            foreach (PrivateArea ward in Wards)
            {
                if (!ward || Utils.DistanceXZ(position, ward.transform.position) >= ward.m_radius || !Enabled(ward)) continue;
                protectedArea = true;
                Piece piece = ward.GetComponent<Piece>();
                if ((piece && piece.GetCreator() == id) || Permitted(ward, id)) return true;
            }
            return !protectedArea;
        }

        private static int Eligibility(Container chest, Piece piece, ZNetView view, Player player, List<StationRange> ranges)
        {
            int reason = Standing(chest, piece, view);
            if (reason != 0) return reason;
            if (!Covered(ranges, chest.transform.position)) return 4;
            return AccessReason(chest, view, player);
        }

        private static int Standing(Container chest, Piece piece, ZNetView view)
        {
            if (!chest || !piece || !piece.IsPlacedByPlayer()) return 6;
            return !view || !view.IsValid() || !view.HasOwner() ? 1 : 0;
        }

        private static int DepositReason(ChestEntry entry, ZNetView view, Player player, float radius)
        {
            int reason = Standing(entry.Chest, entry.Piece, view);
            if (reason != 0) return reason;
            if (Utils.DistanceXZ(player.transform.position, entry.Chest.transform.position) > radius) return 4;
            return AccessReason(entry.Chest, view, player);
        }

        // Accessible public chests around the player, closest first. The list is reused by the next scan.
        internal static List<NearbyChest> NearbyInRange(Player player, float radius, Container exclude = null)
        {
            InRange.Clear();
            if (!CanAccess(player)) return InRange;
            Vector3 origin = player.transform.position;
            foreach (var entry in Storage)
            {
                Container chest = entry.Value.Chest;
                if (ReferenceEquals(chest, exclude) || DepositReason(entry.Value, entry.Key, player, radius) != 0) continue;
                InRange.Add(new NearbyChest {
                    Chest = chest, View = entry.Key, Distance = Utils.DistanceXZ(origin, chest.transform.position)
                });
            }
            InRange.Sort(Closest);
            return InRange;
        }

        private static int Closest(NearbyChest a, NearbyChest b)
        {
            int order = a.Distance.CompareTo(b.Distance);
            return order != 0 ? order : a.View.GetZDO().m_uid.CompareTo(b.View.GetZDO().m_uid);
        }

        internal static bool CanDeposit(NearbyChest target, Player player, float radius)
        {
            ChestEntry entry;
            return CanAccess(player) && Registered(target.Chest, target.View, out entry) &&
                DepositReason(entry, target.View, player, radius) == 0;
        }

        internal static void RequestDeposit(ZNetView view)
        {
            view.InvokeRPC(DepositNearbyRequest);
            Diagnostics.Count(DiagEvent.ChestRequest);
        }

        private static int AccessReason(Container chest, ZNetView view, Player player)
        {
            if (chest.IsInUse() || view.GetZDO().GetInt(ZDOVars.s_inUse, 0) != 0) return 2;
            if (chest.m_privacy != Container.PrivacySetting.Public) return 5;
            if (chest.GetInventory() == null) return 6;
            return WardAccess(player, chest.transform.position) ? 0 : 5;
        }

        private static bool Denied(Scope scope, ZNetView view, int reason)
        {
            bool valid = view && view.IsValid();
            int owner = valid && view.HasOwner() ? (view.IsOwner() ? 1 : 2) : 0;
            Diagnostics.Event(DiagEvent.AccessDenied, (int)scope, reason,
                valid ? view.GetZDO().GetPrefab() : 0, owner);
            return false;
        }

        internal static Container PendingSource { get; private set; }
        internal static bool SkippedStale { get; private set; }

        internal static List<Container> Nearby(Player player, bool forPlacement, CraftingStation station = null, bool planting = false)
        {
            long start = Diagnostics.StartTimer();
            SkippedStale = false;
            PendingSource = null;
            Cached.Clear();
            Remote.Clear();
            var ranges = ScopeRanges(player, ScopeOf(station, planting), station);
            if (ranges.Count > 0) Collect(player, ranges, forPlacement);
            Cached.AddRange(Remote);
            Diagnostics.Elapsed(DiagEvent.ChestScanTiming, start);
            return Cached;
        }

        private static void Collect(Player player, List<StationRange> ranges, bool forPlacement)
        {
            foreach (var entry in Storage)
            {
                var item = entry.Value;
                if (Eligibility(item.Chest, item.Piece, entry.Key, player, ranges) != 0) continue;
                // A stale chest must not prevent a different, ready chest from paying.
                if (forPlacement && !ChestState.Current(item.Chest, entry.Key.GetZDO().DataRevision))
                {
                    SkippedStale = true;
                    PendingSource = item.Chest;
                    Diagnostics.Count(DiagEvent.ChestStale);
                    continue;
                }
                (entry.Key.IsOwner() ? Cached : Remote).Add(item.Chest);
            }
        }

        // Include remote sources before sending any requests. A newly acquired
        // chest must follow the same priority rule as one we already owned.
        internal static void RegisterIntent(List<Container> chests, BuildPayment payment)
        {
            Intent.Begin(Time.unscaledTime);
            foreach (Container chest in chests)
            {
                Inventory source = chest.GetInventory();
                if (payment.Uses(source)) Intent.Include(source);
            }
        }

        [HarmonyPrefix, HarmonyPatch(typeof(ZNetScene), "OnDestroy")]
        internal static void ClearWorld(ZNetScene __instance = null)
        {
            if (__instance && ZNetScene.instance && !ReferenceEquals(ZNetScene.instance, __instance)) return;
            EndIntent();
            BuildIntent.Deposit.Clear();
            Storage.Clear();
            Open.Clear();
            Cached.Clear();
            Remote.Clear();
            ScanRanges.Clear();
            InRange.Clear();
            SkippedStale = false;
            PendingSource = null;
            BuildFromChests.ClearWorld();
            InvalidateMenus();
        }

        internal static void EndIntent() { Intent.Clear(); }

        internal static bool PrepareChest(Container chest, Player player, CraftingStation station, bool planting = false)
        {
            return PrepareSource(chest, player, ScopeOf(station, planting), station);
        }

        internal static bool PrepareFuelChest(Container chest, Player player)
        {
            return PrepareSource(chest, player, Scope.Fuel, null);
        }

        private static bool PrepareSource(Container chest, Player player, Scope scope, CraftingStation station)
        {
            if (!chest || player != Player.m_localPlayer) return false;
            ZNetView view = chest.GetComponent<ZNetView>();
            if (!CanAccess(player)) return Denied(scope, view, 1);
            var ranges = ScopeRanges(player, scope, station);
            ChestEntry entry;
            int reason = Registered(chest, view, out entry) ? Eligibility(chest, entry.Piece, view, player, ranges) : 6;
            if (reason != 0) return Denied(scope, view, reason);
            if (!view.IsOwner())
            {
                PendingSource = chest;
                view.InvokeRPC(RequestFor(scope));
                Diagnostics.Count(DiagEvent.ChestRequest);
                return false;
            }
            // Vanilla owns deserialization. Wait for its next CheckForChanges
            // instead of forcing a load of every chest on each hammer click.
            bool current = ChestState.Current(chest, view.GetZDO().DataRevision);
            if (!current)
            {
                PendingSource = chest;
                Diagnostics.Count(DiagEvent.ChestStale);
            }
            return current;
        }

        private static bool Registered(Container chest, ZNetView view, out ChestEntry entry)
        {
            entry = default(ChestEntry);
            return view && Storage.TryGetValue(view, out entry) && entry.Chest == chest;
        }

        internal static Player Requester(long sender)
        {
            foreach (Player player in Player.GetAllPlayers())
            {
                if (!player) continue;
                ZNetView avatar = player.GetComponent<ZNetView>();
                if (avatar && avatar.IsValid() && avatar.GetZDO().GetOwner() == sender) return player;
            }
            return null;
        }

        internal static bool IsChest(Container chest)
        {
            if (!chest) return false;
            string name = Utils.GetPrefabName(chest.gameObject);
            return name == "piece_chest_private" || ChestPrefabs.Contains(name);
        }

        private static int GrantReason(Container chest, Piece piece, ZNetView view, Player player, Scope scope)
        {
            if (!CanAccess(player)) return 1;
            return scope == Scope.Deposit
                ? DepositReason(new ChestEntry { Chest = chest, Piece = piece }, view, player, DepositLimit)
                : Eligibility(chest, piece, view, player, ScopeRanges(player, scope));
        }

        private static void Grant(Container chest, Piece piece, ZNetView view, long sender, Scope scope)
        {
            if (!view || !view.IsValid() || !view.IsOwner() || sender == 0)
            {
                Denied(scope, view, 1);
                return;
            }
            Player player = Requester(sender);
            int reason = GrantReason(chest, piece, view, player, scope);
            if (reason != 0)
            {
                Denied(scope, view, reason);
                Diagnostics.Count(DiagEvent.ChestDenied);
                return;
            }
            // Follow vanilla RPC_RequestOpen without opening the inventory UI.
            ZDO zdo = view.GetZDO();
            Inventory source = chest.GetInventory();
            long owner = zdo.GetOwner();
            float now = Time.unscaledTime;
            if (ChestState.IsLoading(chest) || Intent.Keep(source, owner, sender, now) ||
                BuildIntent.Deposit.Keep(source, owner, sender, now))
            {
                Diagnostics.Count(DiagEvent.ChestBusy);
                Denied(scope, view, 3);
                return;
            }
            ZDOMan.instance.ForceSendZDO(sender, zdo.m_uid);
            zdo.SetOwner(sender);
            Diagnostics.Count(DiagEvent.ChestGranted);
        }
    }

    internal struct NearbyChest
    {
        internal Container Chest;
        internal ZNetView View;
        internal float Distance;
    }

    internal static class ChestState
    {
        private const System.Reflection.BindingFlags Fields =
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        private static readonly System.Reflection.FieldInfo Loading = typeof(Container).GetField("m_loading", Fields);
        private static readonly System.Reflection.FieldInfo Revision = typeof(Container).GetField("m_lastRevision", Fields);

        internal static bool IsLoading(Container chest)
        {
            return Loading == null || (bool)Loading.GetValue(chest);
        }

        internal static bool Current(Container chest, uint revision)
        {
            // Container.Load updates m_lastRevision before decoding, and
            // OnContainerChanged suppresses saves while m_loading is true.
            return Revision != null && !IsLoading(chest) &&
                (uint)Revision.GetValue(chest) == revision;
        }
    }

    // Only the custom build RPC consults this preference. The smaller peer
    // ID wins on every contested chest, independent of request arrival order.
    internal sealed class BuildIntent
    {
        internal static readonly BuildIntent Current = new BuildIntent();
        internal static readonly BuildIntent Deposit = new BuildIntent(2f);
        private readonly HashSet<Inventory> sources = new HashSet<Inventory>();
        private readonly float duration;
        private float until;

        internal BuildIntent() : this(1.5f) { }
        private BuildIntent(float seconds) { duration = seconds; }

        internal void Begin(float now)
        {
            sources.Clear();
            until = now + duration;
        }

        internal void Include(Inventory source) { sources.Add(source); }

        internal void Remove(Inventory source) { sources.Remove(source); }

        internal void Clear()
        {
            sources.Clear();
            until = 0f;
        }

        internal bool Keep(Inventory source, long owner, long sender, float now)
        {
            return now < until && owner < sender && sources.Contains(source);
        }
    }
}
