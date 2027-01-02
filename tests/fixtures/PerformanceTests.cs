using System;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;

class MonoUpdaters {}
class Character : Component {
    public static List<Character> GetAllCharacters(){return new List<Character>{new Character()};}
    public Animator m_animator;
    public HitData m_lastHit;
    public float healthPct=1f;
    public float GetHealthPercentage(){return healthPct;}
    public bool attached,staggering,dodging,placeMode,encumbered,minorAction,teleporting,emoting,sitting;
    public Vector3 lookDir=new Vector3(0,0,1);
    public bool IsAttached(){return attached;}
    public Vector3 GetLookDir(){return lookDir;}
    public bool IsStaggering(){return staggering;}
    public bool InPlaceMode(){return placeMode;}
    public bool IsEncumbered(){return encumbered;}
    public bool InMinorAction(){return minorAction;}
    public bool IsTeleporting(){return teleporting;}
    public bool InEmote(){return emoting;}
    public bool IsSitting(){return sitting;}
    public virtual bool IsBlocking(){return false;}
    public virtual bool InAttack(){return false;}
    public virtual bool IsDrawingBow(){return false;}
    public virtual bool InDodge(){return dodging;}
    public virtual bool IsDead(){return false;}
    public virtual bool IsSwimming(){return false;}
}
enum GlobalKeys { NoBuildCost }
class ZoneSystem : Component {
    public bool freeBuild;
    public float minGroundHeight=float.NegativeInfinity;
    public bool GetGlobalKey(GlobalKeys k){return freeBuild;}
    public bool GetGroundHeight(Vector3 p,out float y){y=Math.Max(p.y,minGroundHeight);return true;}
    public static ZoneSystem instance=new ZoneSystem();
    public List<int> m_zones=new List<int>{1,2};
    public HashSet<int> m_generatedZones=new HashSet<int>{1,2};
}
namespace UnityEngine.Profiling {
    static class Profiler {
        public static int used=120;
        public static int reads;
        public static long GetMonoUsedSizeLong(){++reads;if(used<0)throw new Exception();return used*1024;}
        public static long GetMonoHeapSizeLong(){return 200*1024;}
        public static long GetTotalAllocatedMemoryLong(){return 300*1024;}
        public static long GetTotalReservedMemoryLong(){return 400*1024;}
    }
}
namespace Unity.Profiling {
    enum ProfilerCategory { Physics }
    struct ProfilerRecorder {
        public static int fail,disposed;
        public static ProfilerRecorder StartNew(ProfilerCategory c,string name,int n){
            if(fail==1)throw new Exception();
            return new ProfilerRecorder();
        }
        public bool Valid {get{return fail!=1;}}
        public long LastValue {get{if(fail==3)throw new Exception();return 2000000;}}
        public void Dispose(){++disposed;if(fail==2)throw new Exception();}
    }
}

