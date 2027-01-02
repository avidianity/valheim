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
        internal static DiagRecord ConfigSnapshotRecord() { return new DiagRecord(DiagEvent.ConfigSnapshot, 35, 100, UploadSeconds, 115, 1); }
        internal static List<int> sources = new List<int>();
        internal static List<DiagRecord> received = new List<DiagRecord>();
        internal static DiagRecord last;
        internal static DiagEvent filtered = DiagEvent.Unknown;
        internal static bool Remote(int peer, DiagRecord r) {
            if (r.Code == filtered) return false;
            sources.Add(peer);
            received.Add(r);
            return true;
        }
        internal static void Event(DiagEvent code, int a=0, int b=0, int c=0, int d=0) {
            last = new DiagRecord(code,a,b,c,d,1);
            DiagnosticWire.Enqueue(last);
        }
        internal static string calls = "";
        internal static bool buffered;
        internal static void FlushMetrics() {
            calls += "flush ";
            if (buffered) Event(DiagEvent.CameraTiming);
        }
        internal static void ResetMetrics() { calls += "reset "; buffered = false; }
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
        static ZPackage Copy(ZPackage p) { return Packet(p.data.ToArray()); }
        static int fresh = 100000;
        // The same records as new ones, above every sequence used so far.
        static ZPackage Fresh(ZPackage p) {
            var copy = Copy(p);
            for (int i = 8; i < copy.data.Count; i += 8) copy.data[i] = ++fresh;
            return copy;
        }
        static ZRpc Accepted() {
            var rpc = Connect(false);
            rpc.Deliver(2);
            return rpc;
        }
        static ZPackage Sent(ZRpc rpc, int i) { return (ZPackage)rpc.sent[i]; }
        // Word of a record in a packet: code 0, A to D 1 to 4, count 5, age 6, sequence 7.
        static int Word(ZPackage p, int record, int field) { return p.data[1 + record * 8 + field]; }
        static void CheckAcceptance() {
            var rpc = Connect(false);
            Diagnostics.calls = "";
            Diagnostics.buffered = true;
            rpc.Deliver(2);
            Check(Diagnostics.calls == "flush reset " && Diagnostics.last.Code == DiagEvent.CameraTiming,
                "metrics discarded before they were saved");
            DiagnosticWire.Tick(0);
            Check(Sent(rpc,0).data[0] == 2 && Word(Sent(rpc,0),0,0) == (int)DiagEvent.SessionStart &&
                Word(Sent(rpc,0),1,0) == (int)DiagEvent.ConfigSnapshot,
                "local metrics forwarded or missing client config snapshot");
        }
        static void CheckRetention() {
            var mixed = Accepted();
            Diagnostics.Event(DiagEvent.InventoryFailure, 1);
            Diagnostics.Event(DiagEvent.SlotBackup, 2);
            for (int i = 0; i < 300; i++) Diagnostics.Event(DiagEvent.CameraFrames, i);
            DiagnosticWire.Tick(0);
            var kept = Sent(mixed,0);
            Check(Word(kept,0,0) == (int)DiagEvent.InventoryFailure && Word(kept,1,0) == (int)DiagEvent.SlotBackup &&
                Word(kept,2,1) == 46, "evicted an error before routine records");
            Check(Word(kept,0,7) == 3 && Word(kept,1,7) == 4 && Word(kept,2,7) == 51, "sequence hides evicted records");
            var severe = Accepted();
            for (int i = 0; i < 260; i++) Diagnostics.Event(DiagEvent.InventoryFailure, i);
            DiagnosticWire.Tick(0);
            Check(Word(Sent(severe,0),0,1) == 4 && Word(Sent(severe,0),0,7) == 7, "full error queue must drop the oldest");
        }
        static void CheckSevereQueue() {
            // A queue of warnings and errors refuses routine records.
            var rpc = Accepted();
            Diagnostics.Event(DiagEvent.InventoryFailure, 1);
            for (int i = 0; i < 255; i++) Diagnostics.Event(DiagEvent.SlotBackup, i);
            DiagnosticWire.Enqueue(new DiagRecord(DiagEvent.CameraFrames, 9, 0, 0, 0, 1));
            DiagnosticWire.Tick(0);
            var first = Sent(rpc,0);
            Check(Word(first,0,0) == (int)DiagEvent.InventoryFailure && Word(first,1,0) == (int)DiagEvent.SlotBackup &&
                Word(first,1,1) == 0, "routine record replaced a warning");
            Check(Diagnostics.last.Code == DiagEvent.UploadDropped && Diagnostics.last.A == 3, "refused record not counted");
            for (int i = 1; i < 9; i++) DiagnosticWire.Tick(i * 2);
            for (int p = 1; p < rpc.sent.Count; p++)
                for (int i = 0; i < Sent(rpc,p).data[0]; i++)
                    Check(Word(Sent(rpc,p),i,0) == (int)DiagEvent.SlotBackup, "routine record entered a severe queue");
            // An error takes the place of the oldest warning, never of an earlier error.
            rpc = Accepted();
            Diagnostics.Event(DiagEvent.InventoryFailure, 1);
            for (int i = 0; i < 255; i++) Diagnostics.Event(DiagEvent.SlotBackup, i);
            Diagnostics.Event(DiagEvent.InventoryFailure, 2);
            DiagnosticWire.Tick(0);
            Check(Word(Sent(rpc,0),0,0) == (int)DiagEvent.InventoryFailure && Word(Sent(rpc,0),1,1) == 1, "wrong record evicted for an error");
        }
        static ZRpc Host() {
            var rpc = Connect(true);
            Patch("Joined", ZNet.instance, rpc);
            return rpc;
        }
        static ZPackage Seqs(params int[] seqs) {
            var p = Packet(seqs.Length);
            foreach (int seq in seqs)
                foreach (int word in new [] { (int)DiagEvent.CameraFrames, 0, 0, 0, 0, 1, 0, seq }) p.Write(word);
            return p;
        }
        static void Deliver(ZRpc rpc, bool accepted, params int[] seqs) {
            int before = Diagnostics.received.Count;
            Time.unscaledTime += 2;
            rpc.Deliver(Seqs(seqs));
            Check(Diagnostics.received.Count - before == (accepted ? seqs.Length : 0), "sequence " + string.Join(",", seqs));
            Check(Diagnostics.last.Code == (accepted ? DiagEvent.UploadReceived : DiagEvent.PacketRejected), "sequence outcome");
        }
        static void CheckSequence() {
            var rpc = Host();
            Deliver(rpc, true, 1, 2, 3);
            Deliver(rpc, false, 1, 2, 3);
            Deliver(rpc, false, 3, 4);
            Deliver(rpc, true, 10, 20);
            Deliver(rpc, false, 15);
            Deliver(rpc, false, 21, 21);
            Deliver(rpc, false, 30, 25);
            // A malformed batch must not move the sequence forward.
            var broken = Seqs(40, 41);
            broken.data[9] = -1;
            Time.unscaledTime += 2;
            rpc.Deliver(broken);
            Check(Diagnostics.last.Code == DiagEvent.PacketRejected, "malformed batch accepted");
            Deliver(rpc, true, 21);
            var other = AddPeer();
            Patch("Joined", ZNet.instance, other);
            Deliver(other, true, 1);
        }
        // A very busy client. Returns each packet with the time it was sent.
        static List<KeyValuePair<float, ZPackage>> BusyClient(float start, int seconds, bool severe) {
            var rpc = Accepted();
            var log = new List<KeyValuePair<float, ZPackage>>();
            for (int step = 0; step <= seconds * 10; step++) {
                float now = Time.unscaledTime = start + step * 0.1f;
                for (int i = 0; i < 4; i++) Diagnostics.Event(severe ? DiagEvent.InventoryFailure : DiagEvent.CameraFrames, step);
                if (step % 100 == 50 && step < seconds * 10 - 100) Diagnostics.Event(DiagEvent.DepositFailure, step);
                DiagnosticWire.Tick(now);
                if (step == seconds * 10) Patch("BeforeStop", ZNet.instance);
                while (log.Count < rpc.sent.Count) log.Add(new KeyValuePair<float, ZPackage>(now, Sent(rpc, log.Count)));
            }
            return log;
        }
        static List<DiagRecord> Replay(List<KeyValuePair<float, ZPackage>> log) {
            var rpc = Host();
            int before = Diagnostics.received.Count;
            foreach (var sent in log) {
                Time.unscaledTime = sent.Key;
                rpc.Deliver(Copy(sent.Value));
                Check(Diagnostics.last.Code == DiagEvent.UploadReceived, "server limited a busy client at " + sent.Key);
            }
            return Diagnostics.received.GetRange(before, Diagnostics.received.Count - before);
        }
        static void CheckBudget() {
            var log = BusyClient(5000, 190, false);
            foreach (var from in log) {
                int minute = 0;
                foreach (var sent in log) if (sent.Key >= from.Key && sent.Key < from.Key + 60) minute += sent.Value.data[0];
                Check(minute <= 1024, "client sent " + minute + " records in a minute");
            }
            var records = Replay(log);
            Check(records.Count > 2700, "client throttled too much " + records.Count);
            Check(records.FindAll(r => r.Code == DiagEvent.DepositFailure).Count == 18, "routine traffic starved errors");
            Check(records[records.Count - 1].Code == DiagEvent.SessionEnd, "routine traffic starved shutdown");
            // Errors alone are bounded too, and still leave room for shutdown.
            records = Replay(BusyClient(7000, 55, true));
            Check(records.Count == 1024 && records[records.Count - 1].Code == DiagEvent.SessionEnd, "error flood " + records.Count);
            Time.unscaledTime = 0;
        }
        static int Age(long then, long now) {
            return (int)typeof(DiagnosticWire).GetMethod("ComputeAgeMs", System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Static).Invoke(null, new object[] { then, now });
        }
        static void CheckAges() {
            long now = DateTime.UtcNow.Ticks;
            Check(Age(now, now - 1) == 0 && Age(now - 15000000, now) == 1500 && Age(0, now) == 3600000, "age bounds");
            var rpc = Accepted();
            var old = new DiagRecord(DiagEvent.CameraFrames, 1, 2, 3, 4, 5);
            old.UtcTicks -= TimeSpan.TicksPerSecond * 5;
            DiagnosticWire.Enqueue(old);
            DiagnosticWire.Tick(0);
            var packet = Sent(rpc,0);
            var server = Connect(true);
            Patch("Joined", ZNet.instance, server);
            Diagnostics.filtered = DiagEvent.SessionStart;
            server.Deliver(packet);
            Diagnostics.filtered = DiagEvent.Unknown;
            var r = Diagnostics.received[Diagnostics.received.Count - 1];
            Check(r.Code == DiagEvent.CameraFrames && r.Count == 5 && r.AgeMs >= 5000 && r.AgeMs < 60000 && r.Seq == 3,
                "age or sequence round trip");
            Check(Diagnostics.last.Code == DiagEvent.UploadReceived && Diagnostics.last.B == 2 && Diagnostics.last.C == 1,
                "filtered records reported as accepted");
        }
        static void CheckRetry() {
            var rpc = Accepted();
            Diagnostics.Event(DiagEvent.DepositFailure);
            rpc.fault = "send";
            DiagnosticWire.Tick(1);
            DiagnosticWire.Tick(2.3);
            Check(rpc.sent.Count == 0 && Diagnostics.last.Code == DiagEvent.DepositFailure, "gave up on a transient failure");
            rpc.fault = null;
            DiagnosticWire.Tick(3.6);
            Check(rpc.sent.Count == 1 && Sent(rpc,0).data[0] == 3, "retry lost records");
            // A success clears the failure count, so three new failures are needed.
            Diagnostics.Event(DiagEvent.DepositFailure);
            rpc.fault = "send";
            DiagnosticWire.Tick(5);
            DiagnosticWire.Tick(6.3);
            Check(Diagnostics.last.Code == DiagEvent.DepositFailure, "failure count survived a success");
            DiagnosticWire.Tick(7.6);
            Check(Diagnostics.last.Code == DiagEvent.UploadDropped && Diagnostics.last.A == 1,
                "incorrect loss count after repeated send failures");
            var closing = Accepted();
            closing.fault = "send";
            Patch("BeforeStop", ZNet.instance);
            Check(Diagnostics.last.Code == DiagEvent.UploadDropped && Diagnostics.last.A == 3, "final failure hidden");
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
            peer.Deliver(Packet(1,(int)DiagEvent.CartReceived,0,0,0,0,1,0,1));
            Check(Diagnostics.last.Code == DiagEvent.PacketRejected && Diagnostics.last.B == 1 &&
                Diagnostics.received.Count == count,"failed connection processed upload");
            Patch("Destroyed",net);
            var client = Connect(false);
            client.fault = "connection";
            client.Deliver(2);
            Check(Diagnostics.last.Code == DiagEvent.DiagnosticConnectionFailure && Diagnostics.last.A == 3,
                "failed acceptance hidden");
            client.fault = null;
            DiagnosticWire.Tick(0);
            Check(client.sent.Count == 0,"acceptance failed but still uploaded");
            client.Deliver(2);
            Diagnostics.Event(DiagEvent.DepositFailure);
            client.fault = "send";
            foreach (var now in new [] { 1, 3, 5 }) DiagnosticWire.Tick(now);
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
            rpc.Deliver(2);
            rpc.matched = true;
            rpc.Deliver(1);
            DiagnosticWire.Tick(0);
            Check(rpc.sent.Count == 0,"unsolicited upload");
            rpc.Deliver(2);
            rpc.Deliver(2);
            Diagnostics.Event(DiagEvent.CameraFrames,7,-4,3,2);
            DiagnosticWire.Tick(1);
            DiagnosticWire.Tick(1.5f);
            Check(rpc.sent.Count == 1,"recursive send");
            var first = (ZPackage)rpc.sent[0];
            Check(first.Size()==100 && first.data[0]==3 && Word(first,1,0)==(int)DiagEvent.ConfigSnapshot &&
                  Word(first,2,0)==(int)DiagEvent.CameraFrames,
                  "replayed pre-accept data or missing session/config markers");
            for(int i=0;i<300;i++) Diagnostics.Event(DiagEvent.CameraFrames,i);
            DiagnosticWire.Tick(2);
            Check(rpc.sent.Count == 1,"interval");
            DiagnosticWire.Tick(2.2f);
            var full = (ZPackage)rpc.sent[1];
            Check(full.Size()==1028 && Word(full,0,1)==44,"queue or batch limit");
            DiagnosticWire.Tick(3.3f);
            Check(rpc.sent.Count==2,"backlog rate");
            DiagnosticWire.Tick(3.5f);
            Check(rpc.sent.Count==3,"backlog delayed");
            Patch("BeforeStop",ZNet.instance);
            var last = (ZPackage)rpc.sent[3];
            Check(last.Size()==1028 && Word(last,31,0)==(int)DiagEvent.SessionEnd,"shutdown flush");
            // When idle (no prior send or >2.5s since last send), shutdown flushes up to 2 batches (64 newest records).
            var twoBatch = Connect(false);
            twoBatch.Deliver(2);
            Time.unscaledTime = 10f;
            for (int i = 0; i < 70; i++) Diagnostics.Event(DiagEvent.CameraFrames, i);
            Patch("BeforeStop", ZNet.instance);
            Check(twoBatch.sent.Count == 2 && Sent(twoBatch,0).Size() == 1028 &&
                Sent(twoBatch,1).Size() == 1028 &&
                Word(Sent(twoBatch,1),31,0) == (int)DiagEvent.SessionEnd,
                "idle shutdown flushes two batches");
            // Within 2.5s of a prior send (e.g. 1.21s later), shutdown caps to 1 batch so >200ms jitter
            // cannot collide with the server's packet limit and drop SessionEnd.
            var jitterClient = Connect(false);
            jitterClient.Deliver(2);
            Diagnostics.Event(DiagEvent.CameraFrames, 1);
            DiagnosticWire.Tick(10.0); // earliestSend = 11.2
            Time.unscaledTime = 11.21f;
            for (int i = 0; i < 40; i++) Diagnostics.Event(DiagEvent.CameraFrames, i);
            Patch("BeforeStop", ZNet.instance);
            Check(jitterClient.sent.Count == 2, "recent upload limits shutdown to one batch");
            var jitterPkt0 = (ZPackage)jitterClient.sent[0];
            var jitterShut = (ZPackage)jitterClient.sent[1];
            Check(Word(jitterShut,31,0) == (int)DiagEvent.SessionEnd, "single shutdown batch retains SessionEnd");
            Time.unscaledTime = 0f;
            var next = Connect(false);
            rpc.Deliver(2);
            next.Deliver(2);
            DiagnosticWire.Tick(12);
            Check(((ZPackage)next.sent[0]).Size()==68,"previous server replay");
            next.connected=false;
            DiagnosticWire.Shutdown();
            Check(next.sent.Count==1,"disconnected upload");

            Diagnostics.Info=false;
            var errors=Connect(false);
            errors.Deliver(2);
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
            peer.Deliver(Copy(first));
            Check(peer.sent.Count==0 && Diagnostics.sources.Count==0,"ineligible peer");
            ZNet.instance.peers[0].ready=true;
            Patch("Joined",ZNet.instance,peer);
            Check(peer.sent.Count==1 && (int)peer.sent[0]==2,"missing offer");
            long start = DateTime.UtcNow.Ticks;
            peer.Deliver(Copy(first));
            Check(Diagnostics.sources.Count==3 && Diagnostics.sources[2]==1 &&
                Diagnostics.received[2].UtcTicks>=start && Diagnostics.received[2].B==-4,"decoding");
            foreach (var batch in new [] { full, last, full }) peer.Deliver(Fresh(batch));
            Check(Diagnostics.sources.Count==99 && Diagnostics.last.Code==DiagEvent.UploadReceived &&
                Diagnostics.last.B==32 && Diagnostics.last.C==0,"four packets per second");
            peer.Deliver(Fresh(last));
            Check(Diagnostics.sources.Count==99 && Diagnostics.last.Code==DiagEvent.PacketRejected &&
                Diagnostics.last.B==2,"per-peer rate");
            Diagnostics.Event(DiagEvent.CameraFrames);
            peer.Deliver(Fresh(last));
            Check(Diagnostics.last.Code==DiagEvent.CameraFrames,"flood reported twice");
            int code=(int)DiagEvent.CameraFrames;
            // A new sequence, so that only the intended defect can reject each packet.
            const int q=900000;
            foreach(var bad in new [] {
                Packet(), Packet(int.MaxValue), Packet(1,code), Packet(1,code,0,0,0,0,1), Packet(1,code,0,0,0,0,1,0,q,0),
                Packet(1,0,0,0,0,0,1,0,q), Packet(1,(int)DiagEvent.UploadReceived,0,0,0,0,1,0,q),
                Packet(1,(int)DiagEvent.WriterEviction,0,0,0,0,1,0,q),
                Packet(1,code,0,0,0,0,0,0,q), Packet(1,code,0,0,0,0,1000001,0,q),
                Packet(1,code,0,0,0,0,1,-1,q), Packet(1,code,0,0,0,0,1,3600001,q), Packet(1,code,0,0,0,0,1,0,0),
                Packet(2,code,0,0,0,0,1,0,q,-1,0,0,0,0,1,0,q+1) }) {
                Time.unscaledTime+=2;
                peer.Deliver(bad);
                Check(Diagnostics.last.Code==DiagEvent.PacketRejected && Diagnostics.last.B==1,"rejection hidden");
            }
            Check(Diagnostics.sources.Count==99,"malformed or partial batch");
            var other=AddPeer();
            Patch("Joined",ZNet.instance,other);
            other.Deliver(Copy(last));
            Check(Diagnostics.sources.Count==131 && Diagnostics.sources[130]==2,"peer attribution");
            Patch("Leaving",ZNet.instance,ZNet.instance.peers[1]);
            other.Deliver(Packet(1,code,0,0,0,0,1,0,1));
            Check(Diagnostics.sources.Count==131,"stale peer");
            Time.unscaledTime+=2;
            peer.Deliver(Fresh(totals));
            Check(Diagnostics.received.Count==134 && Diagnostics.received[131].Count==int.MaxValue &&
                Diagnostics.received[132].Count==int.MaxValue && Diagnostics.received[133].Count==1000000,
                "map and non-map count limits");
            // Deliver jitterPkt0 (at t=10.25) then jitterShut (at t=11.24) into a real server peer: both accepted, SessionEnd preserved.
            var skewPeer = AddPeer();
            Patch("Joined", ZNet.instance, skewPeer);
            int beforeSkew = Diagnostics.received.Count;
            Time.unscaledTime = 1000.25f;
            skewPeer.Deliver(Copy(jitterPkt0));
            Time.unscaledTime = 1001.24f;
            skewPeer.Deliver(Copy(jitterShut));
            Check(Diagnostics.received.Count == beforeSkew + 35 &&
                Diagnostics.received[Diagnostics.received.Count - 1].Code == DiagEvent.SessionEnd,
                "skewed shutdown delivery preserves SessionEnd without rate-limit drop");
            Patch("Leaving", ZNet.instance, ZNet.instance.peers[ZNet.instance.peers.Count - 1]);
            // Sustained 60s per-peer record cap (1024 records/min).
            int beforeCap = Diagnostics.sources.Count;
            for (int b = 0; b < 40; b++) {
                Time.unscaledTime += 0.5f;
                peer.Deliver(Fresh(last));
            }
            Check(Diagnostics.sources.Count == beforeCap + 1024, "sustained minute cap enforced");
            Time.unscaledTime += 61;
            int afterCap = Diagnostics.sources.Count;
            peer.Deliver(Fresh(last));
            Check(Diagnostics.sources.Count == afterCap + 32, "minute cap resets after 60s");
            CheckFailures();
            CheckAcceptance();
            CheckRetention();
            CheckSevereQueue();
            CheckSequence();
            CheckBudget();
            CheckAges();
            CheckRetry();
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
