using UnityEngine;
using HarmonyLib;

class Vagon : Component,Interactable
{
    public Container m_container;
    public ConfigurableJoint m_attachJoin;
    public bool attached;
    public bool InUse(){return attached||(m_container&&m_container.busy);}
    public float m_spring=100,m_springDamping=10,m_baseMass=50,m_itemWeightMassFactor=2;
    public Rigidbody[] m_wheels;
}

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

        static void TestCartSetupAndHitch(System.Type t,out GameObject go,out Vagon cart,out Rigidbody root,
            out ZNetView view,out ConfigurableJoint hitch,out Floating floating,out Rigidbody a,out Rigidbody b,out CartAxle axle)
        {
            go=new GameObject();
            cart=go.AddComponent<Vagon>();
            root=go.AddComponent<Rigidbody>();
            view=go.AddComponent<ZNetView>();
            hitch=go.AddComponent<ConfigurableJoint>();
            floating=go.AddComponent<Floating>();
            Call(t,"Setup",cart,view,root);
            Check(!go.GetComponent<CartAxle>() && Diagnostics.samples[DiagEvent.CartUnsupported][0]==2 &&
                Diagnostics.samples[DiagEvent.CartUnsupported][1]==0,"incomplete cart emits CartUnsupported(2, 0)");
            root.isKinematic=true;
            Call(t,"Setup",cart,view,root);
            Check(Diagnostics.samples[DiagEvent.CartUnsupported][0]==1,"kinematic chassis emits CartUnsupported(1)");
            root.isKinematic=false;
            a=Wheel(root,-1);b=Wheel(root,1);
            b.useGravity=false;
            cart.m_wheels=new[]{a,a};
            Call(t,"Setup",cart,view,root);
            Check(Diagnostics.samples[DiagEvent.CartUnsupported][0]==3 &&
                Diagnostics.samples[DiagEvent.CartUnsupported][1]==2,"duplicate wheel emits CartUnsupported(3, 2)");
            var looseWheel=new GameObject().AddComponent<Rigidbody>();
            cart.m_wheels=new[]{a,looseWheel};
            Call(t,"Setup",cart,view,root);
            Check(Diagnostics.samples[DiagEvent.CartUnsupported][0]==5,"missing wheel joint emits CartUnsupported(5)");
            cart.m_wheels=new[]{a,b};
            Plugin.CartHandling=false;
            Call(t,"Setup",cart,view,root);
            Check(!go.GetComponent<CartAxle>(),"off switch");
            Plugin.CartHandling=true;
            a.isKinematic=true;
            Call(t,"Setup",cart,view,root);
            Check(!go.GetComponent<CartAxle>() && Diagnostics.samples[DiagEvent.CartUnsupported][0]==4,"custom kinematic wheels emit CartUnsupported(4)");
            a.isKinematic=false;
            Call(t,"Setup",cart,view,root);
            Call(t,"Setup",cart,view,root);
            axle=go.GetComponent<CartAxle>();
            Check(axle && root.centerOfMass.y==-0.12f && root.angularDamping==0.45f,"one stability adjustment");
            view.data.owner=2;
            Call(t,"Hitch",cart,hitch,view);
            Check(hitch.linearLimitSpring.spring==0,"remote hitch untouched");
            view.data.owner=1;
            Call(t,"Hitch",cart,hitch,view);
            Call(t,"Hitch",cart,hitch,view);
            Check(hitch.linearLimitSpring.spring==225 && hitch.linearLimitSpring.damper==15,"hitch does not compound");
        }

        static void TestCartAxleHandoff(Rigidbody root,ZNetView view,Rigidbody a,Rigidbody b,CartAxle axle,System.Reflection.MethodInfo tick)
        {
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
            Check(Mathf.Approximately(root.mass,50f/3f) && Mathf.Approximately(a.mass,50f/3f) &&
                Mathf.Approximately(b.mass,50f/3f),"handoff solo stock mass");
        }

        static void TestCartAxleSuspendAndDisable(ZNetView view,Rigidbody a,Rigidbody b,CartAxle axle,System.Reflection.MethodInfo tick)
        {
            view.data.owner=0;
            tick.Invoke(axle,null);
            b.isKinematic=true;
            tick.Invoke(axle,null);
            Check(a.useGravity && !b.useGravity,"suspended physics restores wheel state");
            b.isKinematic=false;
            tick.Invoke(axle,null);
            AccessTools.Method(typeof(CartAxle),"OnDisable").Invoke(axle,null);
            Check(a.useGravity && !b.useGravity,"disable restores wheel state");
        }

        static void TestCartLiftRecovery(System.Type t,Rigidbody root,ZNetView view,Floating floating,Rigidbody a,Rigidbody b)
        {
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
            var rec=Diagnostics.samples[DiagEvent.CartRecovered];
            Check(root.position.y==3 && a.position.y==3 && b.position.y==3 &&
                a.linearVelocity.z==0 && root.linearVelocity.z==0 &&
                rec[0]==300 && rec[1]==50 && rec[2]==1 && rec[3]==0,"whole assembly recovered with CartRecovered payload");
        }

        static void TestCartCoopScalingAndHysteresis(System.Type t,Vagon cart,Rigidbody root,ConfigurableJoint hitch,
            Rigidbody a,Rigidbody b,CartAxle axle,System.Reflection.MethodInfo tick,out Player h1,out Player h2,out Player h3)
        {
            // Proximity co-op mass scaling: 2 players = 50%, 3 = 33%, 4 = 25%.
            root.position=new Vector3(10,0,0);
            var pullerBody=player.GetComponent<Rigidbody>()??player.gameObject.AddComponent<Rigidbody>();
            h1=new GameObject("H1").AddComponent<Player>();
            h2=new GameObject("H2").AddComponent<Player>();
            h3=new GameObject("H3").AddComponent<Player>();
            h1.transform.position=new Vector3(8,0,0);
            h2.transform.position=new Vector3(12,0,0);
            h3.transform.position=new Vector3(10,0,-2);
            Player.allPlayers.Clear();
            Player.allPlayers.Add(player);
            Player.allPlayers.Add(h1);

            // Unhitched cart (and broken joint with null connectedBody) stays at 100% mass with no NRE.
            var massArgs=new object[]{cart,300f};
            Call(t,"ScaleMass",massArgs);
            Check(Mathf.Approximately((float)massArgs[1],300f),"solo or unhitched mass unchanged");
            cart.m_attachJoin=hitch;
            hitch.connectedBody=null;
            tick.Invoke(axle,null);
            Check(Mathf.Approximately(root.mass,50f/3f),"broken attach joint does not NRE or lighten");

            // Hitch puller: 2 players -> 50% (150 total = 50 per body).
            Time.fixedTimeAsDouble=100d;
            hitch.connectedBody=pullerBody;
            int assists=Seen(DiagEvent.CartCoopAssist);
            tick.Invoke(axle,null);
            Check(Mathf.Approximately(root.mass,50f) && Mathf.Approximately(a.mass,50f) && Mathf.Approximately(b.mass,50f),"2 players = 50% mass");
            Check(Seen(DiagEvent.CartCoopAssist)==assists+1 &&
                Diagnostics.samples[DiagEvent.CartCoopAssist][0]==1 &&
                Diagnostics.samples[DiagEvent.CartCoopAssist][1]==2 &&
                Diagnostics.samples[DiagEvent.CartCoopAssist][2]==300 &&
                Diagnostics.samples[DiagEvent.CartCoopAssist][3]==150,"co-op cart assist telemetry recorded with effective mass");
            massArgs[1]=300f;
            Call(t,"ScaleMass",massArgs);
            Check(Mathf.Approximately((float)massArgs[1],150f),"SetMass prefix divides by 2");

            // Rapid transitions within 2s cooldown do not spam CartCoopAssist events.
            Player.allPlayers.Add(h2);
            tick.Invoke(axle,null);
            Check(Mathf.Approximately(root.mass,300f/9f) && Seen(DiagEvent.CartCoopAssist)==assists+1,"3 players = 33% mass and telemetry rate-limited");

            // 4 players -> 25% (75 total = 25 per body) after cooldown elapses.
            Time.fixedTimeAsDouble+=2.5d;
            Player.allPlayers.Add(h3);
            tick.Invoke(axle,null);
            Check(Mathf.Approximately(root.mass,25f) && Seen(DiagEvent.CartCoopAssist)==assists+2,"4 players = 25% mass");

            // Hysteresis band (enter <= 3.0m, exit > 3.35m) prevents boundary oscillation.
            h2.transform.position=new Vector3(13.2f,0,0); // 3.2m: stays helping since already helping
            tick.Invoke(axle,null);
            Check(Mathf.Approximately(root.mass,25f),"hysteresis keeps active helper at 3.2m");
            h2.transform.position=new Vector3(13.5f,0,0); // 3.5m: exits
            tick.Invoke(axle,null);
            Check(Mathf.Approximately(root.mass,300f/9f),"helper exits beyond 3.35m");
            h2.transform.position=new Vector3(13.2f,0,0); // 3.2m: does not re-enter until <= 3.0m
            tick.Invoke(axle,null);
            Check(Mathf.Approximately(root.mass,300f/9f),"hysteresis prevents re-entry at 3.2m");
        }

        static void TestCartHelperExclusions(Rigidbody root,CartAxle axle,System.Reflection.MethodInfo tick,Player h1,Player h2,Player h3)
        {
            // Exclusions: dead, swimming, attached, encumbered, emoting, sitting, teleporting, cart bed (<1.15m), too high.
            h1.dead=true;
            h2.transform.position=new Vector3(10.9f,0,0); // inside cart bed (< 1.15m)
            h3.transform.position=new Vector3(10,3,0);
            tick.Invoke(axle,null);
            Check(Mathf.Approximately(root.mass,100f),"excluded helpers restore 100% mass");

            h1.dead=false;h1.m_animator=h1.gameObject.AddComponent<Animator>();h1.m_animator.encumbered=true;
            h2.transform.position=new Vector3(12,0,0);h2.emoting=true;
            h3.transform.position=new Vector3(10,0,-2);h3.inBed=true;
            tick.Invoke(axle,null);
            Check(Mathf.Approximately(root.mass,100f),"remote animator encumbered, emoting and sleeping helpers excluded");

            h1.m_animator.encumbered=false;h1.m_animator.attachMast=true;
            h2.emoting=false;h2.m_animator=h2.gameObject.AddComponent<Animator>();h2.m_animator.attachDragon=true;
            h3.inBed=false;h3.sitting=true;
            tick.Invoke(axle,null);
            Check(Mathf.Approximately(root.mass,100f),"remote ship steersmen (attach_mast/attach_dragon) and sitting helpers excluded");
            h1.m_animator.attachMast=false;h2.m_animator.attachDragon=false;

            h1.encumbered=true;
            tick.Invoke(axle,null);
            Check(Mathf.Approximately(root.mass,50f),"local encumbered helper excluded while valid h2 counts");

            h1.encumbered=false;h2.swimming=true;h3.sitting=false;h3.teleporting=true;
            tick.Invoke(axle,null);
            Check(Mathf.Approximately(root.mass,50f),"only valid close helper counts");
            h2.swimming=false;h3.teleporting=false;
        }

        static void TestCartCargoRefresh(System.Type t,GameObject go,Vagon cart,Rigidbody root,ZNetView view,
            Rigidbody a,Rigidbody b,CartAxle axle,System.Reflection.MethodInfo tick,Player h1,Player h2,Player h3)
        {
            // Losing ownership or Release() restores full unscaled mass; regaining ownership, Container.Load() and Container.Save() refresh stock mass.
            view.data.owner=2;
            tick.Invoke(axle,null);
            Check(Mathf.Approximately(root.mass,100f) && Mathf.Approximately(a.mass,100f),"losing ownership restores full mass");
            var cargo=go.AddComponent<Container>();
            cargo.m_wagon=cart;
            cart.m_container=cargo;
            cart.m_baseMass=90f;
            view.data.owner=1;
            h2.transform.position=new Vector3(20,0,0);
            h3.transform.position=new Vector3(20,0,0);
            tick.Invoke(axle,null);
            Check(Mathf.Approximately(root.mass,15f),"handoff refreshes base mass from Vagon and applies 2-player assist");
            // When Container.Load populates cargo after handoff, RefreshCartMassOnLoad immediately updates scaled mass.
            for(int k=0;k<15;k++) cargo.inventory.AddItem(new ItemDrop.ItemData()); // +15 weight * 2 = +30 -> 120 total -> 120/(3*2)=20 per body
            Call(t,"RefreshCartMassOnLoad",cargo,true);
            Check(Mathf.Approximately(root.mass,20f) && Mathf.Approximately(a.mass,20f),"Container.Load refreshes stale handoff cart mass");
            // When local owner saves edited cargo, RefreshCartMassOnSave immediately updates scaled mass without 5s lag.
            for(int k=0;k<15;k++) cargo.inventory.AddItem(new ItemDrop.ItemData()); // +15 weight * 2 = +30 -> 150 total -> 150/(3*2)=25 per body
            Call(t,"RefreshCartMassOnSave",cargo);
            Check(Mathf.Approximately(root.mass,25f) && Mathf.Approximately(a.mass,25f),"Container.Save refreshes local owner cart mass immediately");
            TestCartSoloOwnershipRefresh(cart,cargo,root,view,a,b,axle,tick,h1);
        }

        static void TestCartSoloOwnershipRefresh(Vagon cart,Container cargo,Rigidbody root,ZNetView view,
            Rigidbody a,Rigidbody b,CartAxle axle,System.Reflection.MethodInfo tick,Player h1)
        {
            // Solo ownership handoff (haulers stays 1) immediately refreshes cargo Rigidbody mass without waiting 5s for Vagon.UpdateMass.
            h1.transform.position=new Vector3(20,0,0);
            tick.Invoke(axle,null); // now solo at 150/3 = 50
            view.data.owner=2;
            tick.Invoke(axle,null); // remote while another peer empties cargo
            cargo.inventory.GetAllItems().Clear(); // back to empty base mass 90 -> 90/3 = 30
            root.mass=a.mass=b.mass=50f;
            view.data.owner=1;
            tick.Invoke(axle,null);
            Check(Mathf.Approximately(root.mass,30f) && Mathf.Approximately(a.mass,30f) && Mathf.Approximately(b.mass,30f),
                "solo ownership handoff refreshes stale Rigidbody mass immediately");
            // Solo handoff onto a newly loaded cart (empty prefab mass -> loaded cargo mass) also refreshes immediately.
            view.data.owner=2;
            tick.Invoke(axle,null);
            for(int k=0;k<30;k++) cargo.inventory.AddItem(new ItemDrop.ItemData()); // +30*2 = +60 -> 150 total -> 50 per body
            root.mass=a.mass=b.mass=10f;
            view.data.owner=1;
            tick.Invoke(axle,null);
            Check(Mathf.Approximately(root.mass,50f) && Mathf.Approximately(a.mass,50f) && Mathf.Approximately(b.mass,50f),
                "solo ownership handoff onto loaded cart applies cargo mass immediately");
            h1.transform.position=new Vector3(8,0,0);
            tick.Invoke(axle,null);
            cart.m_container=null;
        }

        static void TestCartDisableAndNullPlayers(System.Type t,Vagon cart,Rigidbody root,ZNetView view,CartAxle axle,System.Reflection.MethodInfo tick)
        {
            // Disabled cart handling restores vanilla mass.
            Plugin.CartHandling=false;
            var massArgs=new object[]{cart,300f};
            Call(t,"ScaleMass",massArgs);
            Check(Mathf.Approximately((float)massArgs[1],300f),"disabled cart handling uses vanilla mass");
            tick.Invoke(axle,null);
            Check(Mathf.Approximately(root.mass,100f),"disabled cart handling restores full mass");
            Plugin.CartHandling=true;
            var savedPlayers=Player.allPlayers;
            Player.allPlayers=null;
            tick.Invoke(axle,null);
            Player.allPlayers=savedPlayers;
            Check(Mathf.Approximately(root.mass,100f),"null player list falls back to solo mass");
            cart.m_attachJoin=null;
            Player.allPlayers.Clear();
            view.data=null;
            tick.Invoke(axle,null);
        }

        static void TestCartDetachTelemetry(System.Type t,Vagon cart,Rigidbody root,ZNetView view,ConfigurableJoint hitch)
        {
            var pullerObj=player.gameObject;
            int before=Seen(DiagEvent.CartDetach);
            // Parked cart (no joint and no attached object) from DetachAll ignored.
            Call(t,"RecordDetach",cart,(ConfigurableJoint)null,(GameObject)null,view);
            Check(Seen(DiagEvent.CartDetach)==before,"parked cart detach ignored");
            // Remote owner ignored.
            view.data.owner=2;
            Call(t,"RecordDetach",cart,hitch,pullerObj,view);
            Check(Seen(DiagEvent.CartDetach)==before,"remote cart detach ignored");
            view.data.owner=1;
            // Normal detach with intact joint (reason=1) and speedCm.
            root.linearVelocity=new Vector3(3f,0,4f); // 5 m/s = 500 cm/s
            Call(t,"RecordDetach",cart,hitch,pullerObj,view);
            var d=Diagnostics.samples[DiagEvent.CartDetach];
            Check(Seen(DiagEvent.CartDetach)==before+1 && d[0]==1 && d[1]==150 && d[2]==2 && d[3]==500,"intact joint detach recorded");
            // Already broken joint (reason=2) with NaN speed guarded to 0.
            root.linearVelocity=new Vector3(float.NaN,0,0);
            Call(t,"RecordDetach",cart,(ConfigurableJoint)null,pullerObj,view);
            d=Diagnostics.samples[DiagEvent.CartDetach];
            Check(Seen(DiagEvent.CartDetach)==before+2 && d[0]==2 && d[3]==0,"broken joint detach recorded");
            root.linearVelocity=Vector3.zero;
        }

        static void TestCartCooldownSettledAssist(Rigidbody root,CartAxle axle,System.Reflection.MethodInfo tick,Player h1,Player h2)
        {
            // Settled hauler count inside 2s cooldown (1->2->1) logs once cooldown expires.
            h1.transform.position=new Vector3(20,0,0);
            h2.transform.position=new Vector3(20,0,0);
            Time.fixedTimeAsDouble=200d;
            tick.Invoke(axle,null);
            Time.fixedTimeAsDouble=205d;
            h1.transform.position=new Vector3(8,0,0);
            tick.Invoke(axle,null);
            int before=Seen(DiagEvent.CartCoopAssist);
            Check(Diagnostics.samples[DiagEvent.CartCoopAssist][0]==1 &&
                Diagnostics.samples[DiagEvent.CartCoopAssist][1]==2,"1->2 logged before cooldown");
            Time.fixedTimeAsDouble=205.5d;
            h1.transform.position=new Vector3(20,0,0);
            tick.Invoke(axle,null);
            Check(Mathf.Approximately(root.mass,50f) && Seen(DiagEvent.CartCoopAssist)==before,
                "2->1 inside cooldown updates mass immediately without logging yet");
            Time.fixedTimeAsDouble=207.1d;
            tick.Invoke(axle,null);
            Check(Seen(DiagEvent.CartCoopAssist)==before+1 &&
                Diagnostics.samples[DiagEvent.CartCoopAssist][0]==2 &&
                Diagnostics.samples[DiagEvent.CartCoopAssist][1]==1,"settled 1 hauler logged once cooldown expires");
            Time.fixedTimeAsDouble=210d;
            tick.Invoke(axle,null);
            Check(Seen(DiagEvent.CartCoopAssist)==before+1,"settled hauler count not logged twice");
            // 1->2->3->2 inside cooldown returns to lastLoggedHaulers without emitting a bogus (2,2) event.
            h1.transform.position=new Vector3(8,0,0);
            tick.Invoke(axle,null);
            int beforeOsc=Seen(DiagEvent.CartCoopAssist);
            Time.fixedTimeAsDouble=210.5d;
            h2.transform.position=new Vector3(12,0,0);
            tick.Invoke(axle,null);
            Time.fixedTimeAsDouble=211.0d;
            h2.transform.position=new Vector3(20,0,0);
            tick.Invoke(axle,null);
            Time.fixedTimeAsDouble=213.0d;
            tick.Invoke(axle,null);
            Check(Seen(DiagEvent.CartCoopAssist)==beforeOsc,"returning to lastLoggedHaulers within cooldown emits no no-op event");
        }

        static void TestCartMissingFieldGetter(Vagon cart)
        {
            var getter=(System.Func<Vagon,ConfigurableJoint>)AccessTools.Method(typeof(CartAxle),"MakeGetter")
                .MakeGenericMethod(typeof(Vagon),typeof(ConfigurableJoint))
                .Invoke(null,new object[]{"m_missingField"});
            Check(getter(cart)==null,"missing field MakeGetter returns safe default");
        }

        static void CartPhysics()
        {
            var t=typeof(CartHandling);
            GameObject go;Vagon cart;Rigidbody root,a,b;ZNetView view;ConfigurableJoint hitch;Floating floating;CartAxle axle;
            TestCartSetupAndHitch(t,out go,out cart,out root,out view,out hitch,out floating,out a,out b,out axle);
            var tick=AccessTools.Method(typeof(CartAxle),"FixedUpdate");
            TestCartAxleHandoff(root,view,a,b,axle,tick);
            TestCartAxleSuspendAndDisable(view,a,b,axle,tick);
            TestCartLiftRecovery(t,root,view,floating,a,b);
            Player h1,h2,h3;
            TestCartCoopScalingAndHysteresis(t,cart,root,hitch,a,b,axle,tick,out h1,out h2,out h3);
            TestCartHelperExclusions(root,axle,tick,h1,h2,h3);
            TestCartCargoRefresh(t,go,cart,root,view,a,b,axle,tick,h1,h2,h3);
            TestCartDetachTelemetry(t,cart,root,view,hitch);
            TestCartCooldownSettledAssist(root,axle,tick,h1,h2);
            TestCartMissingFieldGetter(cart);
            TestCartDisableAndNullPlayers(t,cart,root,view,axle,tick);
        }
    }
}
