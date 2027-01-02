using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using Kind=ItemDrop.ItemData.ItemType;

namespace ValheimQoL
{
    public static partial class WorldTests
    {
        static object Slot(string key,params object[] args){return Call(typeof(Slots),key,args);}
        static object Storage(string key,params object[] args){return Call(typeof(SlotStorage),key,args);}
        static object UI(string key,params object[] args){return Call(typeof(SlotUI),key,args);}
        static void InventoryTests(Plugin plugin){
            var bag=player.inventory=new Inventory();
            var outOfBounds=Add(bag,"Wood",0,4);
            Storage("Spawn",player);
            Check(!SlotStorage.Active(bag),"out-of-bounds item blocks slot extension");
            bag.GetAllItems().Remove(outOfBounds);
            player.rows="5";Storage("Spawn",player);
            Check(!SlotStorage.Active(bag),"custom inventory preserved");
            var rowItem=new Trader.TradeItem{m_incrementKey="invrows"};
            var normalItem=new Trader.TradeItem{m_incrementKey="other"};
            Check((bool)Storage("BlockRowUpgrade",rowItem),"row upgrade allowed when slots inactive");
            player.rows="4";Storage("Watch",player);Storage("Spawn",player);
            Check(SlotStorage.Active(bag)&&!(bool)Storage("KeepRows",player),"extended inventory");
            Check(!(bool)Storage("BlockRowUpgrade",rowItem)&&
                (bool)Storage("BlockRowUpgrade",normalItem)&&
                (bool)Storage("BlockRowUpgrade",(object)null),"row upgrade blocked while extended slots active");
            var helmet=Add(bag,"Helmet",2,1,1,Kind.Helmet);
            var ammo=Add(bag,"Arrow",0,2,8,Kind.Ammo);
            Add(bag,"Wood",1,1,2);
            helmet.m_equipped=true;
            Slot("Equipped",player);Slot("EquipmentChanged",player);
            AccessTools.Method(typeof(Plugin),"LateUpdate").Invoke(plugin,null);
            Check(helmet.m_gridPos==new Vector2i(0,4)&&ammo.m_gridPos==new Vector2i(1,5),"gear and ammo placement");

            var gui=InventoryGui.instance=new GameObject().AddComponent<InventoryGui>();
            var grid=gui.m_playerGrid=new GameObject().AddComponent<InventoryGrid>();
            grid.bag=bag;grid.m_gridRoot=grid.gameObject.transform;gui.m_player=gui.gameObject.transform;
            Check(Slots.CanDrop(grid,bag,ammo,new Vector2i(3,1)),"ordinary empty destination");
            Check((bool)Slot("StartSelection",gui,grid,new Vector2i(3,1),ammo,bag),"begin legal move");
            Check(!(bool)Slot("BeforeDrop",grid,bag,ammo,helmet.m_gridPos),"invalid gear swap");
            Check(!(bool)Slot("StartSelection",gui,grid,helmet.m_gridPos,helmet,bag),"cancel same cell");
            helmet.m_equipped=false;
            Slot("AfterDrop",grid,helmet.m_gridPos,true);Slot("FinishSelection",(object)null);
            Check(helmet.m_equipped,"equip after drop");
            Slot("RememberItem",bag,ammo);
            object[] find={bag,true,new Vector2i()};
            Check(!(bool)Slot("FindSpace",find)&&((Vector2i)find[2]).y==5,"find next ammo cell");
            Slot("FindSpace",find);
            Check(((Vector2i)find[2]).y==0,"clear earlier incoming item");
            object[] count={bag,0};Slot("EmptySlots",count);
            Check((int)count[1]==31,"empty backpack space");
            object[] room={bag,false};Slot("HasSpace",room);
            Check((bool)room[1],"ordinary space");
            object[] add={bag,ammo,5000,true};Slot("CanAdd",add);
            Check(!(bool)add[3],"cannot overflow stacks");

            var extra=ammo.Clone();extra.m_gridPos=new Vector2i(7,5);
            object[] recovery={bag,"Arrow",1,0f,extra};
            Slot("RecoveryStack",recovery);
            Check(recovery[4]==ammo,"exclude recovery column");
            var grave=new GameObject().AddComponent<Container>();
            grave.gameObject.AddComponent<TombStone>();
            var displaced=Add(grave.inventory,"Coal",1,1,4);
            Check(GraveRecovery.Fits(bag,grave.inventory,true)&&grave.inventory.ContainsItem(displaced),
                "grave item gets an alternate cell without mutation");
            var invalidPos=Add(bag,"Coal",-1,0,1);
            Check(!GraveRecovery.Fits(bag,grave.inventory,true),"negative bag coordinate fails grave recovery safely");
            bag.GetAllItems().Remove(invalidPos);
            grave.inventory.GetAllItems().Clear();
            var legacy=Add(bag,"Coal",7,5,3);
            Slots.Refresh(player);
            Check(legacy.m_gridPos.y<4,"legacy material moves to backpack");
            bag.GetAllItems().Remove(legacy);
            object[] height={grave,4};Storage("Grave",height);
            Check((int)height[1]==6,"grave supports six rows");
            object[] fit={player,grave,false};Slot("GraveFit",fit);
            Check((bool)fit[2],"empty grave fits");
            player.weight=0;Slot("GraveFit",fit);
            Check(!(bool)fit[2],"weight preserved");player.weight=300;
            object[] take={bag,null};Slot("BeginTake",take);
            Check(!(bool)Slot("TakeAt",bag,helmet,7,5),"take-all rejects recovery slot");
            Slot("EndTake",take[1]);
            Check((bool)Slot("TakeAt",bag,helmet,7,5),"normal save load unaffected");
            Check(!(bool)Slot("MoveAt",bag,ammo,0,4),"invalid move");
            object[] redirect={bag,extra,helmet.m_gridPos,false};
            Check(!(bool)Slot("AddAt",redirect)&&(bool)redirect[3],"invalid add redirected");
            bag.GetAllItems().Remove(extra);
            LayoutTests(grid);
            PersistenceTests(bag);
            TransferTests();
        }
        static void PreviewTest(){
            var net=ZNet.instance;
            int warnings=Seen(DiagEvent.SlotDeferred);
            ZNet.instance=null;Storage("Restore",player);ZNet.instance=net;
            Check(player.message==null && Seen(DiagEvent.SlotDeferred)==warnings,"preview warning");
        }
        static void PersistenceTests(Inventory bag){
            const string key="avidianity.slots.v1";
            object[] begin={player,null};Storage("Begin",begin);
            var bytes=new ZPackage();
            Check(!(bool)Storage("Split",bag,bytes),"inventory split");
            var saved=player.m_customData[key];
            Check(SlotSnapshot.Decode(saved).Count==2,"saved extra slots");
            try{Storage("Split",bag,null);}catch(System.IO.IOException){}
            Check(Diagnostics.events.Contains(DiagEvent.InventoryFailure),"failed save reported");
            Storage("End",begin[1]);Check((bool)Storage("Split",bag,bytes),"save context released");
            var restored=player.inventory=new Inventory();
            restored.Load(new ZPackage(bytes.GetArray()));
            ZNetView.m_forceDisableInit=false;
            Check(restored.NrOfItems()==1,"vanilla payload contains only backpack");
            Inventory.corrupt=true;
            Storage("Restore",player);Inventory.corrupt=false;
            Check(!SlotStorage.Active(restored)&&player.m_customData[key]==saved&&restored.NrOfItems()==1,"failed validation leaves inventory intact");
            player.message=null;player.rows="5";
            PreviewTest();
            Storage("Restore",player);player.rows="4";
            Check(Diagnostics.samples[DiagEvent.SlotDeferred].SequenceEqual(new[]{2,2}),"stored count preserved");
            player.m_customData[key]="invalid";player.rows="5";Storage("Restore",player);player.rows="4";
            Check(Diagnostics.samples[DiagEvent.SlotDeferred].SequenceEqual(new[]{2,0}),"corrupt deferred count");
            player.m_customData[key]=saved;
            Check(player.message!=null&&player.message.Contains("safely in save data")&&player.m_customData[key]==saved,"deferred restore notifies player without discarding slots");
            Check(!(bool)Storage("BlockRowUpgrade",new Trader.TradeItem{m_incrementKey="invrows"}),"row upgrade blocked while un-restored slot data exists");
            var parts=saved.Split(':');parts[1]="invalid";player.m_customData[key]=string.Join(":",parts);
            Storage("Restore",player);
            Check(SlotStorage.Active(restored)&&restored.NrOfItems()==3&&!player.m_customData.ContainsKey(key),"backup recovered");
            Check(!ZNetView.m_forceDisableInit && Diagnostics.events.Contains(DiagEvent.SlotBackup),"init guard and backup diagnostics");
            var empty=player.inventory=new Inventory();Storage("Restore",player);
            Storage("Begin",begin);Storage("Split",empty,new ZPackage());Storage("End",begin[1]);
            Check(!player.m_customData.ContainsKey(key),"empty slots leave no record");
            for(int i=0;i<32;i++)Add(empty,"Wood",i%8,i/8);
            var gear=Add(empty,"Helmet",0,4);
            Check(!(bool)Slot("CheckUpgrade",player,gear),"full backpack upgrade blocked");
        }
        static void TransferTests(){
            var t=typeof(InventoryDiagnostics);
            var bag=player.inventory;var grave=new Inventory("",null,8,6);
            object[] death={grave,bag,null};
            Call(t,"BeforeDeath",death);
            grave.GetAllItems().AddRange(bag.GetAllItems());bag.GetAllItems().Clear();
            int timings=Seen(DiagEvent.GraveTiming);
            Call(t,"AfterDeath",death);Call(t,"EndDeath",death[2],null);
            Check(Seen(DiagEvent.GraveTiming)==timings+1,"death timing");
            object[] take={bag,grave,null};
            Call(t,"BeforeTake",take);
            bag.GetAllItems().AddRange(grave.GetAllItems());grave.GetAllItems().Clear();
            Call(t,"AfterTake",take);Call(t,"EndTake",take[2],null);
            Check(Seen(DiagEvent.GraveTiming)==timings+1,"ordinary chest timing");
            Check(Diagnostics.events.Contains(DiagEvent.InventoryDeath)&&Diagnostics.events.Contains(DiagEvent.InventoryTake),"death and recovery audited");
            Check(!Diagnostics.events.Contains(DiagEvent.InventoryIntegrity),"consistent transfers");
            var box=new GameObject().AddComponent<Container>();
            box.gameObject.AddComponent<TombStone>();
            Call(t,"TrackGrave",box);
            Add(box.inventory,"Coal",0,0,3);
            var normal=new Inventory();
            object[] recover={normal,box.inventory,null};
            Call(t,"BeforeTake",recover);
            normal.GetAllItems().AddRange(box.inventory.GetAllItems());box.inventory.GetAllItems().Clear();
            Call(t,"AfterTake",recover);
            Check(Seen(DiagEvent.GraveTiming)==timings+2,"grave recovery timing");
            foreach(var method in new[]{"EndTake","EndDeath"}){
                int failures=Seen(DiagEvent.InventoryFailure);
                var audit=InventoryDiagnostics.Begin(normal);
                Call(t,method,audit,null);
                Check(Seen(DiagEvent.InventoryFailure)==failures,"clean skipped transfer");
                Call(t,method,audit,new System.Exception());
                Check(Seen(DiagEvent.InventoryFailure)==failures+1,"failed transfer");
            }
            Check(Diagnostics.samples[DiagEvent.InventoryTake].SequenceEqual(new[]{3,0,0,3}),"vanilla grave take");
        }
        static void LayoutTests(InventoryGrid grid){
            var il=new DynamicMethod("selection",typeof(void),Type.EmptyTypes).GetILGenerator();
            var code=new List<CodeInstruction>();
            UI("Resize",code);UI("Directions",code,il);
            Check(Diagnostics.events.Contains(DiagEvent.SlotLayoutFallback),"unsupported layouts disabled");
            var resize=new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(RectTransform),"SetSizeWithCurrentAnchors"));
            UI("Resize",new List<CodeInstruction>{resize});
            var selected=AccessTools.Field(typeof(InventoryGrid),"m_selected");
            code.AddRange(new[]{
                new CodeInstruction(OpCodes.Ldarg_0),new CodeInstruction(OpCodes.Ldfld,selected),new CodeInstruction(OpCodes.Stloc_0),
                new CodeInstruction(OpCodes.Ldstr,"JoyDPadLeft"),
                new CodeInstruction(OpCodes.Ldarg_0),new CodeInstruction(OpCodes.Ldfld,selected),new CodeInstruction(OpCodes.Ldloc_0),
                new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(Vector2i),"op_Inequality"))});
            UI("Directions",code,il);
            UI("SetGridSize",grid.m_gridRoot,RectTransform.Axis.Vertical,384f,grid);
            Check(grid.m_gridRoot.rect.height==256,"grid height");
            var cells=new List<InventoryElement>();
            for(int i=0;i<48;i++){
                var go=new GameObject();go.AddComponent<TMPro.TMP_Text>();
                cells.Add(go.AddComponent<InventoryElement>());
            }
            UI("Layout",grid,cells);UI("Layout",grid,cells);
            Check(!cells[47].gameObject.activeSelf && cells[32].GetComponent<TMPro.TMP_Text>().text=="Helmet","recovery and gear labels");
            object[] nav={grid,new Vector2i(7,0),false};
            ZInput.button="JoyDPadRight";UI("Navigate",nav);
            Check((Vector2i)nav[1]==new Vector2i(0,4),"navigate to panel");
            object[] ret={grid,new Vector2i(15,5)};UI("ReturnFromContainer",ret);
            Check((Vector2i)ret[1]==new Vector2i(7,3),"clamp selection");
            bool jumped=false;grid.OnMoveToLowerInventoryGrid=p=>jumped=true;
            nav[1]=ret[1];ZInput.button=null;UI("Navigate",nav);
            ZInput.button="JoyDPadDown";UI("Navigate",nav);
            Check(jumped,"jump to container after release");
            Check(!(bool)UI("Validate",grid,new Vector2i(7,5),grid.gameObject,grid.bag,grid.bag.GetItemAt(0,4)),"drag guard");
            UI("Detach");
            Check(AccessTools.Field(typeof(SlotUI),"firstSlot").GetValue(null)==null,"detach clears slot reference");
        }
    }
}
