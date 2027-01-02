using System;
using UnityEngine;

class Fireplace : Component
{
    public bool m_canRefill=true,m_infiniteFuel,m_canTurnOff,reject,fail;
    public float m_maxFuel=4,m_holdRepeatInterval=0.2f;
    public ItemDrop m_fuelItem;
    private void RPC_AddFuel(long sender)
    {
        if (fail) throw new InvalidOperationException();
        var view=GetComponent<ZNetView>();
        if (!reject && view.IsOwner() && view.data.fuel<m_maxFuel) view.data.fuel++;
    }
}

namespace ValheimQoL
{
    public static partial class WorldTests
    {
        static bool UseFire(Fireplace fire,bool held=false,bool alt=false)
        {
            object[] args={fire,player,held,alt,fire.GetComponent<ZNetView>(),0f,false};
            bool vanilla=(bool)Call(typeof(FuelFromChests),"Interact",args);
            return vanilla;
        }

        static void TestRefuelBasicAndGates(Fireplace fire,ZNetView view,Container chest,ItemDrop.ItemData resin)
        {
            Check(UseFire(fire),"no storage uses vanilla");
            BuildChests.nearby.Add(chest);
            resin.m_equipped=true;
            Check(UseFire(fire) && resin.m_stack==5,"no usable fuel");
            resin.m_equipped=false;
            TestVanillaRefuel(fire,view);
            var carried=Add(player.inventory,"Resin",1,2,1);
            Check(UseFire(fire) && resin.m_stack==5,"backpack first");
            player.inventory.RemoveItem(carried,1);
            Check(UseFire(fire,true),"held repeat gating");
            Check(!UseFire(fire) && resin.m_stack==4 && view.data.fuel==1,"one item per interaction");
            fire.m_canTurnOff=true;
            Check(UseFire(fire) && resin.m_stack==4,"toggle preserved");
            Check(!UseFire(fire,false,true) && resin.m_stack==3,"alternate refill");
            fire.m_canTurnOff=false;
            view.data.fuel=3.1f;
            Check(UseFire(fire) && resin.m_stack==3,"rounded full");
            view.data.fuel=0;
            fire.m_infiniteFuel=true;
            Check(UseFire(fire),"infinite fire");
            fire.m_infiniteFuel=false;
        }

        static void TestVanillaRefuel(Fireplace fire,ZNetView view)
        {
            int denied=Seen(DiagEvent.AccessDenied);
            fire.transform.position=new Vector3(100,0,0);
            var piece=fire.GetComponent<Piece>();
            piece.placed=false;
            Check(UseFire(fire),"world fire");
            piece.placed=true;
            view.data.fuel=3.1f;
            Check(UseFire(fire),"rounded full fire");
            view.data.fuel=1;fire.m_canTurnOff=true;
            Check(UseFire(fire),"toggle fire");
            view.data.fuel=0;fire.m_canTurnOff=false;
            var carried=Add(player.inventory,"Resin",1,2,1);
            Check(UseFire(fire) && Seen(DiagEvent.AccessDenied)==denied,"vanilla access noise");
            player.inventory.RemoveItem(carried,1);
            Check(UseFire(fire) && Seen(DiagEvent.AccessDenied)==denied+1,"real fuel denial");
            fire.transform.position=new Vector3();
        }

