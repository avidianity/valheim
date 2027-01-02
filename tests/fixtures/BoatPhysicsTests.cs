using System;
using UnityEngine;

static class Utils {public static string GetPrefabName(GameObject go){return go.name;}}
class WaterVolume {}
class Floating : Component
{
    public static float level;
    public static float GetWaterLevel(Vector3 p,ref WaterVolume v){return level;}
}
class ShipControlls:Component {
    public bool busy;
    public bool HaveValidUser(){return busy;}
}
class Ship:Component
{
    public ShipControlls m_shipControlls;
    public enum Speed {Stop,Full}
    public bool occupied,m_ashlandsReady;
    public GameObject m_ashdamageEffects;
    public bool HasPlayerOnboard(){return occupied;}
}

namespace ValheimQoL
{
    public static partial class WorldTests
    {
        static bool StepShip(object[] args,int frames)
        {
            bool original=false;
            for(int n=0;n<frames;n++){
                Time.fixedTimeAsDouble+=(float)args[1];
                original=(bool)Call(typeof(BoatPhysics),"Protect",args);
            }
            return original;
        }

        static void TestShipBankAndCapsize(string name,out Ship ship,out Rigidbody root,out ZNetView view,out object[] args)
        {
            var go=new GameObject(name);
            ship=go.AddComponent<Ship>();
            root=go.AddComponent<Rigidbody>();
            view=go.AddComponent<ZNetView>();
            go.AddComponent<Collider>().attachedRigidbody=root;
            args=new object[]{ship,0.125f,view,root,Ship.Speed.Full,1f,0.5f};
            Check(StepShip(args,1),"unregistered vessel");
            Call(typeof(BoatPhysics),"Register",ship,view);
            root.rotation.bank=float.NaN;
            Check(StepShip(args,1),"degenerate rotation resets rescue");
            root.rotation.bank=34;
            Check(StepShip(args,1)&&root.torque==Vector3.zero,"ordinary waves");
            root.rotation.bank=55;
            StepShip(args,1);Check(root.torque.z<0,"right bank");
            root.rotation.bank=-55;
            StepShip(args,1);Check(root.torque.z>0,"left bank");
            root.rotation.bank=180;root.linearVelocity=Vector3.right;
            Check(!StepShip(args,18)&&(float)args[6]==0,"capsize protection");
            view.data.owner=2;
            Check(StepShip(args,4)&&root.rotation.bank==180,"remote authority");
        }

        static void TestShipRecoveryConditions(Ship ship,Rigidbody root,ZNetView view,object[] args)
        {
            view.data.owner=1;
            StepShip(args,23);
            Check(root.rotation.bank==180,"fresh owner waits");
            Time.fixedTimeAsDouble+=5;
            StepShip(args,23);
            Check(root.rotation.bank==180,"unobserved time cannot advance recovery");
            ship.occupied=true;StepShip(args,1);
            Check(root.rotation.bank==180,"passenger safety");
            ship.occupied=false;Floating.level=-10000;StepShip(args,8);
            Check(root.rotation.bank==180,"missing water");
            Floating.level=0;
            Physics.saturated=true;StepShip(args,8);Physics.saturated=false;
            Check(root.rotation.bank==180,"crowded query");
            Physics.obstacle=new GameObject("dock").AddComponent<Collider>();
            StepShip(args,8);Check(root.rotation.bank==180,"obstructed");
            // Permanently obstructed unattended boat stops suppressing upside-down damage after 60s.
            Check(StepShip(args,480),"obstructed boat yields to vanilla upside-down damage after 60s");
            Physics.obstacle.name="starboard";
            StepShip(args,8);
            Check(root.rotation.bank==0 && root.position.y==0.25f && root.linearVelocity==Vector3.zero &&
                (Ship.Speed)args[4]==Ship.Speed.Stop && (float)args[5]==0,"other arc and stop");
            root.rotation.bank=180;
            Physics.obstacle.name="dock";
            Physics.obstacle.bounds=new Bounds{center=Vector3.right*10,extents=Vector3.right};
            StepShip(args,24);
            Check(root.rotation.bank==0,"distant candidate skipped");
            Physics.obstacle=null;
            root.rotation.bank=-165;StepShip(args,24);
            Check(root.rotation.bank==0,"open water");
        }

