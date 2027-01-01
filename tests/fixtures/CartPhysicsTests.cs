using System;
using UnityEngine;
using HarmonyLib;

namespace UnityEngine
{
    class MonoBehaviour : Component {}
    class DefaultExecutionOrder : Attribute { public DefaultExecutionOrder(int order){} }
    partial struct Vector3
    {
        public static Vector3 zero;
        public static Vector3 operator +(Vector3 a,Vector3 b){return new Vector3(a.x+b.x,a.y+b.y,a.z+b.z);}
        public static Vector3 operator -(Vector3 a,Vector3 b){return new Vector3(a.x-b.x,a.y-b.y,a.z-b.z);}
    }
    partial struct Quaternion
    {
        public bool reversed;
        public float bank;
        public static Quaternion Inverse(Quaternion q){q.bank=-q.bank;return q;}
        public static Vector3 operator *(Quaternion q,Vector3 v){
            if(q.reversed)return new Vector3(-v.x,v.y,-v.z);
            double a=q.bank*Math.PI/180;
            return new Vector3((float)(v.x*Math.Cos(a)-v.y*Math.Sin(a)),(float)(v.x*Math.Sin(a)+v.y*Math.Cos(a)),v.z);
        }
    }
    partial class Rigidbody : Component
    {
        public bool useGravity=true,isKinematic;
        public Vector3 centerOfMass,position,linearVelocity,angularVelocity;
        public Quaternion rotation;
        public float angularDamping,mass;
        public Vector3 GetPointVelocity(Vector3 target){return linearVelocity;}
    }
    struct SoftJointLimitSpring { public float spring,damper; }
    class ConfigurableJoint : Component
    {
        public Rigidbody connectedBody;
        public SoftJointLimitSpring linearLimitSpring;
    }
}
class Vagon : Component,Interactable
{
    public Container m_container;
    public bool attached;
    public Player puller;
    public bool InUse(){return attached||m_container.busy;}
    public bool IsAttached(){return puller!=null;}
    public bool IsAttached(Player character){return puller==character;}
    public float m_spring=100,m_springDamping=10;
    public Rigidbody[] m_wheels;
}
partial class Floating : Component {}

namespace ValheimQoL
{
    public static partial class WorldTests
    {
        static Rigidbody Wheel(Rigidbody root,float x)
        {
            var go=new GameObject();
            var body=go.AddComponent<Rigidbody>();
            body.position=new Vector3(x,0,0);
            go.AddComponent<ConfigurableJoint>().connectedBody=root;
            return body;
        }