        static void TestRefuelOwnershipAndRetry(Type type,GameObject go,Fireplace fire,ZNetView view,Container chest,ZNetView owner,ItemDrop.ItemData resin)
        {
            owner.data.owner=2;view.data.owner=2;
            Check(!UseFire(fire) && view.requests==1,"wait for owners");
            Check(!UseFire(fire) && view.requests==1,"duplicate request");
            Call(type,"Retry",player);
            Time.unscaledTime+=0.3f;
            Call(type,"Retry",player);
            Check(view.requests==2,"retry re-requests remote fireplace ownership");
            view.data.owner=0;
            Time.unscaledTime+=0.3f;
            Call(type,"Retry",player);
            Check(view.IsOwner(),"retry claims unowned fireplace");
            Call(type,"OnNetDestroy",new ZNet());
            Check(HarmonyLib.AccessTools.Field(type,"waiting").GetValue(null)==fire,"foreign net destroy keeps pending refuel");
            Call(type,"OnNetDestroy",ZNet.instance);
            Check(HarmonyLib.AccessTools.Field(type,"waiting").GetValue(null)==null,"active net destroy resets pending refuel");
            owner.data.owner=2;view.data.owner=2;
            Check(!UseFire(fire),"re-enter waiting refuel");
            owner.data.owner=1;view.data.owner=1;owner.data.DataRevision=1;
            Call(type,"Retry",player);
            Check(resin.m_stack==3,"stale revision");
            owner.data.DataRevision=0;
            Call(type,"Retry",player);Call(type,"Retry",player);
            Check(resin.m_stack==2 && view.data.fuel==1,"one deferred debit");
            owner.data.DataRevision=2;
            UseFire(fire);
            chest.busy=true;owner.data.DataRevision=0;
            int denied=Seen(DiagEvent.AccessDenied);
            Call(type,"Retry",player);
            Check(resin.m_stack==2 && view.data.fuel==1,"newly busy chest");
            Check(Seen(DiagEvent.AccessDenied)==denied+1 && Diagnostics.samples[DiagEvent.AccessDenied][0]==4,"single fuel source denial");
            chest.busy=false;
            owner.data.owner=2;
            UseFire(fire);player.hover=null;Call(type,"Retry",player);
            player.hover=go;UseFire(fire);Time.unscaledTime+=3;Call(type,"Retry",player);
            var timeout=Diagnostics.samples[DiagEvent.AccessTimeout];
            Check(timeout[0]==4 && timeout[1]==owner.data.GetPrefab() && timeout[2]>=2999 && timeout[3]==1,"fuel owner timeout");
            owner.data.owner=1;Call(type,"Retry",player);
            Check(resin.m_stack==2,"look away or timeout");
        }

        static void TestRefuelRefunds(Type type,Fireplace fire,ZNetView view,ZNetView owner,Inventory bag)
        {
            fire.reject=true;view.data.owner=0;
            UseFire(fire);
            Check(bag.CountItems("Resin",-1,true)==2 && view.data.fuel==1,"refund on rejection");
            fire.fail=true;UseFire(fire);
            Check(Diagnostics.samples[DiagEvent.DepositFailure][0]==3,"refuel failure stage");
            Check(bag.CountItems("Resin",-1,true)==2 && view.data.fuel==1,"refund on handler exception");
            owner.data.owner=2;
            UseFire(fire);
            owner.data.owner=1;
            Call(type,"Retry",player);
            Check(bag.CountItems("Resin",-1,true)==2 && view.data.fuel==1,"refund after transfer exception");
        }

        static void Refuel()
        {
            var type=typeof(FuelFromChests);
            var go=new GameObject("torch");
            go.AddComponent<Piece>();
            var fire=go.AddComponent<Fireplace>();
            var view=go.AddComponent<ZNetView>();
            Call(type,"Register",fire,view);
            var box=new GameObject("chest");
            var chest=box.AddComponent<Container>();
            var owner=chest.m_nview=box.AddComponent<ZNetView>();
            var bag=chest.inventory;
            var resin=Add(bag,"Resin",0,0,5);
            fire.m_fuelItem=resin.m_dropPrefab.GetComponent<ItemDrop>();
            player.hover=go;
            TestRefuelBasicAndGates(fire,view,chest,resin);
            TestRefuelOwnershipAndRetry(type,go,fire,view,chest,owner,resin);
            TestRefuelRefunds(type,fire,view,owner,bag);
            BuildChests.nearby.Clear();player.hover=null;
        }
    }
}
