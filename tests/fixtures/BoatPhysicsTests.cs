using System;
using UnityEngine;

namespace UnityEngine
{
    partial struct Vector3
    {
        public static Vector3 right=new Vector3(1,0,0),up=new Vector3(0,1,0),forward=new Vector3(0,0,1);
        public float magnitude {get{return (float)Math.Sqrt(sqrMagnitude);}}
        public Vector3 normalized {get{return this*(1f/magnitude);}}
        public static Vector3 Cross(Vector3 a,Vector3 b){return new Vector3(a.y*b.z-a.z*b.y,a.z*b.x-a.x*b.z,a.x*b.y-a.y*b.x);}
        public static float Dot(Vector3 a,Vector3 b){return a.x*b.x+a.y*b.y+a.z*b.z;}
        public static Vector3 ProjectOnPlane(Vector3 v,Vector3 n){return v-n*Dot(v,n);}
        public static Vector3 operator *(Vector3 v,float f){return new Vector3(v.x*f,v.y*f,v.z*f);}
        public static Vector3 Lerp(Vector3 a,Vector3 b,float t){return a+(b-a)*t;}
    }
    // Only the roll axis is needed by the deterministic clearance tests.
    partial struct Quaternion
    {
        public static Quaternion identity;
        public static Quaternion LookRotation(Vector3 heading,Vector3 up){return new Quaternion();}
        public static Quaternion AngleAxis(float angle,Vector3 axis){return new Quaternion{bank=angle};}
        public static Quaternion operator *(Quaternion a,Quaternion b){return new Quaternion{bank=a.bank+b.bank};}
        public void ToAngleAxis(out float angle,out Vector3 axis){angle=bank<0?360+bank:bank;axis=Vector3.forward;}
    }
    enum ForceMode {Acceleration}
    enum QueryTriggerInteraction {Ignore}
    struct Bounds {public Vector3 center,extents;}
    class Collider:Component
    {
        public bool enabled=true,isTrigger;
        public Rigidbody attachedRigidbody;
        public Bounds bounds=new Bounds{extents=Vector3.right};
    }
    partial class Rigidbody
    {
        public Vector3 torque;
        public void AddTorque(Vector3 t,ForceMode mode){torque=t;}
        public void GetComponentsInChildren<T>(bool inactive,System.Collections.Generic.List<T> result) where T:class {
            result.Clear();result.Add(gameObject.GetComponent<T>());
        }
    }
    struct RaycastHit { public Collider collider; public Vector3 point; }
    static class Physics
    {
        public static RaycastHit aim;
        public static bool Raycast(Vector3 p,Vector3 d,out RaycastHit hit,float range,int mask){hit=aim;return hit.collider;}
        public static Collider obstacle;
        public static bool saturated,fail;
        public static int OverlapSphereNonAlloc(Vector3 p,float r,Collider[] dst,int layers,QueryTriggerInteraction mode){
            if(fail){dst[0]=new GameObject("partial").AddComponent<Collider>();throw new InvalidOperationException();}
            if(saturated)return dst.Length;
            if(!obstacle)return 0;
            dst[0]=obstacle;return 1;
        }
        public static bool GetIgnoreLayerCollision(int a,int b){return false;}
        public static bool ComputePenetration(Collider a,Vector3 p,Quaternion r,Collider b,Vector3 p2,Quaternion r2,
            out Vector3 v,out float d){
            v=Vector3.up;d=1;
            return b.name=="dock" || (b.name=="starboard" && r.bank>70 && r.bank<110);
        }
    }
}
static class Utils {public static string GetPrefabName(GameObject go){return go.name;}}
class WaterVolume {}
partial class Floating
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
    public bool occupied;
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

        static void ShipPhysics()
        {
            foreach(var name in new[]{"Karve","Raft","VikingShip","VikingShip_Ashlands"}){
                var go=new GameObject(name);
                var ship=go.AddComponent<Ship>();
                var root=go.AddComponent<Rigidbody>();
                var view=go.AddComponent<ZNetView>();
                go.AddComponent<Collider>().attachedRigidbody=root;
                var args=new object[]{ship,0.125f,view,root,Ship.Speed.Full,1f,0.5f};
                Check(StepShip(args,1),"unregistered vessel");
                Call(typeof(BoatPhysics),"Register",ship,view);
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
        }
    }
}