        static void CartPhysics()
        {
            var t=typeof(CartHandling);
            var go=new GameObject();
            var cart=go.AddComponent<Vagon>();
            var root=go.AddComponent<Rigidbody>();
            var view=go.AddComponent<ZNetView>();
            var hitch=go.AddComponent<ConfigurableJoint>();
            var floating=go.AddComponent<Floating>();
            Call(t,"Setup",cart,view,root);
            Check(!go.GetComponent<CartAxle>(),"incomplete cart ignored");
            var a=Wheel(root,-1);var b=Wheel(root,1);
            b.useGravity=false;
            cart.m_wheels=new[]{a,b};
            Plugin.CartHandling=false;
            Call(t,"Setup",cart,view,root);
            Check(!go.GetComponent<CartAxle>(),"off switch");
            Plugin.CartHandling=true;
            a.isKinematic=true;
            Call(t,"Setup",cart,view,root);
            Check(!go.GetComponent<CartAxle>(),"custom kinematic wheels ignored");
            a.isKinematic=false;
            Call(t,"Setup",cart,view,root);
            Call(t,"Setup",cart,view,root);
            var axle=go.GetComponent<CartAxle>();
            Check(axle && root.centerOfMass.y==-0.12f && root.angularDamping==0.45f,"one stability adjustment");
            view.data.owner=2;
            Call(t,"Hitch",cart,hitch,view);
            Check(hitch.linearLimitSpring.spring==0,"remote hitch untouched");
            view.data.owner=1;
            Call(t,"Hitch",cart,hitch,view);
            Call(t,"Hitch",cart,hitch,view);
            Check(hitch.linearLimitSpring.spring==225 && hitch.linearLimitSpring.damper==15,"hitch does not compound");
            var tick=AccessTools.Method(typeof(CartAxle),"FixedUpdate");
            root.position=new Vector3(10,0,0);
            root.rotation=new Quaternion{reversed=true};
            root.linearVelocity=new Vector3(0,0,2);
            tick.Invoke(axle,null);
            Check(a.position.x==-1 && a.useGravity,"owner simulation untouched");
            view.data.owner=2;
            tick.Invoke(axle,null);
            Check(!a.useGravity && a.position.x==11 && b.position.x==9,"remote axle follows rotation");
            a.position.x+=0.04f;
            tick.Invoke(axle,null);
            Check(a.position.x>11,"small suspension motion allowed");
            view.data.owner=1;
            tick.Invoke(axle,null);
            Check(a.position.x==11 && a.useGravity && !b.useGravity &&
                a.linearVelocity.z==2 && b.linearVelocity.z==2,"handoff momentum and gravity");
            view.data.owner=0;
            tick.Invoke(axle,null);
            b.isKinematic=true;
            tick.Invoke(axle,null);
            Check(a.useGravity && !b.useGravity,"suspended physics restores wheel state");
            b.isKinematic=false;
            tick.Invoke(axle,null);
            AccessTools.Method(typeof(CartAxle),"OnDisable").Invoke(axle,null);
            Check(a.useGravity && !b.useGravity,"disable restores wheel state");
            var args=new object[]{floating,null};
            Call(t,"BeforeLift",args);
            view.data.owner=1;
            floating.transform.position.y=1;
            Call(t,"AfterLift",args);
            Check(root.position.x==10,"ordinary terrain checks do not teleport carts");
            view.data.owner=0;
            floating.transform.position.y=3;
            Call(t,"AfterLift",args);
            Check(root.position.x==10,"remote recovery ignored");
            view.data.owner=1;
            Call(t,"AfterLift",args);
            Check(root.position.y==3 && a.position.y==3 && b.position.y==3 &&
                a.linearVelocity.z==0 && root.linearVelocity.z==0,"whole assembly recovered");

            // Proximity co-op mass scaling: 2 players = 50%, 3 = 33%, 4 = 25%.
            root.position=new Vector3(10,0,0);
            var h1=new GameObject("H1").AddComponent<Player>();
            var h2=new GameObject("H2").AddComponent<Player>();
            var h3=new GameObject("H3").AddComponent<Player>();
            h1.transform.position=new Vector3(8,0,0);
            h2.transform.position=new Vector3(12,0,0);
            h3.transform.position=new Vector3(10,0,-2);
            Player.allPlayers.Clear();
            Player.allPlayers.Add(player);
            Player.allPlayers.Add(h1);

            // Unhitched cart stays at 100% mass.
            var massArgs=new object[]{cart,300f};
            Call(t,"ScaleMass",massArgs);
            Check(Mathf.Approximately((float)massArgs[1],300f),"solo or unhitched mass unchanged");
            tick.Invoke(axle,null);
            Check(root.mass==0,"unhitched cart does not lighten");

            // Hitch puller: 2 players -> 50% (150 total = 50 per body).
            cart.puller=player;
            tick.Invoke(axle,null);
            Check(Mathf.Approximately(root.mass,50f) && Mathf.Approximately(a.mass,50f) && Mathf.Approximately(b.mass,50f),"2 players = 50% mass");
            massArgs[1]=300f;
            Call(t,"ScaleMass",massArgs);
            Check(Mathf.Approximately((float)massArgs[1],150f),"SetMass prefix divides by 2");

            // 3 players -> 33.3% (100 total = 33.33 per body).
            Player.allPlayers.Add(h2);
            tick.Invoke(axle,null);
            Check(Mathf.Approximately(root.mass,300f/9f),"3 players = 33% mass");

            // 4 players -> 25% (75 total = 25 per body).
            Player.allPlayers.Add(h3);
            tick.Invoke(axle,null);
            Check(Mathf.Approximately(root.mass,25f),"4 players = 25% mass");

            // Exclusions: dead, swimming, attached, too close (inside bed), too far, too high.
            h1.dead=true;
            h2.transform.position=new Vector3(10.2f,0,0);
            h3.transform.position=new Vector3(10,3,0);
            tick.Invoke(axle,null);
            Check(Mathf.Approximately(root.mass,100f),"excluded helpers restore 100% mass");

            h1.dead=false;
            h2.transform.position=new Vector3(12,0,0);
            h2.swimming=true;
            h3.transform.position=new Vector3(20,0,0);
            tick.Invoke(axle,null);
            Check(Mathf.Approximately(root.mass,50f),"only valid close helper counts");

            // Disabled cart handling restores vanilla mass.
            Plugin.CartHandling=false;
            massArgs[1]=300f;
            Call(t,"ScaleMass",massArgs);
            Check(Mathf.Approximately((float)massArgs[1],300f),"disabled cart handling uses vanilla mass");
            tick.Invoke(axle,null);
            Check(Mathf.Approximately(root.mass,100f),"disabled cart handling restores full mass");
            Plugin.CartHandling=true;
            Player.allPlayers.Clear();

            view.data=null;
            tick.Invoke(axle,null);
        }
    }
}
