using System;
using System.IO;
using System.Collections.Generic;
using BepInEx;
using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    [HarmonyPatch]
    internal static class MapSync
    {
        private const string Join = "ValheimQoL.Map.Join";
        private const string Begin = "ValheimQoL.Map.Begin";
        private const string Area = "ValheimQoL.Map.Area";
        private const string Resolution = "ValheimQoL.Map.Resolution";
        private const string ResendArea = "ValheimQoL.Map.ResendArea";
        private const string Loaded = "ValheimQoL.Map.Loaded";
        private static bool initialPins;
        internal static bool CanImport { get { return Ready && initialPins && localPins.Count == 0; } }
        private const string Pin = "ValheimQoL.Map.Pin";

        private static readonly Dictionary<ZRpc, Subscriber> clients = new Dictionary<ZRpc, Subscriber>();
        private static readonly Dictionary<ZRpc, double> retryAfter = new Dictionary<ZRpc, double>();
        private static readonly double[] retryDelays = { 2, 5, 15 };
        private static int retryIndex;
        private static readonly Queue<KeyValuePair<string, SharedPin>> localPins =
            new Queue<KeyValuePair<string, SharedPin>>();

        private static void QueuePin(SharedPin pin, string proposal = null)
        {
            localPins.Enqueue(new KeyValuePair<string, SharedPin>(proposal, pin));
        }
        private static MapStore store;
        private static Minimap local;
        private static ZRpc upstream;
        // The avatar can disappear during respawn before the one-time reply.
        private static long joiningPlayer;
        private static double nextSave, nextPins, nextJoin, nextWarning;
        private static bool stopped, declined;
        internal static bool Ready { get; private set; }

        // Direct, non-routed RPCs bind each request to the actual connected peer.
        internal static void Register(ZNet net, ZNetPeer peer)
        {
            var rpc = peer.m_rpc;
            if (net.IsServer())
                rpc.Register<int>(Join, (sender, pixels) => Subscribe(peer, pixels));
            else
            {
                rpc.Register<int>(Begin, Accept);
                rpc.Register<ZPackage>(CartMap.Channel, ReceiveCarts);
                rpc.Register(ResendArea, sender => { if (sender == upstream && Ready) MapExploration.Resend(); });
                rpc.Register(Loaded, SnapshotLoaded);
                rpc.Register<string, ZPackage>(Resolution, Resolve);
            }
            rpc.Register<ZPackage>(Area, ReceiveArea);
            rpc.Register<ZPackage>(Pin, ReceivePin);
        }

        private static bool Supported(int pixels)
        {
            int width = (int)Math.Sqrt(Math.Max(0, pixels));
            return width >= 256 && width <= 4096 && (width & (width - 1)) == 0 && width * width == pixels;
        }

        private static string StorePath(int pixels)
        {
            var net = ZNet.instance;
            if (!net || !net.IsServer() || ZNet.GetWorldIfIsHost() == null) return null;
            string file = Path.Combine(Paths.ConfigPath, "ValheimQoL", net.GetWorldUID() + ".map");
            if (Application.isBatchMode && pixels != 2048 * 2048 &&
                !File.Exists(file) && !File.Exists(file + ".bak"))
                return null;
            return file;
        }

        private static bool Open(int pixels)
        {
            if (stopped || !Supported(pixels)) return false;
            if (store != null) return store.Area.Length * 8 == pixels;
            string file = StorePath(pixels);
            if (file == null) return false;
            try
            {
                store = new MapStore(file, pixels);
                ReportOpened(pixels);
                return true;
            }
            catch (ArgumentException error)
            {
                Warn(error);
                return false;
            }
            catch (Exception error)
            {
                Diagnostics.Event(DiagEvent.MapStopped, 1);
                stopped = true;
                Plugin.Log.LogError("Map sharing suspended to protect existing data: " + error);
                return false;
            }
        }

        private static void ReportOpened(int pixels)
        {
            Diagnostics.Event(store.Recovered ? DiagEvent.MapBackup : DiagEvent.MapOpened, pixels);
            Plugin.Log.LogInfo("Opened shared map with " + pixels + " pixels.");
            if (store.Recovered) Plugin.Log.LogWarning("Recovered shared map from backup.");
        }

        private static readonly Dictionary<ZNetPeer, int> waiting = new Dictionary<ZNetPeer, int>();

        private static bool CanSubscribe(ZNetPeer peer, out ZRpc rpc)
        {
            rpc = peer != null ? peer.m_rpc : null;
            return rpc != null && rpc.IsConnected() && peer.IsReady() &&
                FeatureHandshake.Matches(rpc) && !clients.ContainsKey(rpc);
        }

        private static bool TrySendBegin(ZRpc rpc, int pixels)
        {
            try { rpc.Invoke(Begin, pixels); return true; }
            catch (Exception e) { Warn(e); return false; }
        }

        private static void Subscribe(ZNetPeer peer, int pixels)
        {
            ZRpc rpc;
            if (!CanSubscribe(peer, out rpc)) return;
            if (receipts.Count != 0)
            {
                waiting[peer] = pixels;
                return;
            }
            if (!Open(pixels)) { TrySendBegin(rpc, 0); return; }
            if (!TrySendBegin(rpc, pixels)) return;
            clients.Add(rpc, new Subscriber(store));
            Diagnostics.Event(DiagEvent.MapConnected, clients.Count);
            Plugin.Log.LogInfo("Shared map participants connected: " + clients.Count);
            CartMap.SubscriberJoined();
        }

        private static void SnapshotLoaded(ZRpc sender)
        {
            if (sender != upstream || !Ready) return;
            initialPins = true;
            retryIndex = 0;
        }

        private static void Accept(ZRpc rpc, int pixels)
        {
            if (rpc != upstream || !local || joiningPlayer == 0) return;
            if (pixels < 0)
            {
                if (!Ready) return;
                ResetClient();
                nextJoin = Time.unscaledTimeAsDouble + retryDelays[retryIndex];
                retryIndex = Math.Min(retryIndex + 1, retryDelays.Length - 1);
                return;
            }
            if (Ready) return;
            Ready = pixels > 0 && MapExploration.PixelCount(local) == pixels;
            Diagnostics.Event(Ready ? DiagEvent.MapConnected : DiagEvent.MapUnavailable);
            if (Ready)
            {
                MapPins.BeginSession(local, ZNet.instance.GetWorldUID(), joiningPlayer);
                Plugin.Log.LogInfo("Shared map connected. Prefix private pins with !");
            }
            else
            {
                declined = true;
                Plugin.Log.LogWarning("Shared map unavailable. New pins stay local.");
            }
        }

        private static void Connect(Minimap map, ZNet net)
        {
            int pixels = MapExploration.PixelCount(map);
            long player = Player.m_localPlayer.GetPlayerID();
            if (pixels == 0 || player == 0 || !FeatureHandshake.CompatibleWorld) return;
            local = map;
            if (net.IsServer())
            {
                if (receipts.Count != 0 || !Open(pixels)) return;
                MapPins.BeginSession(map, net.GetWorldUID(), player);
                Ready = initialPins = true;
                foreach (var pin in store.Pins) QueuePin(pin);
                MapExploration.ApplyInitial(map, store.Area);
                return;
            }
            joiningPlayer = player;
            upstream = net.GetServerRPC();
            if (upstream != null) upstream.Invoke(Join, pixels);
        }

        internal static void Tick()
        {
            var net = ZNet.instance;
            if (!net || !net.enabled || stopped) return;
            try
            {
                double now = Time.unscaledTimeAsDouble;
                if (net.IsServer()) Serve(now);
                TickClient(net, now);
            }
            catch (Exception error)
            {
                stopped = true;
                Diagnostics.Event(DiagEvent.MapStopped, 2);
                ResetClient();
                Plugin.Log.LogError("Map sync stopped for this session: " + error);
            }
        }

        private static void TickClient(ZNet net, double now)
        {
            if (!Player.m_localPlayer || !Minimap.instance) return;
            if (net.IsServer() && !ZNet.IsOpenServer()) return;
            if (!Ready && !declined && now >= nextJoin)
            {
                nextJoin = now + 5.0;
                Connect(Minimap.instance, net);
            }
            if (Ready && local) UpdateLocal(now);
        }

        private static void UpdateLocal(double now)
        {
            MapPins.Reloaded(local); // Also handle a standalone ClearPins call.
            MapExploration.Tick(local);
            for (int i = 0; i < 16 && localPins.Count != 0; ++i)
            {
                var update = localPins.Dequeue();
                if (update.Key != null) MapPins.Resolve(local, update.Key, update.Value);
                if (update.Value != null) MapPins.Apply(local, update.Value);
            }
            if (now < nextPins) return;
            nextPins = now + 0.1;
            MapPins.Tick(local);
        }

        // Send UI deletions on the next frame instead of waiting for the polling interval.
        [HarmonyPostfix, HarmonyPatch(typeof(Minimap), "RemovePin", typeof(Vector3), typeof(float))]
        private static void RemovedPin(bool __result) { if (__result) nextPins = 0; }

        [HarmonyPostfix, HarmonyPatch(typeof(Minimap), "HidePinTextInput")]
        private static void NamedPin() { nextPins = 0; }

        internal static bool HasSubscribers { get { return clients.Count != 0; } }

        internal static void SendCarts(ZPackage data)
        {
            foreach (var rpc in clients.Keys)
            {
                try
                {
                    SendPayload(rpc, CartMap.Channel, data);
                    Diagnostics.Count(DiagEvent.CartSent);
                }
                catch (Exception) { Diagnostics.Count(DiagEvent.CartSendFailed); }
            }
        }

        private static void ReceiveCarts(ZRpc sender, ZPackage data)
        {
            if (!Ready || sender != upstream || !local) return;
            try
            {
                CartMap.Receive(data, Time.unscaledTimeAsDouble);
                Diagnostics.Count(DiagEvent.MapBytesReceived, data.Size());
            }
            catch (Exception e) { Diagnostics.Count(DiagEvent.CartInvalid); Warn(e); }
        }

        private static void SendPayload(ZRpc rpc, string method, ZPackage data)
        {
            rpc.Invoke(method, data);
            Diagnostics.Count(DiagEvent.MapBytesSent, data.Size());
        }

        internal static void SendArea(int offset, byte[] bits)
        {
            if (upstream != null) SendPayload(upstream, Area, MapWire.Area(offset, bits));
            else Merge(null, offset, bits);
        }

        private static void Merge(ZRpc sender, int offset, byte[] bits)
        {
            if (!store.Merge(offset, bits)) return;
            if (Ready && sender != null) MapExploration.Apply(local, offset, bits);
            if (clients.Count == 0) return;
            Broadcast(sender, Area, MapWire.Area(offset, bits), null);
        }

        private static void Broadcast(ZRpc skip, string method, ZPackage packet, string supersedeId)
        {
            List<ZRpc> failed = null;
            foreach (var pair in clients)
            {
                if (pair.Key == skip) continue;
                if (supersedeId != null) pair.Value.Supersede(supersedeId);
                try { SendPayload(pair.Key, method, packet); }
                catch (Exception e) { Warn(e); (failed ?? (failed = new List<ZRpc>())).Add(pair.Key); }
            }
            if (failed != null) foreach (var rpc in failed) clients.Remove(rpc);
        }

        private static bool Allowed(ZRpc rpc, bool area = false)
        {
            if (stopped) return false;
            if (rpc == upstream) return Ready && local;
            Subscriber client;
            if (clients.TryGetValue(rpc, out client)) return client.Allow(Time.unscaledTimeAsDouble, area);
            if (store != null && rpc != null && rpc.IsConnected() && FeatureHandshake.Matches(rpc))
                RequestRejoin(rpc);
            return false;
        }

        private static void RequestRejoin(ZRpc rpc)
        {
            double next, now = Time.unscaledTimeAsDouble;
            if (retryAfter.TryGetValue(rpc, out next) && now < next) return;
            retryAfter[rpc] = now + 2;
            TrySendBegin(rpc, -1);
        }

        private static void ReceiveArea(ZRpc rpc, ZPackage data)
        {
            if (!Allowed(rpc, true)) return;
            try
            {
                int capacity = rpc == upstream ? MapExploration.PixelCount(local) / 8 : store.Area.Length;
                int offset;
                Diagnostics.Count(DiagEvent.MapBytesReceived, data.Size());
                byte[] bits = MapWire.ReadArea(data, capacity, out offset);
                if (rpc == upstream) MapExploration.Apply(local, offset, bits);
                else Merge(rpc, offset, bits);
            }
            catch (Exception error) { Warn(error); }
        }

        internal static void SendPin(SharedPin pin)
        {
            if (upstream != null) SendPayload(upstream, Pin, MapWire.Pin(pin));
            else Edit(null, pin);
        }

        private static void ReceivePin(ZRpc rpc, ZPackage data)
        {
            if (!Allowed(rpc)) return;
            try
            {
                Diagnostics.Count(DiagEvent.MapBytesReceived, data.Size());
                var pin = MapWire.ReadPin(data);
                if (rpc == upstream) QueuePin(pin);
                else Edit(rpc, pin);
            }
            catch (Exception error) { Warn(error); }
        }

        private static void Resolve(ZRpc rpc, string proposal, ZPackage data)
        {
            if (rpc != upstream || !Ready || proposal == null || proposal.Length != 32) return;
            try { QueuePin(data.Size() == 0 ? null : MapWire.ReadPin(data), proposal); }
            catch (Exception e) { Warn(e); }
        }

        private sealed class Receipt
        {
            internal ZRpc Sender;
            internal string Id;
            internal SharedPin Result;
            internal bool Applied;
        }

        // Never tell a client to retire its saved personal pin until the server
        // has committed the change. Batch imports to avoid a disk sync per pin.
        private static readonly Queue<Receipt> receipts = new Queue<Receipt>();
        private static double nextCommit;
        private static readonly Proposals hostProposals = new Proposals();

        // A duplicate create has no record under its proposed ID. Remember that
        // decision for the connection, even after the original pin is deleted.
        private sealed class Proposals
        {
            private readonly Dictionary<string, SharedPin> declined = new Dictionary<string, SharedPin>();

            internal SharedPin Apply(MapStore map, SharedPin request, out bool applied)
            {
                applied = false;
                SharedPin prior;
                if (declined.TryGetValue(request.Id, out prior)) return prior;
                // Even at capacity, a cancellation must find an accepted create
                // whose echo was lost. New creates stay blocked until disconnect.
                bool full = declined.Count >= 8192;
                if (request.Revision == 0 && full && !request.Deleted) return null;
                var result = map.TryEdit(request, out applied);
                // Remember absent cancellations too, so late creates cannot win.
                if (!full && !applied && request.Revision == 0 && (result == null || result.Id != request.Id))
                    declined.Add(request.Id, result);
                return result;
            }

            internal void Clear() { declined.Clear(); }
        }

        private static void Edit(ZRpc sender, SharedPin request)
        {
            if (receipts.Count >= 2048) { Diagnostics.Count(DiagEvent.MapBacklog); return; } // Clients retain and retry pending edits.
            bool applied;
            var proposals = sender == null ? hostProposals : clients[sender].Proposals;
            var result = proposals.Apply(store, request, out applied);
            Diagnostics.Count(Outcome(request, result, applied));
            receipts.Enqueue(new Receipt { Sender = sender, Id = request.Id, Result = result, Applied = applied });
        }

        private static DiagEvent Outcome(SharedPin request, SharedPin result, bool applied)
        {
            if (applied) return DiagEvent.PinApplied;
            if (result != null) return result.Id == request.Id ? DiagEvent.PinConflict : DiagEvent.PinDuplicate;
            return request.Deleted ? DiagEvent.PinCancelled : DiagEvent.PinRejected;
        }

        private static void Publish(Receipt receipt)
        {
            var result = receipt.Result;
            if (!receipt.Applied)
            {
                SendResolution(receipt.Sender, receipt.Id, result);
                return;
            }
            if (Ready) QueuePin(result);
            Broadcast(null, Pin, MapWire.Pin(result), result.Id);
        }

        private static void SendResolution(ZRpc sender, string id, SharedPin result)
        {
            // A matching pin could be renamed or deleted later in the same batch.
            if (result != null && result.Id != id && !store.IsCurrent(result)) result = null;
            if (sender == null) { QueuePin(result, id); return; }
            if (!clients.ContainsKey(sender)) return;
            try { sender.Invoke(Resolution, id, result == null ? new ZPackage() : MapWire.Pin(result)); }
            catch (Exception e) { Warn(e); clients.Remove(sender); }
        }

        private static void Warn(Exception e)
        {
            Diagnostics.Count(DiagEvent.MapPacketRejected);
            double now = Time.unscaledTimeAsDouble;
            if (now < nextWarning) return;
            nextWarning = now + 10.0;
            Plugin.Log.LogWarning("Skipped shared map packet: " + e.Message);
        }

        private static void Serve(double now)
        {
            if (store == null) return;
            List<ZRpc> failed = null;
            foreach (var pair in clients)
            {
                try { pair.Value.Pump(pair.Key, store, now); }
                catch (Exception e) { Warn(e); (failed ?? (failed = new List<ZRpc>())).Add(pair.Key); }
            }
            if (failed != null) foreach (var rpc in failed) clients.Remove(rpc);
            CommitPins(now);
            if (now < nextSave || !store.Dirty || receipts.Count != 0) return;
            nextSave = now + 15.0;
            Flush();
        }

        private static void CommitPins(double now)
        {
            if (receipts.Count == 0 || now < nextCommit) return;
            Flush();
            nextCommit = now + (store.Dirty ? 5.0 : 0.5);
            if (store.Dirty) return;
            while (receipts.Count > 0) Publish(receipts.Dequeue());
            if (waiting.Count == 0) return;
            var pending = new List<KeyValuePair<ZNetPeer, int>>(waiting);
            waiting.Clear();
            foreach (var join in pending) Subscribe(join.Key, join.Value);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(ZNet), "Save")]
        private static void Flush()
        {
            if (store == null || !store.Dirty) return;
            long start = Diagnostics.StartTimer();
            try
            {
                store.Save();
                Diagnostics.Event(DiagEvent.MapSaved, receipts.Count);
            }
            catch (Exception e)
            {
                Diagnostics.Event(DiagEvent.MapSaveFailed, receipts.Count);
                Plugin.Log.LogError("Map save failed: " + e);
            }
            finally { Diagnostics.Elapsed(DiagEvent.MapSaveTiming, start); }
        }

        [HarmonyPrefix, HarmonyPatch(typeof(ZNet), "Disconnect")]
        private static void Disconnect(ZNet __instance, ZNetPeer __0)
        {
            if (!Plugin.SharedMap || (__instance && ZNet.instance && !ReferenceEquals(ZNet.instance, __instance)) || __0 == null) return;
            waiting.Remove(__0);
            if (__0.m_rpc == null) return;
            clients.Remove(__0.m_rpc);
            retryAfter.Remove(__0.m_rpc);
            if (upstream == __0.m_rpc) ResetClient();
        }

        private static void ResetClient()
        {
            CartMap.ClearPositions();
            Ready = initialPins = declined = false;
            upstream = null;
            joiningPlayer = 0;
            local = null;
            localPins.Clear();
            MapPins.Reset();
            MapExploration.Reset();
        }

        [HarmonyPrefix, HarmonyPriority(Priority.High), HarmonyPatch(typeof(ZNet), "StopAll"), HarmonyPatch(typeof(ZNet), "OnDestroy")]
        private static void OnShutdown(ZNet __instance)
        {
            if (__instance && ZNet.instance && !ReferenceEquals(ZNet.instance, __instance)) return;
            Close();
        }

        internal static void Shutdown() { Close(); }

        private static void Close()
        {
            if (!Plugin.SharedMap) return;
            Flush();
            store = null;
            waiting.Clear();
            clients.Clear();
            retryAfter.Clear();
            retryIndex = 0;
            receipts.Clear();
            hostProposals.Clear();
            nextCommit = 0;
            stopped = false;
            nextSave = nextJoin = nextPins = nextWarning = 0;
            ResetClient();
            MapPins.ClearProvisional();
        }

        private sealed class Subscriber
        {
            internal readonly Proposals Proposals = new Proposals();
            private readonly Queue<SharedPin> pins;
            private readonly HashSet<string> changed = new HashSet<string>();
            private bool notified;
            private int cursor, messages, pinMessages;
            private double next, window;

            internal Subscriber(MapStore map) { pins = new Queue<SharedPin>(map.Pins); }
            internal void Supersede(string id) { if (pins.Count != 0) changed.Add(id); }

            private bool resend;
            private double nextResend, retryAfter;

            internal bool Allow(double now, bool area)
            {
                if (now >= window) { window = now + 1.0; messages = pinMessages = 0; }
                if (++messages <= 100 && (area || ++pinMessages <= 48)) return true;
                // Pin proposals retry independently. Exploration deltas need a new snapshot.
                Diagnostics.Count(DiagEvent.MapRateLimited);
                if (area) { resend = true; retryAfter = window; }
                return false;
            }

            internal bool TakeResend(double now)
            {
                if (!resend || now < retryAfter || now < nextResend) return false;
                Diagnostics.Count(DiagEvent.MapResend);
                resend = false;
                nextResend = now + 10.0;
                return true;
            }

            private void PumpPins(ZRpc rpc)
            {
                for (int i = 0; i < 8 && pins.Count > 0; ++i)
                {
                    var pin = pins.Dequeue();
                    if (!changed.Contains(pin.Id)) SendPayload(rpc, Pin, MapWire.Pin(pin));
                }
                if (pins.Count != 0 || notified) return;
                changed.Clear();
                notified = true;
                rpc.Invoke(Loaded);
            }

            internal void Pump(ZRpc rpc, MapStore map, double now)
            {
                if (now < next) return;
                next = now + 0.05;
                if (TakeResend(now)) rpc.Invoke(ResendArea);
                PumpPins(rpc);
                if (cursor >= map.Area.Length) return;
                int start = cursor;
                cursor = Math.Min(cursor + MapWire.Block, map.Area.Length);
                while (start < cursor && map.Area[start] == 0) ++start;
                if (start == cursor) return;
                byte[] bytes = new byte[cursor - start];
                Buffer.BlockCopy(map.Area, start, bytes, 0, bytes.Length);
                SendPayload(rpc, Area, MapWire.Area(start, bytes));
            }
        }
    }
}
