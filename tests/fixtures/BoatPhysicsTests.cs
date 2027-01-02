using System;
using UnityEngine;

static class Utils {public static string GetPrefabName(GameObject go){return go.name;}}
class WaterVolume {}
class Floating : Component
{
    public static float level;
    public static bool fail;
    public static float GetWaterLevel(Vector3 p,ref WaterVolume v){if(fail)throw new InvalidOperationException();return level;}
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
            Check(Diagnostics.samples[DiagEvent.BoatCapsized][1]==0 &&
                Diagnostics.samples[DiagEvent.BoatCapsized][3]==100,"BoatCapsized records onboard and speed");
            view.data.owner=2;
            Check(StepShip(args,4)&&root.rotation.bank==180,"remote authority");
        }

        static void TestShipObstructionConditions(Ship ship,Rigidbody root,ZNetView view,object[] args)
        {
            view.data.owner=1;
            StepShip(args,23);
            Check(root.rotation.bank==180,"fresh owner waits");
            Time.fixedTimeAsDouble+=5;
            StepShip(args,23);
            Check(root.rotation.bank==180,"unobserved time cannot advance recovery");
            ship.occupied=true;StepShip(args,1);
            Check(root.rotation.bank==180 && Diagnostics.samples[DiagEvent.BoatObstructed][1]==1,"passenger safety obstruction");
            ship.occupied=false;Floating.level=-10000;StepShip(args,8);
            Check(root.rotation.bank==180 && Diagnostics.samples[DiagEvent.BoatObstructed][1]==2,"missing water obstruction");
            Floating.level=0;
            Physics.saturated=true;StepShip(args,8);Physics.saturated=false;
            Check(root.rotation.bank==180 && Diagnostics.samples[DiagEvent.BoatObstructed][1]==5,"crowded query obstruction");
            Physics.obstacle=new GameObject("dock").AddComponent<Collider>();
            StepShip(args,8);
            int obsBefore=Seen(DiagEvent.BoatObstructed);
            StepShip(args,8);
            Check(root.rotation.bank==180 && Diagnostics.samples[DiagEvent.BoatObstructed][1]==4 &&
                Seen(DiagEvent.BoatObstructed)==obsBefore,"collision overlap obstruction deduplicated");
            // Permanently obstructed unattended boat stops suppressing upside-down damage after 60s.
            Check(StepShip(args,480) && Diagnostics.samples[DiagEvent.BoatObstructed][1]==6,"obstructed boat yields and emits reason 6");
        }

        static void TestShipRecoveryArcs(Rigidbody root,object[] args)
        {
            Physics.obstacle.name="starboard";
            StepShip(args,8);
            Check(root.rotation.bank==0 && root.position.y==0.25f && root.linearVelocity==Vector3.zero &&
                (Ship.Speed)args[4]==Ship.Speed.Stop && (float)args[5]==0 &&
                Diagnostics.samples[DiagEvent.BoatRecovered][1]>0,"other arc, stop and BoatRecovered event");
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
            Check(StepShip(args,24)&&StepShip(args,1) &&
                Diagnostics.samples[DiagEvent.BoatPhysicsFailure][1]==1,"fault confined with BoatPhysicsFailure payload");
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
            // Registered ship with Blocked (bit 16) and Failed (bit 32) flags included in BoatDestroyed.
            var flaggedGo=new GameObject("Raft");
            var flagged=flaggedGo.AddComponent<Ship>();
            var flaggedBody=flaggedGo.AddComponent<Rigidbody>();
            var flaggedView=flaggedGo.AddComponent<ZNetView>();
            flaggedGo.AddComponent<Collider>().attachedRigidbody=flaggedBody;
            Call(typeof(BoatPhysics),"Register",flagged,flaggedView);
            var fArgs=new object[]{flagged,0.125f,flaggedView,flaggedBody,Ship.Speed.Stop,0f,0f};
            flaggedBody.rotation.bank=180;flagged.occupied=true;
            StepShip(fArgs,24); // Blocked=true
            flagged.occupied=false;Physics.fail=true;StepShip(fArgs,8);Physics.fail=false; // Failed=true
            Call(typeof(BoatPhysics),"RecordDestroyed",flagged,flaggedView,flaggedBody,Ship.Speed.Stop,false,(GameObject)null);
            Check((Diagnostics.samples[DiagEvent.BoatDestroyed][1]&(16|32))==(16|32),"BoatDestroyed includes Blocked and Failed flags");
        }

        static object[] CreateRegisteredShip(string name,out Ship ship,out Rigidbody root)
        {
            var go=new GameObject(name);
            ship=go.AddComponent<Ship>();
            root=go.AddComponent<Rigidbody>();
            var view=go.AddComponent<ZNetView>();
            go.AddComponent<Collider>().attachedRigidbody=root;
            Call(typeof(BoatPhysics),"Register",ship,view);
            return new object[]{ship,0.125f,view,root,Ship.Speed.Stop,0f,0f};
        }

        static void TestShipOnboardNotCountedInYieldTimer()
        {
            Ship ship;Rigidbody root;
            var args=CreateRegisteredShip("Karve",out ship,out root);
            root.rotation.bank=180;
            ship.occupied=true;
            Check(!StepShip(args,520),"onboard player delays recovery past 60s without yielding");
            ship.occupied=false;
            Physics.obstacle=new GameObject("dock").AddComponent<Collider>();
            Check(!StepShip(args,1),"leaving ship does not yield before unattended obstruction timer starts");
            Check(!StepShip(args,480),"approaching 60s unattended obstruction");
            ship.occupied=true;
            Check(!StepShip(args,1),"sub-second boarding clears unattended obstruction timer");
            ship.occupied=false;
            Check(!StepShip(args,20),"timer restarted after brief boarding rather than yielding immediately");
            Check(!StepShip(args,460),"restarted timer waits full 60s");
            Check(StepShip(args,10) && Diagnostics.samples[DiagEvent.BoatObstructed][1]==6,
                "unattended obstruction yields after full restarted 60s");
            Physics.obstacle=null;
        }

        static void TestShipCapsizeLoggingHysteresis()
        {
            Ship ship;Rigidbody root;
            var args=CreateRegisteredShip("Karve",out ship,out root);
            int capsizes=Seen(DiagEvent.BoatCapsized);
            root.rotation.bank=95;
            StepShip(args,20);
            Check(Seen(DiagEvent.BoatCapsized)==capsizes+1,"initial capsize logs BoatCapsized");
            root.rotation.bank=85;
            StepShip(args,1); // 0 <= up.y < 0.35 resets physics recovery but does not re-arm log
            root.rotation.bank=95;
            StepShip(args,10);
            Check(root.rotation.bank==95 && Seen(DiagEvent.BoatCapsized)==capsizes+1,
                "rocking around 90 degrees resets physics timer without spamming BoatCapsized");
            root.rotation.bank=72;
            StepShip(args,1); // up.y ~= 0.309 < 0.35
            root.rotation.bank=95;
            StepShip(args,1);
            Check(Seen(DiagEvent.BoatCapsized)==capsizes+1,"sub-hysteresis upright tilt does not re-arm BoatCapsized");
            root.rotation.bank=65;
            StepShip(args,1); // up.y ~= 0.423 >= 0.35 re-arms
            root.rotation.bank=95;
            StepShip(args,1);
            Check(Seen(DiagEvent.BoatCapsized)==capsizes+2,"upright hysteresis >=0.35 re-arms BoatCapsized");
        }

        static void TestShipFailureWaterQueryIsolation()
        {
            Ship ship;Rigidbody root;
            var args=CreateRegisteredShip("Karve",out ship,out root);
            root.rotation.bank=55;
            root.linearVelocity=new Vector3(2f,0,0);
            int before=Seen(DiagEvent.BoatPhysicsFailure);
            Floating.fail=true;
            Check(StepShip(args,1),"water query exception inside Protect and catch stays isolated");
            Floating.fail=false;
            var sample=Diagnostics.samples[DiagEvent.BoatPhysicsFailure];
            Check(Seen(DiagEvent.BoatPhysicsFailure)==before+1 && sample[0]==2 &&
                sample[1]==0 && sample[2]==0 && sample[3]==200,"failure metric falls back depth to 0 while keeping speed");
            Check(StepShip(args,1) && Seen(DiagEvent.BoatPhysicsFailure)==before+1,"failed ship skips subsequent Protect calls");
            int destroyedBefore=Seen(DiagEvent.BoatDestroyed);
            Floating.fail=true;
            Call(typeof(BoatPhysics),"RecordDestroyed",ship,ship.GetComponent<ZNetView>(),root,Ship.Speed.Stop,true,(GameObject)null);
            Floating.fail=false;
            var dSample=Diagnostics.samples[DiagEvent.BoatDestroyed];
            Check(Seen(DiagEvent.BoatDestroyed)==destroyedBefore+1 && dSample[0]==2 &&
                (dSample[1]&32)!=0 && dSample[2]==0 && dSample[3]==200,
                "RecordDestroyed isolates water query errors and preserves speed/flags");
        }

        static void ShipPhysics()
        {
            foreach(var name in new[]{"Karve","Raft","VikingShip","VikingShip_Ashlands"}){
                Ship ship;Rigidbody root;ZNetView view;object[] args;
                TestShipBankAndCapsize(name,out ship,out root,out view,out args);
                TestShipObstructionConditions(ship,root,view,args);
                TestShipRecoveryArcs(root,args);
                TestShipUptimeAndFaultIsolation(root,args);
            }
            TestShipOnboardNotCountedInYieldTimer();
            TestShipCapsizeLoggingHysteresis();
            TestShipFailureWaterQueryIsolation();
            TestBoatDestroyedTelemetry();
        }
    }
}
