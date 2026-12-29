using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    [HarmonyPatch]
    internal static class BuildChests
    {
        private const string Request = "ValheimQoL.RequestBuildChest";
        private static readonly HashSet<string> ChestPrefabs = new HashSet<string>
        {
            "piece_chest_wood", "piece_chest", "piece_chest_blackmetal", "piece_chest_grausten",
            "piece_chest_barrel", "piece_chest_warderobe", "piece_chest_treasure"
        };
        private static readonly List<CraftingStation> Stations =
            (List<CraftingStation>)AccessTools.Field(typeof(CraftingStation), "m_allStations").GetValue(null);
        private static readonly Dictionary<ZNetView, Container> Storage = new Dictionary<ZNetView, Container>();
        private static readonly List<Container> Cached = new List<Container>();
        private static readonly List<Container> Remote = new List<Container>();
        private static readonly BuildIntent Intent = new BuildIntent();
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
            if (!Plugin.ChestBuilding || !___m_nview || !___m_nview.IsValid() || !___m_piece ||
                !ChestPrefabs.Contains(Utils.GetPrefabName(__instance.gameObject)) ||
                __instance.m_privacy != Container.PrivacySetting.Public || Storage.ContainsKey(___m_nview)) return;
            Storage.Add(___m_nview, __instance);
            ___m_nview.Register(Request, sender => Grant(__instance, ___m_nview, sender));
        }

        [HarmonyPostfix, HarmonyPatch(typeof(ZNetView), "OnDestroy")]
        private static void Forget(ZNetView __instance)
        {
            Storage.Remove(__instance);
        }

        private struct WorkbenchRange
        {
            internal Vector3 Center;
            internal float Radius;
        }

        private static bool Allowed
        {
            get { return Plugin.ChestBuilding && FeatureHandshake.CompatibleWorld; }
        }

        private static List<WorkbenchRange> Ranges(Player player)
        {
            var ranges = new List<WorkbenchRange>();
            if (!Allowed || !player || player.IsDead() || player.IsTeleporting() || player.GetPlayerID() == 0)
                return ranges;
            // Peers may enumerate overlapping workbenches in different orders.
            Vector3 position = player.transform.position;
            foreach (CraftingStation station in Stations)
            {
                if (!station || station.m_name != "$piece_workbench") continue;
                float radius = station.GetStationBuildRange();
                Vector3 center = station.transform.position;
                if (Utils.DistanceXZ(position, center) < radius)
                    ranges.Add(new WorkbenchRange { Center = center, Radius = radius });
            }
            return ranges;
        }

        private static bool Covered(List<WorkbenchRange> ranges, Vector3 position)
        {
            foreach (var range in ranges)
                if (Utils.DistanceXZ(position, range.Center) < range.Radius) return true;
            return false;
        }

        // PrivateArea.CheckAccess always tests the local player. For an incoming RPC,
        // mirror its rule that any overlapping ward can grant the requester access.
        private static bool WardAccess(Player player, Vector3 position)
        {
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

        private static bool Available(Container chest, ZNetView view)
        {
            return view && view.HasOwner() && !chest.IsInUse() && view.GetZDO().GetInt(ZDOVars.s_inUse, 0) == 0 &&
                chest.m_privacy == Container.PrivacySetting.Public && chest.GetInventory() != null;
        }

        private static bool Eligible(Container chest, ZNetView view, Player player, List<WorkbenchRange> ranges)
        {
            if (!chest || !Covered(ranges, chest.transform.position) || !Available(chest, view)) return false;
            Piece piece = chest.GetComponent<Piece>();
            return piece && piece.IsPlacedByPlayer() && WardAccess(player, chest.transform.position);
        }

        internal static List<Container> Nearby(Player player, bool forPlacement)
        {
            long start = Diagnostics.StartTimer();
            Cached.Clear();
            Remote.Clear();
            var ranges = Ranges(player);
            if (ranges.Count > 0) Collect(player, ranges, forPlacement);
            Cached.AddRange(Remote);
            Diagnostics.Elapsed(DiagEvent.ChestScanTiming, start);
            return Cached;
        }

        private static void Collect(Player player, List<WorkbenchRange> ranges, bool forPlacement)
        {
            foreach (var entry in Storage)
            {
                if (!Eligible(entry.Value, entry.Key, player, ranges)) continue;
                // A stale chest must not prevent a different, ready chest from paying.
                if (forPlacement && !ChestState.Current(entry.Value, entry.Key.GetZDO().DataRevision))
                {
                    Diagnostics.Count(DiagEvent.ChestStale);
                    continue;
                }
                (entry.Key.IsOwner() ? Cached : Remote).Add(entry.Value);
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
        internal static void EndIntent() { Intent.Clear(); }

        internal static bool PrepareChest(Container chest, Player player)
        {
            if (!chest || player != Player.m_localPlayer) return false;
            ZNetView view = chest.GetComponent<ZNetView>();
            Container registered;
            if (!view || !Storage.TryGetValue(view, out registered) || registered != chest ||
                !Eligible(chest, view, player, Ranges(player))) return false;
            if (!view.IsOwner())
            {
                view.InvokeRPC(Request);
                Diagnostics.Count(DiagEvent.ChestRequest);
                return false;
            }
            // Vanilla owns deserialization. Wait for its next CheckForChanges
            // instead of forcing a load of every chest on each hammer click.
            bool current = ChestState.Current(chest, view.GetZDO().DataRevision);
            if (!current) Diagnostics.Count(DiagEvent.ChestStale);
            return current;
        }

        private static Player Requester(long sender)
        {
            foreach (Player player in Player.GetAllPlayers())
            {
                if (!player) continue;
                ZNetView avatar = player.GetComponent<ZNetView>();
                if (avatar && avatar.IsValid() && avatar.GetZDO().GetOwner() == sender) return player;
            }
            return null;
        }

        private static void Grant(Container chest, ZNetView view, long sender)
        {
            if (!Allowed || !view || !view.IsValid() || !view.IsOwner() || sender == 0) return;
            Player player = Requester(sender);
            if (!player || !Eligible(chest, view, player, Ranges(player)))
            {
                Diagnostics.Count(DiagEvent.ChestDenied);
                return;
            }
            // Follow vanilla RPC_RequestOpen without opening the inventory UI.
            ZDO zdo = view.GetZDO();
            if (Intent.Keep(chest.GetInventory(), zdo.GetOwner(), sender, Time.unscaledTime))
            {
                Diagnostics.Count(DiagEvent.ChestBusy);
                return;
            }
            ZDOMan.instance.ForceSendZDO(sender, zdo.m_uid);
            zdo.SetOwner(sender);
            Diagnostics.Count(DiagEvent.ChestGranted);
        }
    }

    internal static class ChestState
    {
        private const System.Reflection.BindingFlags Fields =
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
        private static readonly System.Reflection.FieldInfo Loading = typeof(Container).GetField("m_loading", Fields);
        private static readonly System.Reflection.FieldInfo Revision = typeof(Container).GetField("m_lastRevision", Fields);

        internal static bool Current(Container chest, uint revision)
        {
            // Container.Load updates m_lastRevision before decoding, and
            // OnContainerChanged suppresses saves while m_loading is true.
            return Loading != null && Revision != null && !(bool)Loading.GetValue(chest) &&
                (uint)Revision.GetValue(chest) == revision;
        }
    }

    // Only the custom build RPC consults this preference. The smaller peer
    // ID wins on every contested chest, independent of request arrival order.
    internal sealed class BuildIntent
    {
        private readonly HashSet<Inventory> sources = new HashSet<Inventory>();
        private float until;

        internal void Begin(float now)
        {
            sources.Clear();
            until = now + 1.5f;
        }

        internal void Include(Inventory source) { sources.Add(source); }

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