        static void TestShipUptimeAndFaultIsolation(Rigidbody root,object[] args)
        {
            Time.fixedTimeAsDouble=345600d;
            args[1]=0.02f;
            root.rotation.bank=180;
            StepShip(args,149);
            Check(root.rotation.bank==180,"four-day uptime still waits");
            StepShip(args,2);
            Check(root.rotation.bank==0,"four-day uptime recovers at 50 Hz");
            args[1]=0.125f;
            root.rotation.bank=175;Physics.fail=true;
            Check(StepShip(args,24)&&StepShip(args,1),"fault confined to one ship");
            Physics.fail=false;
            foreach(var field in new[]{"parts","hull","obstacles"}){
                var buffer=(System.Collections.IList)HarmonyLib.AccessTools.Field(typeof(BoatPhysics),field).GetValue(null);
                Check(buffer.Count==0,"release "+field+" after failed recovery");
            }
            var hits=(Collider[])HarmonyLib.AccessTools.Field(typeof(BoatPhysics),"nearby").GetValue(null);
            Check(Array.TrueForAll(hits,c=>ReferenceEquals(c,null)),"release partial query on exception");
            Check(Diagnostics.events.Contains(DiagEvent.BoatQueryFull) &&
                Diagnostics.events.Contains(DiagEvent.BoatRecoveryTiming),"recovery metrics");
        }

        static void TestBoatDestroyedTelemetry()
        {
            // BoatDestroyed forensic telemetry: kind, flags, depth, speed, Ashlands boiling flag, dry land & NaN guards.
            var doomedGo=new GameObject("Karve");
            var doomed=doomedGo.AddComponent<Ship>();
            var doomedBody=doomedGo.AddComponent<Rigidbody>();
            var doomedView=doomedGo.AddComponent<ZNetView>();
            var ashFx=new GameObject("AshFx");
            doomed.occupied=true;
            doomed.m_ashdamageEffects=ashFx;
            doomedBody.rotation.bank=180;
            doomedBody.position=new Vector3(0,-1.5f,0);
            doomedBody.linearVelocity=new Vector3(3f,0,0);
            Floating.level=0f;
            int destroyedBefore=Seen(DiagEvent.BoatDestroyed);
            doomedView.data.owner=2;
            Call(typeof(BoatPhysics),"RecordDestroyed",doomed,doomedView,doomedBody,Ship.Speed.Full,false,ashFx);
            Check(Seen(DiagEvent.BoatDestroyed)==destroyedBefore,"remote ship destruction ignored");
            doomedView.data.owner=1;
            Call(typeof(BoatPhysics),"RecordDestroyed",doomed,doomedView,doomedBody,Ship.Speed.Full,false,ashFx);
            var destroyedSample=Diagnostics.samples[DiagEvent.BoatDestroyed];
            Check(Seen(DiagEvent.BoatDestroyed)==destroyedBefore+1 && destroyedSample[0]==2 &&
                destroyedSample[1]==15 && destroyedSample[2]==150 && destroyedSample[3]==300,"owner ship destruction recorded");
            // Ashlands-ready Drakkar or inactive ash FX does not set bit 8; dry land (-10000) & NaN speed stay 0.
            Floating.level=-10000f;
            doomedBody.linearVelocity=new Vector3(float.NaN,0,0);
            Call(typeof(BoatPhysics),"RecordDestroyed",doomed,doomedView,doomedBody,Ship.Speed.Stop,true,ashFx);
            Check(Diagnostics.samples[DiagEvent.BoatDestroyed][1]==3 &&
                Diagnostics.samples[DiagEvent.BoatDestroyed][2]==0 &&
                Diagnostics.samples[DiagEvent.BoatDestroyed][3]==0,"Ashlands-ready, dry-land sentinel and NaN guarded");
            Floating.level=0f;
            var unknownShip=new GameObject("CustomBoat").AddComponent<Ship>();
            Call(typeof(BoatPhysics),"RecordDestroyed",unknownShip,doomedView,(Rigidbody)null,Ship.Speed.Stop,false,(GameObject)null);
            Check(Diagnostics.samples[DiagEvent.BoatDestroyed][0]==0 && Diagnostics.samples[DiagEvent.BoatDestroyed][1]==0,"unknown ship kind and zero flags");
        }

        static void ShipPhysics()
        {
            foreach(var name in new[]{"Karve","Raft","VikingShip","VikingShip_Ashlands"}){
                Ship ship;Rigidbody root;ZNetView view;object[] args;
                TestShipBankAndCapsize(name,out ship,out root,out view,out args);
                TestShipRecoveryConditions(ship,root,view,args);
                TestShipUptimeAndFaultIsolation(root,args);
            }
            TestBoatDestroyedTelemetry();
        }
    }
}