namespace ValheimQoL {
    using Unity.Profiling;
    using UnityEngine.Profiling;
    public static partial class WorldTests {
        static void Frame(double now){
            Time.realtimeSinceStartupAsDouble=now;
            Performance.LateUpdate();
        }
        static int Seen(DiagEvent e){return Diagnostics.events.Count(x=>x==e);}
        static void TestPerformanceSteadyWindow(Type t,Dictionary<DiagEvent,int[]> data){
            Plugin.PerformanceSamples=false;
            Performance.Begin();Frame(1);Frame(66);
            Check(Seen(DiagEvent.FrameWindow)==0,"opt out");
            Plugin.PerformanceSamples=true;
            Application.isBatchMode=false;
            Performance.Begin();Frame(100);
            object[] state={0L};
            Call(t,"BeforeTick",state);
            var routine=Performance.AfterPhysics();routine.MoveNext();
            Call(t,"AfterTick",state);routine.MoveNext();routine.MoveNext();
            object[] updState={0L},lateState={0L},zoneState={ZoneSystem.instance,null};
            Call(t,"BeforeUpdate",updState);Call(t,"AfterUpdate",updState);
            Call(t,"BeforeLateUpdate",lateState);Call(t,"AfterLateUpdate",lateState);
            // Non-generating SpawnZone (e.g. SpawnMode.Client or already-generated zone) must not emit ZoneSpawnTiming.
            Call(t,"BeforeZoneSpawn",zoneState);Call(t,"AfterZoneSpawn",ZoneSystem.instance,zoneState[1],false);
            Call(t,"BeforeZoneSpawn",zoneState);Call(t,"AfterZoneSpawn",ZoneSystem.instance,zoneState[1],true);
            // Actual zone generation adds to m_generatedZones and emits ZoneSpawnTiming.
            Call(t,"BeforeZoneSpawn",zoneState);
            ZoneSystem.instance.m_generatedZones.Add(99);
            Call(t,"AfterZoneSpawn",ZoneSystem.instance,zoneState[1],true);
            ZoneSystem.instance.m_generatedZones.Remove(99);
            for(int n=1;n<=3840;n++)Frame(100+n/64d);
            Check(data[DiagEvent.ClientFps].SequenceEqual(new[]{640,640}),"steady fps");
            Check(data[DiagEvent.FrameWindow].SequenceEqual(new[]{15625,15625,15625,3840}),"frame window");
            Check(data[DiagEvent.UpdateWindow][3]==1 && data[DiagEvent.LateUpdateWindow][3]==1,"update and late update windows");
            Check(Seen(DiagEvent.ZoneSpawnTiming)==1,"completed zone spawn timed only when zone generated");
            Check(data[DiagEvent.FixedWindow][3]==1 && data[DiagEvent.PhysicsWindow][0]==2000,"tick vs physics");
            Check(data[DiagEvent.RuntimeWorld].SequenceEqual(new[]{1,45,1024,2}),"world metrics");
            Check(data[DiagEvent.RuntimeNetQuality].SequenceEqual(new[]{1000,1000}),"network quality metrics");
            Check(data[DiagEvent.RuntimeNetwork].SequenceEqual(new[]{22,42,81,1}),"network metrics");
            Check(data[DiagEvent.RuntimeMemory].Take(3).SequenceEqual(new[]{120,300,400}),"memory metrics");
            Check(data[DiagEvent.RuntimeGc][3]==200,"mono heap size reported in RuntimeGc");
        }
        static void TestPerformanceSpikesAndNetQuality(Type t,Dictionary<DiagEvent,int[]> data){
            ZNet.instance.localQuality=float.NaN;ZNet.instance.remoteQuality=-1f;
            ZoneSystem.instance.m_zones.Add(3);
            Profiler.used=145;Frame(160.2);Frame(160.5);
            Check(Seen(DiagEvent.RuntimeSpike)==1 && data[DiagEvent.RuntimeSpike][2]==25,"spike delta and cooldown");
            Check(data[DiagEvent.SpikeContext][0]<=60000,"bounded history");
            Check(Seen(DiagEvent.SpikePhase)==1 && data[DiagEvent.SpikePhase][3]==1,"spike phase captures zone delta");
            Frame(165.1);
            Performance.End(true);
            Check(data[DiagEvent.RuntimeNetQuality].SequenceEqual(new[]{-1,-1}),"invalid net quality reports -1");
            // Zero peers or 0/0 transport quality reports -1 instead of 0% quality; Boehm GC (MaxGeneration=0) reports -1 for Gen1/Gen2.
            var maxGenField=HarmonyLib.AccessTools.Field(t,"maxGeneration");
            maxGenField.SetValue(null,0);
            ZNet.instance.peers.Clear();
            ZNet.instance.localQuality=1f;ZNet.instance.remoteQuality=1f;
            Performance.Begin();Frame(165.2);Frame(165.3);Performance.End(true);
            Check(data[DiagEvent.RuntimeNetQuality].SequenceEqual(new[]{-1,-1}),"zero peers reports -1 net quality");
            Check(data[DiagEvent.RuntimeGc][1]==-1 && data[DiagEvent.RuntimeGc][2]==-1,"Boehm GC reports -1 for unsupported generations");
            ZNet.instance.peers.Add(new ZNetPeer());
            ZNet.instance.localQuality=0f;ZNet.instance.remoteQuality=0f;
            Performance.Begin();Frame(165.31);Frame(165.32);Performance.End(true);
            Check(data[DiagEvent.RuntimeNetQuality].SequenceEqual(new[]{-1,-1}),"0/0 transport quality reports -1");
            maxGenField.SetValue(null,GC.MaxGeneration);
            // End(true) with zero observed frame intervals must not emit an orphan RuntimeMemory snapshot.
            int orphanCheck=Seen(DiagEvent.RuntimeMemory);
            Performance.Begin();Frame(165.4);Performance.End(true);
            Check(Seen(DiagEvent.RuntimeMemory)==orphanCheck,"no orphan snapshot when no frame intervals recorded");
            ZNet.instance.localQuality=1f;ZNet.instance.remoteQuality=1f;
            ZoneSystem.instance.m_zones.Remove(3);
        }
        // Start a save on the worker. Pass the result to AfterSave when it completes.
        static object[] StartSave(Type t){
            object[] args={ZNet.instance,null};
            Call(t,"BeforeSave",args);
            return new[]{args[1]};
        }
        static void TestPerformanceSaveAndDedicated(Type t,Dictionary<DiagEvent,int[]> data){
            Performance.Begin();Frame(165.5);
            var save=StartSave(t);
            Call(t,"AfterSave",save);Frame(165.51);
            var elapsed=data[DiagEvent.WorldSave];
            Check(elapsed[1]==1000 && elapsed[0]==1000+elapsed[2],"save split");
            ZNet.instance.host=false;Call(t,"AfterSave",save);Frame(165.52);
            Check(Seen(DiagEvent.WorldSave)==1,"no client save");
            // One slow frame out of 100 leaves the nearest-rank p99 at the fast time.
            Performance.Begin();Frame(170);
            for(int n=1;n<=99;n++) Frame(170+n/64d);
            Frame(170+99/64d+0.25);
            Performance.End(true);
            Check(data[DiagEvent.ClientFps][1]==40 && data[DiagEvent.FrameWindow][1]==15625,"1% low vs p99");
            Application.isBatchMode=true;
            Performance.Begin();Frame(200);
            ZoneSystem.instance.m_generatedZones.Add(101);
            Frame(201);
            Check(data[DiagEvent.SpikeContext][0]<1100,"reset history on negotiation");
            Check(data[DiagEvent.SpikePhase][3]==1,"dedicated spike phase captures generated zone delta");
            ZoneSystem.instance.m_generatedZones.Remove(101);
            Performance.End(true);
            Check(Seen(DiagEvent.ClientFps)==5 && Seen(DiagEvent.FrameWindow)==6,"dedicated flush");
            Performance.Begin();Frame(210);
            save=StartSave(t);
            Performance.Begin();Frame(215);
            ZNet.instance.host=true;
            Call(t,"AfterSave",save);Frame(216);
            Check(Seen(DiagEvent.WorldSave)==1,"old worker cannot report into new world");
        }
        static void TestPerformanceSamplerFaults(Dictionary<DiagEvent,int[]> data){
            int reads=Profiler.reads;
            Frame(275);
            Check(Profiler.reads==reads+1,"one snapshot for coincident spike and summary");
            int snapshots=Seen(DiagEvent.RuntimeMemory);
            Performance.End(true);
            Check(Seen(DiagEvent.RuntimeMemory)==snapshots,"no duplicate shutdown snapshot");
            ProfilerRecorder.fail=1;Performance.Begin();Frame(300);Frame(301);
            Check(data[DiagEvent.SamplerFailure][0]==1,"optional marker");
            ProfilerRecorder.fail=2;Performance.End(false);
            Check(data[DiagEvent.SamplerFailure][0]==2,"dispose fault");
            ProfilerRecorder.fail=3;Performance.Begin();Frame(400);Frame(401);Frame(420);
            Check(data[DiagEvent.SamplerFailure][0]==4 && Seen(DiagEvent.SamplerFailure)==3,"one marker failure");
            Frame(460);
            Check(Seen(DiagEvent.RuntimeMemory)==snapshots+1,"continue without optional marker");
            Profiler.used=-1;Frame(465);Frame(470);
            Check(data[DiagEvent.SamplerFailure][0]==3 && Seen(DiagEvent.SamplerFailure)==4,"sampler fault contained");
            Profiler.used=120;
            ProfilerRecorder.fail=0;
            Application.isBatchMode=false;
        }
        static void TestPerformance(){
            ZNet.instance=new ZNet();
            ZNet.instance.peers.Add(new ZNetPeer());
            ZNetScene.instance=new ZNetScene();
            Diagnostics.events.Clear();
            var data=Diagnostics.samples;
            var t=typeof(Performance);
            TestPerformanceSteadyWindow(t,data);
            TestPerformanceSpikesAndNetQuality(t,data);
            TestPerformanceSaveAndDedicated(t,data);
            TestPerformanceSamplerFaults(data);
            TestPerformanceTickFaults();
            TestPerformanceSaveQueue(t,data);
            TestPerformanceZoneFaults(t,data);
        }
        static void TestPerformanceSaveQueue(Type t,Dictionary<DiagEvent,int[]> data){
            int before=Seen(DiagEvent.WorldSave);
            Performance.Begin();Frame(600);
            var save=StartSave(t);
            Call(t,"AfterSave",save);Call(t,"AfterSave",save);Frame(600.01);
            Check(Seen(DiagEvent.WorldSave)==before+2,"back-to-back saves both reported");
            for(int n=0;n<20;n++)Call(t,"AfterSave",save);
            Frame(600.02);Frame(600.03);
            Check(Seen(DiagEvent.WorldSave)==before+18,"save queue bounded and drained once");
            Call(t,"AfterSave",save);Performance.End(true);
            Check(Seen(DiagEvent.WorldSave)==before+19,"final save drained at session end");
            TestPerformanceSavePreparation(t,data);
        }
        // Each save keeps its own preparation time while later saves overwrite the clock.
        static void TestPerformanceSavePreparation(Type t,Dictionary<DiagEvent,int[]> data){
            var net=ZNet.instance;
            float start=net.SaveStartTime,thread=net.SaveThreadStartTime;
            Performance.Begin();Frame(610);
            net.SaveStartTime=20;net.SaveThreadStartTime=22;
            var first=StartSave(t);
            net.SaveStartTime=30;net.SaveThreadStartTime=35;
            Call(t,"AfterSave",first);Frame(610.01);
            Check(data[DiagEvent.WorldSave][1]==2000,"next save changed the finished one");
            Call(t,"AfterSave",first);Call(t,"AfterSave",StartSave(t));
            net.SaveStartTime=40;net.SaveThreadStartTime=49;
            int before=Seen(DiagEvent.WorldSave);
            Frame(610.02);
            Check(Seen(DiagEvent.WorldSave)==before+2 && data[DiagEvent.WorldSave][1]==5000,"queued saves keep their own preparation");
            net.SaveStartTime=start;net.SaveThreadStartTime=thread;
            Performance.End(false);
        }
        static void TestPerformanceZoneFaults(Type t,Dictionary<DiagEvent,int[]> data){
            // Reading another type's field from ZoneSystem throws inside reflection.
            var wrong=HarmonyLib.AccessTools.Field(typeof(Character),"m_animator");
            foreach(var name in new[]{"zones","generatedZones"}){
                var field=HarmonyLib.AccessTools.Field(t,name);
                var saved=field.GetValue(null);
                int faults=Seen(DiagEvent.SamplerFailure),reports=Seen(DiagEvent.RuntimeWorld);
                Performance.Begin();Frame(700);
                field.SetValue(null,wrong);
                try {
                    object[] spawn={ZoneSystem.instance,null};
                    Call(t,"BeforeZoneSpawn",spawn);Call(t,"AfterZoneSpawn",ZoneSystem.instance,spawn[1],true);
                    Frame(701);Frame(710);Performance.End(true);
                    Check(field.GetValue(null)==null && Seen(DiagEvent.SamplerFailure)==faults+1 &&
                        data[DiagEvent.SamplerFailure][0]==7,name+" fault disables one field once");
                    Check(Seen(DiagEvent.RuntimeWorld)==reports+1 &&
                        data[DiagEvent.RuntimeWorld][3]==(name=="zones"?-1:2),name+" fault keeps other samples");
                } finally { field.SetValue(null,saved); }
            }
        }
        static void TestPerformanceTickFaults(){
            var t=typeof(Performance);
            var scriptsBucket=HarmonyLib.AccessTools.Field(t,"scripts").GetValue(null);
            var phaseBucket=HarmonyLib.AccessTools.Field(t,"phase").GetValue(null);
            var countsField=HarmonyLib.AccessTools.Field(scriptsBucket.GetType(),"counts");
            var savedScriptsCounts=countsField.GetValue(scriptsBucket);
            var savedPhaseCounts=countsField.GetValue(phaseBucket);
            var data=Diagnostics.samples;
            Performance.Begin();Frame(500);
            object[] tickState={0L};
            Call(t,"BeforeTick",tickState);
            try {
                countsField.SetValue(scriptsBucket,new int[0]);
                Call(t,"AfterTick",tickState);
                Check(data[DiagEvent.SamplerFailure][0]==6,"AfterTick fault disables sampler");
            } finally { countsField.SetValue(scriptsBucket,savedScriptsCounts); }
            Performance.Begin();Frame(501);
            var routine=Performance.AfterPhysics();routine.MoveNext();
            Call(t,"BeforeTick",tickState);
            Call(t,"AfterTick",tickState);
            try {
                countsField.SetValue(phaseBucket,new int[0]);
                routine.MoveNext();
                Check(data[DiagEvent.SamplerFailure][0]==5,"AfterPhysics fault disables sampler");
            } finally { countsField.SetValue(phaseBucket,savedPhaseCounts); }
        }
    }
}
