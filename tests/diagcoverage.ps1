# Test startup and reporting with a deterministic host and a fault-injectable
# writer. The independent diagnostics and logstore suites use the real writer.
$ErrorActionPreference='Stop'
$facade = Get-Content -Raw "$PSScriptRoot\..\src\Diagnostics.cs"
$record = Get-Content -Raw "$PSScriptRoot\..\src\DiagRecord.cs"
$runner = @'
namespace UnityEngine {
    enum KeyCode { None, F }
    static class Application { internal static bool isBatchMode; }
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
        internal int values;
        internal Setting<T> Bind<T>(string section,string key,T value,object description) {
            if (fail) throw new IOException("configuration unavailable");
            if (section!="Diagnostics") throw new ArgumentException(section);
            if (key=="Level" && off) value=(T)Enum.Parse(typeof(T),"Off");
            var desc=description as ConfigDescription;
            if (desc!=null) {
                var n=(int)(object)value;
                if (n<desc.range.min || n>desc.range.max) throw new ArgumentOutOfRangeException(key);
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
            RemoveActionSlowdown,RecoverableArrows,BowAim,ResponsiveBlock;
        internal static UnityEngine.KeyCode DepositKey;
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
        internal long Dropped, SummaryFailures;
        internal bool disposed;
        internal DiagRecord last;
        internal DiagnosticStore(string root,int retention,int mb) {
            path=root; days=retention; budget=mb; current=this;
        }
        internal void Write(int number,DiagRecord entry) { peer=number; last=entry; }
        internal void Dispose() { disposed=true; }
    }
    static class DiagnosticWire {
        internal static bool broken;
        internal static void Enqueue(DiagRecord r) { if (broken) throw new IOException(); }
        internal static void Tick(double now) {}
        internal static void Shutdown() {}
    }
    public static class FacadeProbe {
        static void Check(bool ok,string label) {
            if (!ok) throw new InvalidOperationException(label);
        }
        public static void Run() {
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
            Plugin.BowAim=Plugin.ResponsiveBlock=true;
            Plugin.DepositKey=UnityEngine.KeyCode.F;
            UnityEngine.Application.isBatchMode=true;
            Diagnostics.Start(config);
            var store=DiagnosticStore.current;
            Check(Diagnostics.Enabled && Diagnostics.Central && config.values==4 &&
                Diagnostics.UploadSeconds==30 && store.days==14 && store.budget==100 &&
                store.path==Path.Combine("isolated","logs","ValheimQoL"),"startup settings");
            Diagnostics.Event(DiagEvent.Startup,Diagnostics.Features);
            Check(store.peer==0 && store.last.A==65535,"dedicated role and feature bits");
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
            store.Dropped++;
            Diagnostics.Stop();
            Check(warnings.Count==4 && store.disposed && store.last.Code==DiagEvent.Shutdown,
                "final writer failure not reported");
            UnityEngine.Application.isBatchMode=false;
            Plugin.EnabledSlots=Plugin.PlantingEnabled=Plugin.SharedMap=Plugin.ChestBuilding=false;
            Plugin.FirstPersonEnabled=Plugin.BuildToggleAllowed=Plugin.ChestCrafting=false;
            Plugin.CartHandling=Plugin.BoatHandling=Plugin.RemoveActionSlowdown=Plugin.ChestPlanting=Plugin.RecoverableArrows=false;
            Plugin.BowAim=Plugin.ResponsiveBlock=false;
            Plugin.DepositKey=UnityEngine.KeyCode.None;
            Diagnostics.Start(new ConfigFile());
            store=DiagnosticStore.current;
            Diagnostics.Event(DiagEvent.Startup,Diagnostics.Features);
            Check(store.peer==-1 && store.last.A==128,"client role and melee-only feature bits");
            store.Dropped=1;
            Diagnostics.Stop();
            Check(store.disposed && warnings.Count==5,"new writer inherited old loss threshold");
        }
    }
}
'@
$source = "#line 1 `"$PSScriptRoot\..\src\Diagnostics.cs`"`n$facade`n#line 1 `"$PSScriptRoot\..\src\DiagRecord.cs`"`n" +
    ($record -replace '^using System;', '') + "`n#line default`n" + $runner
if (Test-Path Function:\Import-CoveredFixture) { Import-CoveredFixture $source }
else { Add-Type $source }
[ValheimQoL.FacadeProbe]::Run()
'Verified configuration, client/server flags, transport loss and writer warnings.'
