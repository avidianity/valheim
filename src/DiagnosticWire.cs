using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    [HarmonyPatch]
    internal static class DiagnosticWire
    {
        private const string Offer = "ValheimQoL.Diagnostics.Offer";
        private const string Upload = "ValheimQoL.Diagnostics.Upload";
        private const int Version = 2, Batch = 32, Capacity = 256, RecordBytes = 32;
        private const int MaxSendFailures = 3, MaxAgeMs = 3600000;
        private const int PacketsPerSecond = 4, RecordsPerMinute = 1024;
        private static readonly List<DiagRecord> pending = new List<DiagRecord>(Capacity);
        private static readonly Dictionary<ZRpc, Client> clients = new Dictionary<ZRpc, Client>();
        private static ZNet session;
        private static ZNetPeer server;
        private static int role, serial, dropped, sendSeq, sendFailures;
        private static double nextSend, earliestSend;
        private static bool expedite;

        private sealed class Client
        {
            internal ZNetPeer Peer;
            internal int Number;
            private double end, minuteEnd;
            private int packets, minuteRecords;
            private bool minuteWarned;

            internal bool Allow(double now)
            {
                if (now >= end) { end = now + 1d; packets = 0; }
                if (packets > PacketsPerSecond) return false;
                if (++packets <= PacketsPerSecond) return true;
                // Report flooding only once per peer per window.
                Diagnostics.Event(DiagEvent.PacketRejected, Number, 2);
                return false;
            }

            internal bool AllowRecords(double now, int count)
            {
                if (now >= minuteEnd) { minuteEnd = now + 60d; minuteRecords = 0; minuteWarned = false; }
                if (minuteRecords + count <= RecordsPerMinute) { minuteRecords += count; return true; }
                if (!minuteWarned) { minuteWarned = true; Diagnostics.Event(DiagEvent.PacketRejected, Number, 2); }
                return false;
            }
        }

        [HarmonyPostfix, HarmonyPatch(typeof(ZNet), "Awake")]
        private static void StartSession(ZNet __instance)
        {
            if (!Diagnostics.Enabled) return;
            Clear();
            Diagnostics.ResetMetrics();
            session = __instance;
            role = session.IsServer() ? (ZNet.IsOpenServer() ? 1 : 0) : 2;
            Performance.Begin();
            Diagnostics.Event(DiagEvent.SessionStart, role, Diagnostics.Features);
        }

        internal static void Register(ZNet net, ZNetPeer peer)
        {
            if (!Diagnostics.Enabled || net != session) return;
            try
            {
                if (net.IsServer())
                {
                    clients[peer.m_rpc] = new Client { Peer = peer };
                    if (Diagnostics.Central) peer.m_rpc.Register<ZPackage>(Upload, Receive);
                }
                else peer.m_rpc.Register<int>(Offer, Accept);
            }
            catch (Exception) { Diagnostics.Event(DiagEvent.DiagnosticConnectionFailure, 1); }
        }

        private static bool Active(ZNetPeer peer)
        {
            return session && session == ZNet.instance && peer.IsReady() && peer.m_rpc.IsConnected()
                && FeatureHandshake.Matches(peer.m_rpc) && session.GetPeers().Contains(peer);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(ZNet), "RPC_PeerInfo")]
        private static void Joined(ZNet __instance, ZRpc __0)
        {
            Client client;
            if (__instance != session || __0 == null || !clients.TryGetValue(__0, out client) || client.Number != 0) return;
            try
            {
                if (!Active(client.Peer)) return;
                client.Number = ++serial;
                Diagnostics.Event(DiagEvent.PeerJoined, client.Number);
                // Ordered behind vanilla PeerInfo, so the receiver can check its server RPC.
                if (Diagnostics.Central) __0.Invoke(Offer, Version);
            }
            catch (Exception) { Diagnostics.Event(DiagEvent.DiagnosticConnectionFailure, 2); }
        }

        private static bool AwaitingOffer(int version)
        {
            return version == Version && Diagnostics.Central && role == 2 && server == null && session;
        }

        private static void Accept(ZRpc sender, int version)
        {
            if (!AwaitingOffer(version)) return;
            try
            {
                var peer = session.GetServerPeer();
                if (peer == null || peer.m_rpc != sender || !Active(peer)) return;
                // Save metrics accumulated in menus, solo or during negotiation on this
                // machine. Without a server set, nothing here can be forwarded.
                Diagnostics.FlushMetrics();
                Diagnostics.ResetMetrics();
                Performance.Begin();
                server = peer;
                if (Diagnostics.Allows(DiagEvent.SessionStart))
                    Enqueue(new DiagRecord(DiagEvent.SessionStart, role, Diagnostics.Features, 0, 0, 1));
                if (Diagnostics.Allows(DiagEvent.ConfigSnapshot))
                    Enqueue(Diagnostics.ConfigSnapshotRecord());
            }
            catch (Exception)
            {
                server = null;
                pending.Clear();
                Diagnostics.Event(DiagEvent.DiagnosticConnectionFailure, 3);
            }
        }

        private static readonly bool[] ShareableCodes = BuildShareable();

        private static bool[] BuildShareable()
        {
            var values = (DiagEvent[])Enum.GetValues(typeof(DiagEvent));
            int max = 0;
            foreach (var v in values) if ((int)v > max) max = (int)v;
            var map = new bool[max + 1];
            foreach (var v in values)
            {
                if ((int)v <= 0) continue;
                switch (v)
                {
                    case DiagEvent.UploadSent:
                    case DiagEvent.UploadReceived:
                    case DiagEvent.UploadDropped:
                    case DiagEvent.PacketRejected:
                    case DiagEvent.PeerJoined:
                    case DiagEvent.PeerLeft:
                    case DiagEvent.DiagnosticConnectionFailure:
                    case DiagEvent.WriterEviction:
                    case DiagEvent.WriterDrainTimeout:
                        continue;
                    default:
                        map[(int)v] = true;
                        break;
                }
            }
            return map;
        }

        private static bool Shareable(DiagEvent code)
        {
            int id = (int)code;
            return (uint)id < (uint)ShareableCodes.Length && ShareableCodes[id];
        }

        internal static void Enqueue(DiagRecord record)
        {
            if (server == null || !Diagnostics.Central || !Shareable(record.Code)) return;
            if (pending.Count == Capacity) EvictOne();
            record.Seq = ++sendSeq;
            pending.Add(record);
            if (record.Level == 1 || pending.Count >= Batch) expedite = true;
        }

        // Keep errors and warnings while any less severe record remains.
        private static void EvictOne()
        {
            int oldest = pending.FindIndex(r => r.Level >= 3);
            pending.RemoveAt(Math.Max(0, oldest));
            ++dropped;
        }

        internal static void Tick(double now)
        {
            if (server == null || now < earliestSend || (!expedite && now < nextSend)) return;
            nextSend = now + Math.Max(1, Diagnostics.UploadSeconds);
            if (pending.Count == 0) return;
            earliestSend = now + 1.2d;
            Send(false);
            expedite = pending.Count != 0;
        }

        private static void Send(bool closing)
        {
            try
            {
                if (!Diagnostics.Central || !Active(server) || session.GetServerPeer() != server)
                {
                    server = null;
                    return;
                }
                SendBatch(closing);
                sendFailures = 0;
            }
            catch (Exception)
            {
                // Unsent records stay queued for the next attempt.
                if (++sendFailures >= MaxSendFailures || closing) server = null;
            }
            finally
            {
                if (server == null) { dropped += pending.Count; pending.Clear(); }
                if (dropped != 0) Diagnostics.Event(DiagEvent.UploadDropped, dropped);
                dropped = 0;
            }
        }

        private static int CountLimit(DiagEvent code)
        {
            return code == DiagEvent.MapBytesSent || code == DiagEvent.MapBytesReceived ? int.MaxValue : 1000000;
        }

        private static void SendBatch(bool closing)
        {
            // Keep the most recent events, including SessionEnd, on a final upload.
            // Require >2.5s idle since the last send before bursting 2 shutdown packets
            // so network jitter cannot collide with the server's packet limit.
            int limit = closing && (earliestSend == 0d || Time.unscaledTimeAsDouble >= earliestSend + 1.3d)
                ? Batch * 2 : Batch;
            if (closing && pending.Count > limit)
            {
                dropped += pending.Count - limit;
                pending.RemoveRange(0, pending.Count - limit);
            }
            int batches = closing ? (pending.Count + Batch - 1) / Batch : 1;
            for (int b = 0; b < batches && pending.Count > 0; ++b) SendOne();
        }

        private static int ComputeAgeMs(long utcTicks, long nowTicks)
        {
            return (int)Math.Min(MaxAgeMs, Math.Max(0L, (nowTicks - utcTicks) / TimeSpan.TicksPerMillisecond));
        }

        private static void WriteRecord(ZPackage packet, DiagRecord r, long nowTicks)
        {
            packet.Write((int)r.Code);
            packet.Write(r.A); packet.Write(r.B); packet.Write(r.C); packet.Write(r.D);
            packet.Write(Math.Min(CountLimit(r.Code), Math.Max(1, r.Count)));
            packet.Write(ComputeAgeMs(r.UtcTicks, nowTicks));
            packet.Write(r.Seq);
        }

        private static void SendOne()
        {
            int n = Math.Min(pending.Count, Batch);
            var packet = new ZPackage();
            packet.Write(n);
            long nowTicks = DateTime.UtcNow.Ticks;
            for (int i = 0; i < n; ++i) WriteRecord(packet, pending[i], nowTicks);
            server.m_rpc.Invoke(Upload, packet);
            pending.RemoveRange(0, n);
            Diagnostics.Event(DiagEvent.UploadSent, n);
        }

        private static int ReadBatchSize(ZPackage packet)
        {
            if (packet == null || packet.GetPos() != 0 || packet.Size() < 4) return 0;
            int n = packet.ReadInt();
            return n >= 1 && n <= Batch && packet.Size() == 4 + n * RecordBytes ? n : 0;
        }

        // Only fixed-width integers. Trust neither client clocks nor client severity.
        // Validate the entire batch before writing any record to the server log.
        private static DiagRecord[] Decode(ZPackage packet)
        {
            int n = ReadBatchSize(packet);
            if (n == 0) return null;
            var records = new DiagRecord[n];
            for (int i = 0; i < n; ++i)
                if (!ReadRecord(packet, out records[i])) return null;
            return records;
        }

        private static bool ReadRecord(ZPackage packet, out DiagRecord record)
        {
            var code = (DiagEvent)packet.ReadInt();
            int a = packet.ReadInt(), b = packet.ReadInt(), c = packet.ReadInt(), d = packet.ReadInt();
            int count = packet.ReadInt(), ageMs = packet.ReadInt(), seq = packet.ReadInt();
            record = new DiagRecord(code, a, b, c, d, count, ageMs, seq);
            return Shareable(code) && Within(count, 1, CountLimit(code)) && Within(ageMs, 0, MaxAgeMs) && seq >= 1;
        }

        private static bool Within(int value, int low, int high)
        {
            return value >= low && value <= high;
        }

        private static void Receive(ZRpc sender, ZPackage packet)
        {
            Client client;
            if (!Diagnostics.Central || sender == null || !clients.TryGetValue(sender, out client) || client.Number == 0) return;
            try { ReceiveFrom(client, packet); }
            catch (Exception) { Diagnostics.Event(DiagEvent.PacketRejected, client.Number, 1); }
        }

        private static void ReceiveFrom(Client client, ZPackage packet)
        {
            double now = Time.unscaledTimeAsDouble;
            if (!client.Allow(now) || !Active(client.Peer)) return;
            var records = Decode(packet);
            if (records == null) { Diagnostics.Event(DiagEvent.PacketRejected, client.Number, 1); return; }
            if (!client.AllowRecords(now, records.Length)) return;
            int accepted = 0;
            foreach (var record in records)
                if (Diagnostics.Remote(client.Number, record)) ++accepted;
            Diagnostics.Event(DiagEvent.UploadReceived, client.Number, accepted, records.Length - accepted);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(ZNet), "Disconnect")]
        private static void Leaving(ZNet __instance, ZNetPeer __0)
        {
            if (session != __instance || __0 == null || __0.m_rpc == null) return;
            if (__0 == server) { Shutdown(); return; }
            Client client;
            if (!clients.TryGetValue(__0.m_rpc, out client)) return;
            clients.Remove(__0.m_rpc);
            if (client.Number != 0) Diagnostics.Event(DiagEvent.PeerLeft, client.Number);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(ZNet), "StopAll")]
        private static void BeforeStop(ZNet __instance) { if (__instance == session) Shutdown(); }

        [HarmonyPrefix, HarmonyPatch(typeof(ZNet), "OnDestroy")]
        private static void Destroyed(ZNet __instance) { if (__instance == session) Shutdown(); }

        internal static void Shutdown()
        {
            if (ReferenceEquals(session, null)) return;
            try
            {
                Diagnostics.FlushMetrics();
                // Keep the final performance window together at the end of a bounded upload.
                Performance.End(true);
                Diagnostics.Event(DiagEvent.SessionEnd, role, Diagnostics.Features);
                if (server != null) Send(true);
            }
            finally { Clear(); }
        }

        private static void Clear()
        {
            Performance.End(false);
            server = null;
            session = null;
            clients.Clear();
            pending.Clear();
            dropped = sendSeq = sendFailures = 0;
            expedite = false;
            nextSend = earliestSend = 0;
        }
    }
}
