# Test startup and reporting with a deterministic host and a fault-injectable
# writer. The independent diagnostics and logstore suites use the real writer.
$ErrorActionPreference='Stop'
$facade = Get-Content -Raw "$PSScriptRoot\..\src\Diagnostics.cs"
$record = Get-Content -Raw "$PSScriptRoot\..\src\DiagRecord.cs"
$runner = @'
namespace UnityEngine {
    enum KeyCode { None, F }
    enum LogType { Error, Assert, Warning, Log, Exception }
    delegate void LogCallback(string condition, string stackTrace, LogType type);
    static class Application {
        internal static bool isBatchMode;
        internal static event LogCallback logMessageReceivedThreaded;
        internal static bool Hooked { get { return logMessageReceivedThreaded != null; } }
        internal static void Raise(string text, string trace, LogType type) { logMessageReceivedThreaded(text, trace, type); }
    }
}
namespace BepInEx {
    static class Paths { internal static string BepInExRootPath = "isolated"; }
}
namespace BepInEx.Configuration {
    class AcceptableValueRange<T> {
        internal T min,max;
        internal AcceptableValueRange(T lo,T hi) { min=lo; max=hi; }
    }
    class ConfigDescription {
        internal AcceptableValueRange<int> range;
        internal ConfigDescription(string name, AcceptableValueRange<int> value) { range=value; }
    }
    class Setting<T> { internal T Value; }
    class ConfigFile {
        internal bool off,fail;
        internal int values, storageMax;
        internal Setting<T> Bind<T>(string section,string key,T value,object description) {
            if (fail) throw new IOException("configuration unavailable");
            if (section!="Diagnostics") throw new ArgumentException(section);
            if (key=="Level" && off) value=(T)Enum.Parse(typeof(T),"Off");
            var desc=description as ConfigDescription;
            if (desc!=null) {
                var n=(int)(object)value;
                if (n<desc.range.min || n>desc.range.max) throw new ArgumentOutOfRangeException(key);
                if (key=="MaxStorageMB") storageMax=desc.range.max;
                ++values;
            }
            return new Setting<T>{Value=value};
        }
    }
}
namespace ValheimQoL {
    static class Plugin {
        internal static bool EnabledSlots,PlantingEnabled,SharedMap,ChestBuilding,FirstPersonEnabled,
            BuildToggleAllowed,ChestCrafting,ChestPlanting,VerticalMelee,CartHandling,BoatHandling,
            RemoveActionSlowdown,RecoverableArrows,BowAim,ResponsiveBlock,PerformanceSamples,CameraDiagnostics,
            InventoryDeposit,MassHarvest,NeckDropBoost,SleepProgress;
        internal static UnityEngine.KeyCode DepositKey;
        internal static float ParryWindow = 0.35f, BuildRadius = 10f;
        internal static LogSink Log = new LogSink();
    }
    class LogSink {
        internal System.Collections.Generic.List<string> warnings = new System.Collections.Generic.List<string>();
        internal void LogWarning(string s) { warnings.Add(s); }
    }
    class DiagnosticStore {
        internal static DiagnosticStore current;
        internal int peer,days,budget;
        internal string path;
        internal long Dropped, SummaryFailures, EvictedFiles;
        internal bool disposed, DrainTimedOut, full;
        internal System.Collections.Generic.List<DiagRecord> all = new System.Collections.Generic.List<DiagRecord>();
        internal int Seen(DiagEvent code) { return all.FindAll(r => r.Code==code).Count; }
        internal DiagRecord last;
        internal string evictions="";
        internal System.Collections.Generic.List<DiagRecord> faults = new System.Collections.Generic.List<DiagRecord>();
        internal DiagnosticStore(string root,int retention,int mb) {
            path=root; days=retention; budget=mb; current=this;
        }
        internal bool Write(int number,DiagRecord entry) {
            if (full) return false;
            peer=number;
            last=entry;
            all.Add(entry);
            if (entry.Code==DiagEvent.RuntimeError) faults.Add(entry);
            if (entry.Code==DiagEvent.WriterEviction) evictions+=entry.A+" ";
            return true;
        }
        internal void Dispose() { disposed=true; }
    }
    static class DiagnosticWire {
        internal static bool broken, connected;
        internal static System.Collections.Generic.List<DiagRecord> forwarded = new System.Collections.Generic.List<DiagRecord>();
        internal static void Enqueue(DiagRecord r) {
            if (broken) throw new IOException();
            if (connected) forwarded.Add(r);
        }
        internal static void Tick(double now) {}
        internal static void Shutdown() {}
    }
    public static class FacadeProbe {
        static void Check(bool ok,string label) {
            if (!ok) throw new InvalidOperationException(label);
        }
        static void Capture(string text, string trace, UnityEngine.LogType type) {
            UnityEngine.Application.Raise(text, trace, type);
        }
        static bool IsFault(DiagRecord r, int kind, int message, int frame, int repeat) {
            return r.A==kind && r.B==message && r.C==frame && r.D==repeat;
        }
        static void OpenBurst(long until) {
            typeof(Diagnostics).GetField("window",System.Reflection.BindingFlags.Static |
                System.Reflection.BindingFlags.NonPublic).SetValue(null,until);
        }
        static void CheckRuntimeFaults() {
            Diagnostics.CaptureUnityLog("before startup",null,UnityEngine.LogType.Error);
            Diagnostics.Start(new ConfigFile());
            var store=DiagnosticStore.current;
            Check(UnityEngine.Application.Hooked,"log hook missing");
            Capture("ignored","",UnityEngine.LogType.Warning);
            Capture("ignored","",UnityEngine.LogType.Log);
            Diagnostics.Tick(1f);
            Check(store.faults.Count==0,"captured ordinary or disabled logging");
            Capture("a"," \r\n  b  \r\nsecond",UnityEngine.LogType.Exception);
            Capture("a","b\nother caller",UnityEngine.LogType.Exception);
            Capture("a","b",UnityEngine.LogType.Assert);
            Capture(null,null,UnityEngine.LogType.Error);
            Diagnostics.Tick(2f);
            // Published FNV-1a vectors for "a", "b" and the empty string.
            const int a=unchecked((int)0xe40c292c), b=unchecked((int)0xe70c2de5), empty=unchecked((int)0x811c9dc5);
            Check(store.faults.Count==3 && IsFault(store.faults[0],3,a,b,2) &&
                IsFault(store.faults[1],2,a,b,1) && IsFault(store.faults[2],1,empty,empty,1),"fault hashes or repeats");
            CheckFaultOverflow(store);
        }
        static void CheckFaultOverflow(DiagnosticStore store) {
            OpenBurst(0);
            for (int i=0; i<70; i++) Capture("fault "+i,"frame",UnityEngine.LogType.Error);
            Capture("fault 0","frame",UnityEngine.LogType.Error);
            Diagnostics.Tick(3f);
            Check(store.faults.Count==11 && store.faults[3].D==2,"direct event cap or full queue repeat");
            Diagnostics.FlushMetrics();
            // Six did not fit in the queue and 56 exceeded the direct event cap.
            Check(store.last.Code==DiagEvent.DiagnosticsDropped && store.last.A==62,"fault loss accounting");
            OpenBurst(0);
            Capture("last","frame",UnityEngine.LogType.Exception);
            Diagnostics.Stop();
            Check(store.faults.Count==12 && !UnityEngine.Application.Hooked,"fault lost on shutdown or hook kept");
        }
        // The wire flushes before it accepts a server, so nothing older can be forwarded.
        static void CheckFaultsStayLocal() {
            var store=Restart();
            Capture("menu error","frame",UnityEngine.LogType.Exception);
            Diagnostics.FlushMetrics();
            Check(store.faults.Count==1,"flush left a fault waiting");
            DiagnosticWire.connected=true;
            Diagnostics.Tick(1f);
            Check(DiagnosticWire.forwarded.Count==0,"menu error forwarded to a new server");
            Capture("session error","frame",UnityEngine.LogType.Exception);
            Diagnostics.Tick(2f);
            DiagnosticWire.connected=false;
            Check(DiagnosticWire.forwarded.Count==1 && DiagnosticWire.forwarded[0].Code==DiagEvent.RuntimeError,"session error not forwarded");
            Diagnostics.Stop();
        }
        static DiagnosticStore Restart() {
            Diagnostics.Start(new ConfigFile());
            OpenBurst(0);
            return DiagnosticStore.current;
        }
        static void CheckDirectLimits() {
            var store=Restart();
            OpenBurst(long.MaxValue);
            Diagnostics.ResetMetrics();
            var waves=new [] { DiagEvent.ResourceDestroyed, DiagEvent.CropRegrown, DiagEvent.CropStunted };
            foreach (var code in waves) {
                for (int i=0; i<20; i++) Diagnostics.Event(code,i);
                Check(store.Seen(code)==20,"wave clipped "+code);
                for (int i=0; i<20; i++) Diagnostics.Event(code,i);
                Check(store.Seen(code)==24,"wave unbounded "+code);
            }
            for (int i=0; i<20; i++) Diagnostics.Event(DiagEvent.CropHarvest,i);
            Check(store.Seen(DiagEvent.CropHarvest)==8,"ordinary events keep the default limit");
            Diagnostics.FlushMetrics();
            Check(store.last.Code==DiagEvent.DiagnosticsDropped && store.last.A==60,"limited events accounting");
            OpenBurst(0);
            Diagnostics.Stop();
        }
        static void CheckRemoteRejection() {
            var store=Restart();
            var record=new DiagRecord(DiagEvent.CartPopulation,1,0,0,0,1);
            Check(Diagnostics.Remote(3,record) && store.peer==3,"remote record refused");
            store.full=true;
            Check(!Diagnostics.Remote(3,record) && !Diagnostics.Remote(3,record),"full writer claimed a remote record");
            store.full=false;
            Check(!Diagnostics.Remote(0,record) && !Diagnostics.Remote(3,new DiagRecord()),"invalid remote record accepted");
            Diagnostics.FlushMetrics();
            Check(store.last.Code==DiagEvent.DiagnosticsDropped && store.last.A==2,"writer rejection accounting");
            Diagnostics.Stop();
        }
        static void TimeOut() {
            Restart().DrainTimedOut=true;
            Diagnostics.Stop();
        }
        static void CheckDrainMarker() {
            var marker=Path.Combine(BepInEx.Paths.BepInExRootPath,"logs","ValheimQoL","drain-timeout.flag");
            Check(!File.Exists(marker),"marker outlived a restart");
            TimeOut();
            Check(File.Exists(marker),"missing drain marker");
            Check(Restart().Seen(DiagEvent.WriterDrainTimeout)==1 && !File.Exists(marker),"timeout not reported after restart");
            Diagnostics.Stop();
            Check(Restart().Seen(DiagEvent.WriterDrainTimeout)==0,"timeout reported twice");
            Diagnostics.Stop();
            // Neither a blocked write nor a blocked delete may disable logging.
            Directory.CreateDirectory(marker);
            TimeOut();
            Directory.Delete(marker);
            TimeOut();
            using (new FileStream(marker,FileMode.Open,FileAccess.Read,FileShare.Read))
                Check(Restart().Seen(DiagEvent.WriterDrainTimeout)==0 && Diagnostics.Enabled,"locked marker");
            Diagnostics.Stop();
        }
        static void CheckConfigFlags() {
            Plugin.PerformanceSamples=Plugin.CameraDiagnostics=false;
            Check(Diagnostics.ConfigFlags()==19,"Info and centralized flags");
            Plugin.PerformanceSamples=true;
            Check(Diagnostics.ConfigFlags()==51,"performance flag");
            Plugin.CameraDiagnostics=true;
            Check(Diagnostics.ConfigFlags()==115,"camera flag");
            var snap=Diagnostics.ConfigSnapshotRecord();
            Check(snap.Code==DiagEvent.ConfigSnapshot && snap.A==35 && snap.B==100 && snap.C==30 && snap.D==115,
                "config snapshot record");
        }
        static void CheckEvictions(DiagnosticStore store) {
            int before=Plugin.Log.warnings.Count;
            store.EvictedFiles=3;
            Diagnostics.Tick(181f);
            Check(Plugin.Log.warnings.Count==before+1 && Plugin.Log.warnings[before].Contains("MaxStorageMB"),"missing eviction warning");
            Diagnostics.Tick(241f);
            Check(Plugin.Log.warnings.Count==before+1,"repeated eviction warning");
            store.EvictedFiles=5;
            Diagnostics.Tick(301f);
            Check(store.evictions=="3 2 " && Plugin.Log.warnings.Count==before+2,"eviction events must report new deletions");
            Plugin.Log.warnings.RemoveRange(before,2);
        }
        public static void Run(string root) {
            BepInEx.Paths.BepInExRootPath=root;
            var warnings=Plugin.Log.warnings;
            Diagnostics.Start(new ConfigFile{off=true});
            Check(!Diagnostics.Enabled && DiagnosticStore.current==null,"disabled created a writer");
            Diagnostics.Start(new ConfigFile{fail=true});
            Check(!Diagnostics.Enabled && DiagnosticStore.current==null && warnings.Count==1,
                "failed configuration did not disable logging");
            var config=new ConfigFile();
            Plugin.EnabledSlots=Plugin.PlantingEnabled=Plugin.SharedMap=Plugin.ChestBuilding=true;
            Plugin.FirstPersonEnabled=Plugin.BuildToggleAllowed=Plugin.ChestCrafting=Plugin.VerticalMelee=true;
            Plugin.CartHandling=Plugin.BoatHandling=Plugin.RemoveActionSlowdown=Plugin.ChestPlanting=Plugin.RecoverableArrows=true;
            Plugin.BowAim=Plugin.ResponsiveBlock=Plugin.InventoryDeposit=Plugin.MassHarvest=Plugin.NeckDropBoost=Plugin.SleepProgress=true;
            Plugin.DepositKey=UnityEngine.KeyCode.F;
            UnityEngine.Application.isBatchMode=true;
            Diagnostics.Start(config);
            var store=DiagnosticStore.current;
            Check(Diagnostics.Enabled && Diagnostics.Central && config.values==4 && config.storageMax==4096 &&
                Diagnostics.UploadSeconds==30 && store.days==14 && store.budget==256 &&
                store.path==Path.Combine(BepInEx.Paths.BepInExRootPath,"logs","ValheimQoL"),"startup settings");
            Diagnostics.Event(DiagEvent.Startup,Diagnostics.Features);
            Check(store.peer==0 && store.last.A==1048575,"dedicated role and feature bits");
            DiagnosticWire.broken=true;
            Diagnostics.Event(DiagEvent.CartPopulation,1,2);
            DiagnosticWire.broken=false;
            Diagnostics.FlushMetrics();
            Check(store.last.Code==DiagEvent.DiagnosticsDropped && store.last.A==1,"failed enqueue accounting");
            store.Dropped=3;
            store.SummaryFailures=1;
            Diagnostics.Tick(1f);
            Diagnostics.Tick(60f);
            Check(warnings.Count==1,"premature summary");
            Diagnostics.Tick(61f);
            Check(warnings.Count==3 && warnings[1].Contains("lost records") &&
                warnings[2].Contains("summary updates failed"),"missing writer warnings");
            Diagnostics.Tick(121f);
            Check(warnings.Count==3,"repeated warnings without new losses");
            CheckConfigFlags();
            CheckEvictions(store);
            store.Dropped++;
            Diagnostics.Stop();
            Check(warnings.Count==4 && store.disposed && store.last.Code==DiagEvent.Shutdown,
                "final writer failure not reported");
            UnityEngine.Application.isBatchMode=false;
            Plugin.EnabledSlots=Plugin.PlantingEnabled=Plugin.SharedMap=Plugin.ChestBuilding=false;
            Plugin.FirstPersonEnabled=Plugin.BuildToggleAllowed=Plugin.ChestCrafting=false;
            Plugin.CartHandling=Plugin.BoatHandling=Plugin.RemoveActionSlowdown=Plugin.ChestPlanting=Plugin.RecoverableArrows=false;
            Plugin.BowAim=Plugin.ResponsiveBlock=Plugin.InventoryDeposit=Plugin.MassHarvest=Plugin.NeckDropBoost=Plugin.SleepProgress=false;
            Plugin.DepositKey=UnityEngine.KeyCode.None;
            Diagnostics.Start(new ConfigFile());
            store=DiagnosticStore.current;
            Diagnostics.Event(DiagEvent.Startup,Diagnostics.Features);
            Check(store.peer==-1 && store.last.A==128,"client role and melee-only feature bits");
            store.Dropped=1;
            store.EvictedFiles=1;
            store.DrainTimedOut=true;
            Diagnostics.Stop();
            Check(store.disposed && warnings.Count==7,"new writer inherited old loss threshold");
            Check(warnings[6].Contains("timed out draining") && store.last.Code==DiagEvent.Shutdown,
                "drain timeout hidden or event written after shutdown");
            CheckRuntimeFaults();
            CheckFaultsStayLocal();
            CheckDirectLimits();
            CheckRemoteRejection();
            CheckDrainMarker();
        }
    }
}
'@
$source = "#line 1 `"$PSScriptRoot\..\src\Diagnostics.cs`"`n$facade`n#line 1 `"$PSScriptRoot\..\src\DiagRecord.cs`"`n" +
    ($record -replace '^using System;', '') + "`n#line default`n" + $runner
if (Test-Path Function:\Import-CoveredFixture) { Import-CoveredFixture $source }
else { Add-Type $source }
$root = [IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString('N')))).FullName
try { [ValheimQoL.FacadeProbe]::Run($root) }
finally { if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force } }
'Verified configuration, client/server flags, transport loss and writer warnings.'
