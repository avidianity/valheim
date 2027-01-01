using System;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;

class MonoUpdaters {}
class Character : Component {
    public static List<Character> GetAllCharacters(){return new List<Character>{new Character()};}
    public bool attached,staggering,dodging,placeMode,encumbered,minorAction;
    public Vector3 lookDir=new Vector3(0,0,1);
    public bool IsAttached(){return attached;}
    public Vector3 GetLookDir(){return lookDir;}
    public bool IsStaggering(){return staggering;}
    public bool InPlaceMode(){return placeMode;}
    public bool IsEncumbered(){return encumbered;}
    public bool InMinorAction(){return minorAction;}
    public virtual bool IsBlocking(){return false;}
    public virtual bool InAttack(){return false;}
    public virtual bool IsDrawingBow(){return false;}
    public virtual bool InDodge(){return dodging;}
}
enum GlobalKeys { NoBuildCost }
class ZoneSystem : Component {
    public bool freeBuild;
    public bool GetGlobalKey(GlobalKeys k){return freeBuild;}
    public bool GetGroundHeight(Vector3 p,out float y){y=p.y;return true;}
    public static ZoneSystem instance=new ZoneSystem();
    public List<int> m_zones=new List<int>{1,2};
}
namespace UnityEngine.Profiling {
    static class Profiler {
        public static int used=120;
        public static int reads;
        public static long GetMonoUsedSizeLong(){++reads;if(used<0)throw new Exception();return used*1024;}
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
        static void TestPerformance(){
            ZNet.instance=new ZNet();
            ZNetScene.instance=new ZNetScene();
            Diagnostics.events.Clear();
            var data=Diagnostics.samples;
            Plugin.PerformanceSamples=false;
            Performance.Begin();Frame(1);Frame(66);
            Check(Seen(DiagEvent.FrameWindow)==0,"opt out");
            Plugin.PerformanceSamples=true;
            Application.isBatchMode=false;
            Performance.Begin();Frame(100);
            var t=typeof(Performance);
            object[] state={0L};
            Call(t,"BeforeTick",state);
            var routine=Performance.AfterPhysics();routine.MoveNext();
            Call(t,"AfterTick",state);routine.MoveNext();routine.MoveNext();
            for(int n=1;n<=3840;n++)Frame(100+n/64d);
            Check(data[DiagEvent.ClientFps].SequenceEqual(new[]{640,640}),"steady fps");
            Check(data[DiagEvent.FrameWindow].SequenceEqual(new[]{15625,15625,15625,3840}),"frame window");
            Check(data[DiagEvent.FixedWindow][3]==1 && data[DiagEvent.PhysicsWindow][0]==2000,"tick vs physics");
            Check(data[DiagEvent.RuntimeWorld].SequenceEqual(new[]{1,45,1024,2}),"world metrics");
            Check(data[DiagEvent.RuntimeNetwork].SequenceEqual(new[]{22,42,81,0}),"network metrics");
            Check(data[DiagEvent.RuntimeMemory].Take(3).SequenceEqual(new[]{120,300,400}),"memory metrics");
            Profiler.used=145;Frame(160.2);Frame(160.5);
            Check(Seen(DiagEvent.RuntimeSpike)==1 && data[DiagEvent.RuntimeSpike][2]==25,"spike delta and cooldown");
            Check(data[DiagEvent.SpikeContext][0]<=60000,"bounded history");
            object[] save={null};
            Call(t,"BeforeSave",save);Call(t,"AfterSave",save);Frame(160.51);
            var elapsed=data[DiagEvent.WorldSave];
            Check(elapsed[1]==1000 && elapsed[0]==1000+elapsed[2],"save split");
            ZNet.instance.host=false;Call(t,"AfterSave",save);Frame(160.52);
            Check(Seen(DiagEvent.WorldSave)==1,"no client save");
            // One slow frame out of 100 leaves the nearest-rank p99 at the fast time.
            Performance.Begin();Frame(170);
            for(int n=1;n<=99;n++) Frame(170+n/64d);
            Frame(170+99/64d+0.25);
            Performance.End(true);
            Check(data[DiagEvent.ClientFps][1]==40 && data[DiagEvent.FrameWindow][1]==15625,"1% low vs p99");
            Application.isBatchMode=true;
            Performance.Begin();Frame(200);Frame(201);
            Check(data[DiagEvent.SpikeContext][0]<1100,"reset history on negotiation");
            Performance.End(true);
            Check(Seen(DiagEvent.ClientFps)==2 && Seen(DiagEvent.FrameWindow)==3,"dedicated flush");
            Performance.Begin();Frame(210);
            Call(t,"BeforeSave",save);
            Performance.Begin();Frame(215);
            ZNet.instance.host=true;
            Call(t,"AfterSave",save);Frame(216);
            Check(Seen(DiagEvent.WorldSave)==1,"old worker cannot report into new world");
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
    }
}
