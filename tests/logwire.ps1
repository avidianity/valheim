# Run the production wire and record types against deterministic in-memory RPC peers.
# No Unity process, socket, local config or plugin installation required.
$ErrorActionPreference = 'Stop'
$wire = Get-Content -Raw "$PSScriptRoot\..\src\DiagnosticWire.cs"
$record = Get-Content -Raw "$PSScriptRoot\..\src\DiagRecord.cs"
$runner = @"
namespace HarmonyLib {
    class HarmonyPatch : Attribute { public HarmonyPatch() {} public HarmonyPatch(Type type, string method) {} }
    class HarmonyPrefix : Attribute {}
    class HarmonyPostfix : Attribute {}
}
namespace UnityEngine { static class Time { internal static float unscaledTime; internal static double unscaledTimeAsDouble { get { return unscaledTime; } } } }
namespace ValheimQoL {
    class ZPackage {
        internal List<int> data = new List<int>();
        int pos;
        internal int GetPos() { return pos * 4; }
        internal int Size() { return data.Count * 4; }
        internal void Write(int n) { data.Add(n); }
        internal int ReadInt() { return data[pos++]; }
    }
    class ZRpc {
        internal bool matched = true, connected = true;
        internal List<object> sent = new List<object>();
        internal Delegate handler;
        internal string fault;
        void CheckFault(string stage) { if (fault == stage) throw new InvalidOperationException(stage); }
        internal bool IsConnected() { CheckFault("connection"); return connected; }
        internal void Invoke(string name, object value) { CheckFault("send"); sent.Add(value); }
        internal void Register<T>(string name, Action<ZRpc,T> callback) { CheckFault("register"); handler = callback; }
        internal void Deliver(object value) { handler.DynamicInvoke(this, value); }
    }
    class ZNetPeer {
        internal ZRpc m_rpc = new ZRpc();
        internal bool ready = true;
        internal bool IsReady() { return ready; }
    }
    class ZNet {
        internal static ZNet instance;
        internal bool host;
        internal List<ZNetPeer> peers = new List<ZNetPeer>();
        public static implicit operator bool(ZNet net) { return net != null; }
        internal bool IsServer() { return host; }
        internal static bool IsOpenServer() { return true; }
        internal List<ZNetPeer> GetPeers() { return peers; }
        internal ZNetPeer GetServerPeer() { return peers.Count == 0 ? null : peers[0]; }
    }
    static class FeatureHandshake { internal static bool Matches(ZRpc rpc) { return rpc.matched; } }
    static class Performance {
        internal static void Begin() {}
        internal static void End(bool flush) {}
    }
    static class Diagnostics {
        internal static bool Enabled = true, Central = true;
        internal static bool Info = true;
        internal static bool Allows(DiagEvent code) { return Info || DiagRecord.Severity(code)<3; }
        internal static int Features = 11, UploadSeconds = 5;
        internal static List<int> sources = new List<int>();
        internal static List<DiagRecord> received = new List<DiagRecord>();
        internal static DiagRecord last;
        internal static void Remote(int peer, DiagRecord r) { sources.Add(peer); received.Add(r); }
        internal static void Event(DiagEvent code, int a=0, int b=0, int c=0, int d=0) {
            last = new DiagRecord(code,a,b,c,d,1);
            DiagnosticWire.Enqueue(last);
        }
        internal static void FlushMetrics() {}
        internal static void ResetMetrics() {}
    }
    public static class WireTests {
        static void Check(bool ok, string reason) { if (!ok) throw new Exception(reason); }
        static void Patch(string name, params object[] args) {
            typeof(DiagnosticWire).GetMethod(name, System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Static).Invoke(null,args);
        }
        static ZRpc Connect(bool host) {
            var net = ZNet.instance = new ZNet { host = host };
            Patch("StartSession", net);
            return AddPeer();
        }
        static ZRpc AddPeer() {
            var peer = new ZNetPeer();
            ZNet.instance.peers.Add(peer);
            DiagnosticWire.Register(ZNet.instance,peer);
            return peer.m_rpc;
        }
        static ZPackage Packet(params int[] words) {
            var p = new ZPackage();
            foreach(int word in words) p.Write(word);
            return p;
        }
        static void CheckFailures() {
            var host = Connect(true);
            var net = ZNet.instance;
            var broken = new ZNetPeer();
            broken.m_rpc.fault = "register";
            DiagnosticWire.Register(net,broken);
            Check(Diagnostics.last.Code == DiagEvent.DiagnosticConnectionFailure && Diagnostics.last.A == 1,
                "registration failure hidden");
            host.fault = "send";
            Patch("Joined",net,host);
            Check(Diagnostics.last.Code == DiagEvent.DiagnosticConnectionFailure && Diagnostics.last.A == 2 &&
                host.sent.Count == 0, "offer failure hidden");
            var peer = AddPeer();
            Patch("Joined",net,peer);
            peer.fault = "connection";
            var count = Diagnostics.received.Count;
            peer.Deliver(Packet(1,(int)DiagEvent.CartReceived,0,0,0,0,1));
            Check(Diagnostics.last.Code == DiagEvent.PacketRejected && Diagnostics.last.B == 1 &&
                Diagnostics.received.Count == count,"failed connection processed upload");
            Patch("Destroyed",net);
            var client = Connect(false);
            client.fault = "connection";
            client.Deliver(1);
            Check(Diagnostics.last.Code == DiagEvent.DiagnosticConnectionFailure && Diagnostics.last.A == 3,
                "failed acceptance hidden");
            client.fault = null;
            DiagnosticWire.Tick(0);
            Check(client.sent.Count == 0,"acceptance failed but still uploaded");
            client.Deliver(1);
            Diagnostics.Event(DiagEvent.DepositFailure);
            client.fault = "send";
            DiagnosticWire.Tick(1);
            Check(Diagnostics.last.Code == DiagEvent.UploadDropped && Diagnostics.last.A == 2,
                "incorrect loss count after send failure");
            client.fault = null;
            DiagnosticWire.Tick(20);
            Patch("Destroyed",ZNet.instance);
            Check(client.sent.Count == 0 && Diagnostics.last.Code == DiagEvent.SessionEnd,
                "destroy retried a failed batch");
        }
        public static void Run() {
            var rpc = Connect(false);
            Diagnostics.Event(DiagEvent.CameraFrames,99);
            rpc.matched = false;
            rpc.Deliver(1);
            rpc.matched = true;
            rpc.Deliver(2);
            DiagnosticWire.Tick(0);
            Check(rpc.sent.Count == 0,"unsolicited upload");
            rpc.Deliver(1);
            rpc.Deliver(1);
            Diagnostics.Event(DiagEvent.CameraFrames,7,-4,3,2);
            DiagnosticWire.Tick(1);
            DiagnosticWire.Tick(1.5f);
            Check(rpc.sent.Count == 1,"recursive send");
            var first = (ZPackage)rpc.sent[0];
            Check(first.Size()==52 && first.data[0]==2 && first.data[7]==(int)DiagEvent.CameraFrames,
                  "replayed pre-accept data or missing session marker");
            for(int i=0;i<200;i++) Diagnostics.Event(DiagEvent.CameraFrames,i);
            DiagnosticWire.Tick(2);
            Check(rpc.sent.Count == 1,"interval");
            DiagnosticWire.Tick(2.2f);
            var full = (ZPackage)rpc.sent[1];
            Check(full.Size()==772 && full.data[2]==72,"queue or batch limit");
            DiagnosticWire.Tick(3.3f);
            Check(rpc.sent.Count==2,"backlog rate");
            DiagnosticWire.Tick(3.5f);
            Check(rpc.sent.Count==3,"backlog delayed");
            Patch("BeforeStop",ZNet.instance);
            var last = (ZPackage)rpc.sent[3];
            Check(last.Size()==772 && last.data[187]==(int)DiagEvent.SessionEnd,"shutdown flush");
            // When idle (no prior send or >2.5s since last send), shutdown flushes up to 2 batches (64 newest records).
            var twoBatch = Connect(false);
            twoBatch.Deliver(1);
            Time.unscaledTime = 10f;
            for (int i = 0; i < 70; i++) Diagnostics.Event(DiagEvent.CameraFrames, i);
            Patch("BeforeStop", ZNet.instance);
            Check(twoBatch.sent.Count == 2 && ((ZPackage)twoBatch.sent[0]).Size() == 772 &&
                ((ZPackage)twoBatch.sent[1]).Size() == 772 &&
                ((ZPackage)twoBatch.sent[1]).data[187] == (int)DiagEvent.SessionEnd,
                "idle shutdown flushes two batches");
            // Within 2.5s of a prior send (e.g. 1.21s later), shutdown caps to 1 batch so >200ms jitter
            // cannot collide with the server's 2-packets/sec limit and drop SessionEnd.
            var jitterClient = Connect(false);
            jitterClient.Deliver(1);
            Diagnostics.Event(DiagEvent.CameraFrames, 1);
            DiagnosticWire.Tick(10.0); // earliestSend = 11.2
            Time.unscaledTime = 11.21f;
            for (int i = 0; i < 40; i++) Diagnostics.Event(DiagEvent.CameraFrames, i);
            Patch("BeforeStop", ZNet.instance);
            Check(jitterClient.sent.Count == 2, "recent upload limits shutdown to one batch");
            var jitterPkt0 = (ZPackage)jitterClient.sent[0];
            var jitterShut = (ZPackage)jitterClient.sent[1];
            Check(jitterShut.data[187] == (int)DiagEvent.SessionEnd, "single shutdown batch retains SessionEnd");
            Time.unscaledTime = 0f;
            var next = Connect(false);
            rpc.Deliver(1);
            next.Deliver(1);
            DiagnosticWire.Tick(12);
            Check(((ZPackage)next.sent[0]).Size()==28,"previous server replay");
            next.connected=false;
            DiagnosticWire.Shutdown();
            Check(next.sent.Count==1,"disconnected upload");

            Diagnostics.Info=false;
            var errors=Connect(false);
            errors.Deliver(1);
            DiagnosticWire.Tick(0);
            Check(errors.sent.Count==0,"filtered session marker");
            Diagnostics.Event(DiagEvent.InventoryFailure);
            DiagnosticWire.Tick(0.1f);
            Check(errors.sent.Count==1,"delayed error");
            Diagnostics.Event(DiagEvent.BuildFailure);
            DiagnosticWire.Tick(1);
            Check(errors.sent.Count==1,"error flood");
            DiagnosticWire.Tick(1.4f);
            Check(errors.sent.Count==2,"second error delayed");
            Diagnostics.Info=true;
            foreach (var metric in new [] { DiagEvent.MapBytesSent, DiagEvent.MapBytesReceived, DiagEvent.CameraFrames })
                DiagnosticWire.Enqueue(new DiagRecord(metric,0,0,0,0,int.MaxValue));
            DiagnosticWire.Tick(8);
            var totals = (ZPackage)errors.sent[2];

            var peer = Connect(true);
            peer.matched=false;
            Patch("Joined",ZNet.instance,peer);
            peer.matched=true;
            ZNet.instance.peers[0].ready=false;
            Patch("Joined",ZNet.instance,peer);
            peer.Deliver(first);
            Check(peer.sent.Count==0 && Diagnostics.sources.Count==0,"ineligible peer");
            ZNet.instance.peers[0].ready=true;
            Patch("Joined",ZNet.instance,peer);
            Check(peer.sent.Count==1 && (int)peer.sent[0]==1,"missing offer");
            long start = DateTime.UtcNow.Ticks;
            peer.Deliver(first);
            Check(Diagnostics.sources.Count==2 && Diagnostics.sources[1]==1 &&
                Diagnostics.received[1].UtcTicks>=start && Diagnostics.received[1].B==-4,"decoding");
            peer.Deliver(full);
            peer.Deliver(last);
            Check(Diagnostics.sources.Count==34,"per-peer rate");
            int code=(int)DiagEvent.CameraFrames;
            foreach(var bad in new [] {
                Packet(), Packet(int.MaxValue), Packet(1,code), Packet(1,code,0,0,0,0,1,0),
                Packet(1,0,0,0,0,0,1), Packet(1,(int)DiagEvent.UploadReceived,0,0,0,0,1),
                Packet(1,code,0,0,0,0,0), Packet(1,code,0,0,0,0,1000001),
                Packet(2,code,0,0,0,0,1,-1,0,0,0,0,1) }) {
                Time.unscaledTime+=2;
                peer.Deliver(bad);
            }
            Check(Diagnostics.sources.Count==34,"malformed or partial batch");
            var other=AddPeer();
            Patch("Joined",ZNet.instance,other);
            other.Deliver(last);
            Check(Diagnostics.sources.Count==66 && Diagnostics.sources[65]==2,"peer attribution");
            Patch("Leaving",ZNet.instance,ZNet.instance.peers[1]);
            other.Deliver(Packet(1,code,0,0,0,0,1));
            Check(Diagnostics.sources.Count==66,"stale peer");
            Time.unscaledTime+=2;
            peer.Deliver(totals);
            Check(Diagnostics.received.Count==69 && Diagnostics.received[66].Count==int.MaxValue &&
                Diagnostics.received[67].Count==int.MaxValue && Diagnostics.received[68].Count==1000000,
                "map and non-map count limits");
            // Deliver jitterPkt0 (at t=10.25) then jitterShut (at t=11.24) into a real server peer: both accepted, SessionEnd preserved.
            var skewPeer = AddPeer();
            Patch("Joined", ZNet.instance, skewPeer);
            int beforeSkew = Diagnostics.received.Count;
            Time.unscaledTime = 1000.25f;
            skewPeer.Deliver(new ZPackage { data = new List<int>(jitterPkt0.data) });
            Time.unscaledTime = 1001.24f;
            skewPeer.Deliver(new ZPackage { data = new List<int>(jitterShut.data) });
            Check(Diagnostics.received.Count == beforeSkew + 34 &&
                Diagnostics.received[Diagnostics.received.Count - 1].Code == DiagEvent.SessionEnd,
                "skewed shutdown delivery preserves SessionEnd without rate-limit drop");
            Patch("Leaving", ZNet.instance, ZNet.instance.peers[ZNet.instance.peers.Count - 1]);
            // Sustained 60s per-peer record cap (512 records/min).
            int beforeCap = Diagnostics.sources.Count;
            for (int b = 0; b < 18; b++) {
                Time.unscaledTime += 2;
                peer.Deliver(new ZPackage { data = new List<int>(last.data) });
            }
            Check(Diagnostics.sources.Count < beforeCap + 576, "sustained minute cap enforced");
            Time.unscaledTime += 61;
            int afterCap = Diagnostics.sources.Count;
            peer.Deliver(new ZPackage { data = new List<int>(last.data) });
            Check(Diagnostics.sources.Count == afterCap + 32, "minute cap resets after 60s");
            CheckFailures();
            Diagnostics.Central=false;
            var local=Connect(true);
            Patch("Joined",ZNet.instance,local);
            Check(local.sent.Count==0 && local.handler==null,"central disabled");
        }
    }
}
"@
$source = "#line 1 `"$PSScriptRoot\..\src\DiagnosticWire.cs`"`n$wire`n#line 1 `"$PSScriptRoot\..\src\DiagRecord.cs`"`n" +
    ($record -replace '^using System;', '') + "`n#line default`n" + $runner
if (Test-Path Function:\Import-CoveredFixture) { Import-CoveredFixture $source }
else { Add-Type $source }
[ValheimQoL.WireTests]::Run()
'Verified diagnostic session isolation, upload bounds, peer authentication and packet validation.'
