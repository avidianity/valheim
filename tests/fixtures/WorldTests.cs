using System;
using System.Linq;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using Item=ItemDrop.ItemData;
using Kind=ItemDrop.ItemData.ItemType;

namespace ValheimQoL
{
    public static partial class WorldTests
    {
        static Player player;
        static int assertions;
        static void Check(bool ok,string label){
            if(!ok)throw new Exception(label);
            assertions++;
        }
        static object Call(Type type,string name,params object[] args){
            try{return AccessTools.Method(type,name).Invoke(null,args);}
            catch(TargetInvocationException e){throw e.InnerException;}
        }
        static object Hook(string name,params object[] args){
            return Call(typeof(QuickDeposit),name,args);
        }
        static Item Add(Inventory bag,string id,int x,int y,int n=1,Kind kind=Kind.Material){
            var db=ObjectDB.instance.items;
            if(!db.ContainsKey(id)){
                var prefab=db[id]=new GameObject(id);
                var proto=prefab.AddComponent<ItemDrop>().m_itemData;
                proto.m_dropPrefab=prefab;proto.m_shared.m_name=id;proto.m_shared.m_itemType=kind;
            }
            var i=db[id].GetComponent<ItemDrop>().m_itemData.Clone();
            i.m_stack=n;i.m_gridPos=new Vector2i(x,y);
            bag.AddItem(i);
            return i;
        }
        public static void Run(){
            var plugin=new Plugin();
            player=Player.m_localPlayer=new GameObject("Player").AddComponent<Player>();
            Harmony.fail=true;
            try{AccessTools.Method(typeof(Plugin),"Awake").Invoke(plugin,null);}
            catch(TargetInvocationException e){Check(e.InnerException is InvalidOperationException,"patch fault");}
            Check(Harmony.removed&&!Diagnostics.Enabled,"cleanup after patch failure");
            Harmony.fail=false;
            AccessTools.Method(typeof(Plugin),"Awake").Invoke(plugin,null);
            Check(Plugin.EnabledSlots && Plugin.CanUseCamera(player) && Plugin.BuildRadius==10 &&
                Mathf.Approximately(Plugin.ParryWindow,0.35f),"defaults");
            SleepDefaults();
            Check(Diagnostics.samples[DiagEvent.ConfigSnapshot].SequenceEqual(new[]{35,100,30,99}),"startup settings snapshot");
            Movement(); BlockCancelTests(); BowAimTests(); Handshake(); Plants(); Deposits(); Refuel(); Machines(); Carts(); Boats(); CartPhysics(); ShipPhysics();
            InventoryTests(plugin);
            TestPerformance();
            foreach(var key in new[]{"OnApplicationQuit","OnDestroy"}) AccessTools.Method(typeof(Plugin),key).Invoke(plugin,null);
            Check(!Diagnostics.Enabled,"diagnostics shutdown");
            Console.WriteLine("Passed "+assertions+" simulated world assertions.");
        }
        static void SleepDefaults(){
            Check(Plugin.SleepProgress && Plugin.SleepProgressGuardianPower && !Plugin.SleepProgressWildPickables &&
                Plugin.SleepProgressScale==3 && Plugin.SleepProgressMaxSeconds==1800,"sleep progress defaults");
        }
        static void Handshake(){
            var t=typeof(FeatureHandshake);
            var client=new ZNet {host=false};
            var server=ZNet.instance;
            var a=new ZNetPeer();var b=new ZNetPeer();
            Call(t,"Register",server,a);
            Call(t,"Register",client,b);
            var protocol=(string)a.m_rpc.payload;
            Check(protocol.StartsWith(Plugin.Version+":"),"handshake version");
            ZNet.instance=client;
            client.upstream=b.m_rpc;
            Check(!FeatureHandshake.CompatibleWorld,"premature negotiation");
            Check(!FeatureHandshake.RecoverableArrowsAllowed && !FeatureHandshake.NeckDropAllowed && !FeatureHandshake.SleepProgressAllowed,"shared gameplay blocked before handshake");
            b.m_rpc.callbacks[a.m_rpc.last](b.m_rpc,protocol);
            Check(FeatureHandshake.CompatibleWorld && FeatureHandshake.RecoverableArrowsAllowed && FeatureHandshake.NeckDropAllowed && FeatureHandshake.SleepProgressAllowed,"accepted protocol");
            ZNet.instance=server;
            a.m_rpc.callbacks[b.m_rpc.last](a.m_rpc,(string)b.m_rpc.payload);
            Check((bool)Call(t,"CheckVersion",server,a.m_rpc),"matched client");
            Check(protocol.EndsWith(":True:True:True:True:True:True"),"cart, boat, chest planting, recoverable arrows, neck drop boost and sleep progress enabled");
            CheckMismatch(t,server,b.m_rpc,protocol,4,"False","sleep progress mismatch rejected");
            CheckMismatch(t,server,b.m_rpc,protocol,9,"False:True","neck drop boost mismatch rejected");
            CheckMismatch(t,server,b.m_rpc,protocol,14,"False:True:True","recoverable arrows mismatch rejected");
            CheckMismatch(t,server,b.m_rpc,protocol,19,"False:True:True:True","chest planting mismatch rejected");
            CheckMismatch(t,server,b.m_rpc,protocol,24,"False:True:True:True:True","boat handling mismatch rejected");
            CheckMismatch(t,server,b.m_rpc,protocol,29,"False:True:True:True:True:True","cart handling mismatch rejected");
            var vanilla=new ZRpc();
            Check(!(bool)Call(t,"CheckVersion",server,vanilla)&&vanilla.last=="Error","version rejection");
            EachSharedFeature(t,server);
        }
        // Any one shared feature must keep unmatched clients out.
        static void EachSharedFeature(Type t,ZNet server){
            var features=("EnabledSlots PlantingEnabled SharedMap ChestBuilding ChestCrafting ChestPlanting "+
                "CartHandling BoatHandling RecoverableArrows NeckDropBoost SleepProgress").Split(' ')
                .Select(name=>AccessTools.Field(typeof(Plugin),name)).ToArray();
            var before=features.Select(f=>f.GetValue(null)).ToArray();
            foreach(var feature in features)feature.SetValue(null,false);
            Check((bool)Call(t,"CheckVersion",server,new ZRpc()),"vanilla client accepted without shared features");
            foreach(var feature in features){
                feature.SetValue(null,true);
                Check(!(bool)Call(t,"CheckVersion",server,new ZRpc()),feature.Name+" alone requires a match");
                feature.SetValue(null,false);
            }
            for(int i=0;i<features.Length;i++)features[i].SetValue(null,before[i]);
        }
        static void CheckMismatch(Type t,ZNet server,ZRpc bRpc,string protocol,int tail,string replacement,string message){
            var peer=new ZNetPeer();
            Call(t,"Register",server,peer);
            peer.m_rpc.callbacks[bRpc.last](peer.m_rpc,protocol.Substring(0,protocol.Length-tail)+replacement);
            Check(!(bool)Call(t,"CheckVersion",server,peer.m_rpc),message);
        }
        static void SetupPlantScene(out ZNetScene scene,out PieceTable table,out GameObject wood){
            scene=ZNetScene.instance=new GameObject().AddComponent<ZNetScene>();
            var cultivator=scene.prefabs["Cultivator"]=new GameObject();
            table=cultivator.AddComponent<ItemDrop>().m_itemData.m_shared.m_buildPieces=new PieceTable();
            wood=scene.prefabs["Wood"]=new GameObject();
            wood.AddComponent<ItemDrop>();
            foreach(string id in new[]{"RaspberryBush","Bush01","vines","Bush02_en","Pickable_Mushroom","Pickable_Mushroom_blue","Pickable_Mushroom_yellow"}){
                var prefab=scene.prefabs[id]=new GameObject(id);
                prefab.AddComponent<ZNetView>().m_persistent=id!="Bush02_en";
                if(id=="RaspberryBush"||id.StartsWith("Pickable_Mushroom")){
                    var crop=prefab.AddComponent<Pickable>();
                    crop.m_itemPrefab=wood;crop.m_respawnTimeMinutes=120;
                }
            }
        }
        static void TestBerryPlanting(Type t,ZNetScene scene,PieceTable table,out Piece piece){
            Call(t,"BeginScene");Call(t,"BeforeSpawn");Call(t,"BeforeSpawn");
            Check(table.m_pieces.Count==6,"unique persistent recipes");
            Check(table.m_pieces[5].GetComponent<Piece>().m_notOnFloor,"wall vines");
            var template=table.m_pieces[0];
            Check(Call(t,"Resolve",template)==scene.prefabs["RaspberryBush"],"original spawn prefab");
            piece=template.GetComponent<Piece>();
            Check(piece.m_resources[0].m_amount==5&&!piece.m_resources[0].m_recover,"seed cost");
            Check(piece.m_description.Contains("150"),"planted berry bush regrowth tooltip");
            foreach(var berryId in new[]{"RaspberryBush","BlueberryBush","CloudberryBush","LingonberryBush"})
                Check((bool)Call(t,"IsBerry",berryId.GetStableHashCode()),"berry bush recognized: "+berryId);
            Check(!(bool)Call(t,"IsBerry","Pickable_Thistle".GetStableHashCode()),"non-berry excluded");
            var berryPlant=new GameObject();
            var berryCrop=berryPlant.AddComponent<Pickable>();
            berryCrop.m_respawnTimeMinutes=300;
            berryCrop.m_itemPrefab=scene.prefabs["Wood"];
            var berryView=berryPlant.AddComponent<ZNetView>();
            berryView.data.prefab="RaspberryBush";
            Call(t,"RestoreBerry",berryCrop,berryView);
            Check(berryCrop.m_respawnTimeMinutes==300 && !berryPlant.GetComponent<MushroomPatch>(),"wild berry bush keeps vanilla regrowth");
            berryView.data.owner=1;
            int berryPlanted=Seen(DiagEvent.BerryPlanted), berryRestored=Seen(DiagEvent.BerryRestored);
            Call(t,"MarkPlaced",berryPlant,piece);
            Check(berryCrop.m_respawnTimeMinutes==150 && berryCrop.picked && berryPlant.GetComponent<MushroomPatch>() &&
                Seen(DiagEvent.BerryPlanted)==berryPlanted+1,"planted berry bush reduces regrowth and supports uproot/spacing");
            berryCrop.m_respawnTimeMinutes=300;
            Call(t,"RestoreBerry",berryCrop,berryView);
            Check(berryCrop.m_respawnTimeMinutes==150 && Seen(DiagEvent.BerryRestored)==berryRestored+1,"planted berry bush restores reduced regrowth");
            // Berry spacing (1.0m) blocks overlapping berry bushes; uprooting refunds 5.
            var bGhost=template;
            var bPlacement=new object[]{bGhost,Player.PlacementStatus.Valid};
            bGhost.transform.position=new Vector3(0.95f,0,0);
            Call(typeof(MushroomPatch),"CheckSpacing",bPlacement);
            Check((Player.PlacementStatus)bPlacement[1]==Player.PlacementStatus.MoreSpace,"berry spacing blocks overlap within 1m");
            AssertUprootRefund(berryPlant,5,"uprooting planted berry bush refunds 5");
            // Non-berry planted pickable (Thistle) supports tag, restore, and uproot with vanilla respawn time.
            TestOtherPickablePlanting(t,scene,table);
        }
        static void AssertUprootRefund(GameObject target,int expected,string message){
            ItemDrop.refunded=0;
            AccessTools.Method(typeof(MushroomPatch),"Remove").Invoke(target.GetComponent<MushroomPatch>(),new object[]{player});
            Check(ItemDrop.refunded==expected,message);
            AccessTools.Method(typeof(MushroomPatch),"OnDestroy").Invoke(target.GetComponent<MushroomPatch>(),null);
        }
        static void TestOtherPickablePlanting(Type t,ZNetScene scene,PieceTable table){
            var thistlePrefab=scene.prefabs["Pickable_Thistle"]=new GameObject("Pickable_Thistle");
            thistlePrefab.AddComponent<ZNetView>().m_persistent=true;
            var thCrop=thistlePrefab.AddComponent<Pickable>();
            thCrop.m_itemPrefab=scene.prefabs["Wood"];thCrop.m_respawnTimeMinutes=240;
            Call(t,"Add","Pickable_Thistle","Thistle patch",5,null);
            var thPiece=table.m_pieces.Last().GetComponent<Piece>();
            var planted=new GameObject();
            var pCrop=planted.AddComponent<Pickable>();pCrop.m_itemPrefab=scene.prefabs["Wood"];pCrop.m_respawnTimeMinutes=240;
            var pView=planted.AddComponent<ZNetView>();pView.data.prefab="Pickable_Thistle";
            Call(t,"MarkPlaced",planted,thPiece);
            Check(pCrop.picked && planted.GetComponent<MushroomPatch>() && pCrop.m_respawnTimeMinutes==240,"other pickable tagged with vanilla respawn");
            var restored=new GameObject();
            var rCrop=restored.AddComponent<Pickable>();rCrop.m_itemPrefab=scene.prefabs["Wood"];rCrop.m_respawnTimeMinutes=240;
            var rView=restored.AddComponent<ZNetView>();rView.data=pView.data;
            Call(typeof(MushroomPatch),"Restore",rCrop,rView);
            Check(restored.GetComponent<MushroomPatch>(),"other pickable restored on Awake");
            AssertUprootRefund(restored,5,"uprooting planted pickable refunds 5");
            AccessTools.Method(typeof(MushroomPatch),"OnDestroy").Invoke(planted.GetComponent<MushroomPatch>(),null);
        }
        static void TestPlantTranspilers(Type t,Piece piece,out object[] args,out Item tool,out ZNetView playerView){
            args=new object[]{player,piece,0L};
            Check((bool)Call(t,"CheckServer",args)&&(long)args[2]>0,"enabled planting");
            Call(t,"EndPlanting",args[2],true,null);
            Call(t,"EndPlanting",args[2],false,new Exception());
            var code=new[]{
                new CodeInstruction(OpCodes.Call,AccessTools.PropertyGetter(typeof(Component),"gameObject")),
                new CodeInstruction(OpCodes.Call,AccessTools.Method(typeof(UnityEngine.Object),"Instantiate"))
            };
            var il=((IEnumerable<CodeInstruction>)Call(t,"PlaceOriginal",(object)code)).ToArray();
            Check(il.Length==6&&il[1].Calls(AccessTools.Method(t,"Resolve"))&&il[3].opcode==OpCodes.Dup&&il[5].Calls(AccessTools.Method(t,"MarkPlaced")),"plant replacement and stamp IL");
            playerView=player.GetComponent<ZNetView>()??player.gameObject.AddComponent<ZNetView>();
            GameCamera.instance=new GameObject().AddComponent<GameCamera>();
            var ground=new GameObject();
            ground.AddComponent<Heightmap>();
            Physics.aim.collider=ground.AddComponent<Collider>();
            tool=new Item{m_dropPrefab=new GameObject("Cultivator")};
            player.rightItem=tool;
            var storeTime=new CodeInstruction(OpCodes.Stfld,AccessTools.Field(typeof(Player),"m_removePressedTime"));
            var input=((IEnumerable<CodeInstruction>)Call(typeof(MushroomPatch),"RemoveInput",(object)new[]{storeTime,storeTime})).ToArray();
            Check(input.Length==6&&input[3].Calls(AccessTools.Method(typeof(MushroomPatch),"RemoveClick")),"one remove hook");
        }
        static void TestMushroomRestoreAndSpacing(Type t,GameObject wood,GameObject ghost,out GameObject plant,out ZNetView view,out LineRenderer ring){
            var recipe=ghost.GetComponent<Piece>();
            Check(recipe.m_resources[0].m_amount==3&&recipe.m_description.Contains("60"),"patch cost and timing");
            plant=new GameObject();
            var crop=plant.AddComponent<Pickable>();
            crop.m_respawnTimeMinutes=240;
            view=plant.AddComponent<ZNetView>();
            view.data.prefab=((GameObject)Call(t,"Resolve",ghost)).name;
            var patch=typeof(MushroomPatch);
            Call(patch,"Restore",crop,view);
            Check(crop.m_respawnTimeMinutes==240&&!plant.GetComponent<MushroomPatch>(),"wild unchanged");
            view.data.owner=2;
            Call(t,"MarkPlaced",plant,recipe);
            Check(crop.m_respawnTimeMinutes==240,"remote owner");
            view.data.owner=1;
            Application.isBatchMode=true;
            Call(t,"MarkPlaced",plant,recipe);
            Check(crop.picked&&crop.m_pickedTime==123456L&&crop.m_respawnTimeMinutes==60&&plant.GetComponent<MushroomPatch>()&&view.grant!=null,"server listens");
            var data=view.data;
            plant=new GameObject();
            crop=plant.AddComponent<Pickable>();
            crop.m_itemPrefab=wood;
            view=plant.AddComponent<ZNetView>();
            view.data=data;
            Application.isBatchMode=false;
            crop.m_respawnTimeMinutes=240;
            Call(patch,"Restore",crop,view);
            ring=LineRenderer.last;
            Check(!crop.picked&&crop.m_respawnTimeMinutes==60&&ring.loop&&ring.transform.parent==plant.transform,"restore marker");
            TestMushroomSpacing(patch,ghost,recipe);
        }
        static void TestMushroomSpacing(Type patch,GameObject ghost,Piece recipe){
            var placement=new object[]{ghost,Player.PlacementStatus.Valid};
            ghost.transform.position=new Vector3(0.49f,0,0);
            Call(patch,"CheckSpacing",placement);
            Check(recipe.invalid&&(Player.PlacementStatus)placement[1]==Player.PlacementStatus.MoreSpace,"occupied");
            ghost.transform.position=new Vector3(0.5f,0,0);
            placement[1]=Player.PlacementStatus.Valid;
            Call(patch,"CheckSpacing",placement);
            Check((Player.PlacementStatus)placement[1]==Player.PlacementStatus.Valid,"next patch");
            var nonMushroom=new object[]{new GameObject("Other"),Player.PlacementStatus.Valid};
            Call(patch,"CheckSpacing",nonMushroom);
            Check((Player.PlacementStatus)nonMushroom[1]==Player.PlacementStatus.Valid,"non-mushroom ghost skips spacing check");
        }
        static void TestMushroomRemoveAndRefund(ZNetScene scene,GameObject wood,Item tool,ZNetView playerView,GameObject plant,ZNetView view,LineRenderer ring){
            var patch=typeof(MushroomPatch);
            ItemDrop.refunded=0;
            player.rightItem=tool;
            Physics.aim.point=new Vector3(0.3f,0,0);
            Check((float)Call(patch,"RemoveClick",2f,player,1)==2f,"outside ring");
            Physics.aim.point=new Vector3();
            player.rightItem=new Item{m_dropPrefab=wood};
            Check((float)Call(patch,"RemoveClick",2f,player,1)==2f,"wrong tool");
            player.rightItem=tool;
            Location.blocked=true;
            Call(patch,"RemoveClick",2f,player,1);
            Location.blocked=false;
            Check(ItemDrop.refunded==0,"protected location");
            view.data.owner=2;
            Location.blocked=true;
            int denied=Seen(DiagEvent.UprootDenied);
            Call(patch,"RemoveClick",2f,player,1);
            Location.blocked=false;
            Check(view.requests==0&&Seen(DiagEvent.UprootDenied)==denied+1,"remote denied counted");
            Call(patch,"RemoveClick",2f,player,1);
            Check(view.requests==1&&ItemDrop.refunded==0,"request owner only");
            view.data.owner=1;
            playerView.data.rightItem=0;
            view.grant(2);
            Check(ItemDrop.refunded==0,"remote needs cultivator");
            playerView.data.rightItem="Cultivator".GetStableHashCode();
            int uprooted=Seen(DiagEvent.PatchUprooted);
            ZoneSystem.instance.minGroundHeight=1.5f;
            if(view.data.prefab=="Pickable_Mushroom")Call(patch,"RemoveClick",2f,player,1);
            view.grant(2);view.grant(2);
            ZoneSystem.instance.minGroundHeight=float.NegativeInfinity;
            Check(scene.removed==plant&&ItemDrop.refunded==3&&ItemDrop.refund==wood&&
                Mathf.Approximately(ItemDrop.lastDropPos.y,1.85f)&&Seen(DiagEvent.PatchUprooted)==uprooted+1,"one refund across duplicate requests");
            AccessTools.Method(patch,"OnDestroy").Invoke(plant.GetComponent<MushroomPatch>(),null);
            Check(!ring.sharedMaterial,"release ring material");
        }
        static void TestMushroomFreeBuildAndCleanup(Type t,ZNetScene scene,PieceTable table,GameObject wood,object[] args){
            Plugin.PlantingEnabled=false;
            Check(!(bool)Call(t,"CheckServer",args),"disabled planting");
            Plugin.PlantingEnabled=true;
            var lingering=new GameObject();
            lingering.AddComponent<Pickable>();
            var lingeringView=lingering.AddComponent<ZNetView>();
            lingeringView.data.prefab="Pickable_Mushroom";
            Call(t,"MarkPlaced",lingering,table.m_pieces[1].GetComponent<Piece>());
            var lingeringRing=LineRenderer.last;
            var second=new GameObject();
            var secondCrop=second.AddComponent<Pickable>();
            secondCrop.m_itemPrefab=wood;
            var secondView=second.AddComponent<ZNetView>();
            secondView.data.prefab="Pickable_Mushroom";
            Call(t,"MarkPlaced",second,table.m_pieces[1].GetComponent<Piece>());
            ZoneSystem.instance.freeBuild=true;
            ItemDrop.refunded=0;
            int freeUprooted=Seen(DiagEvent.PatchUprooted);
            Call(typeof(MushroomPatch),"RemoveClick",2f,player,1);
            ZoneSystem.instance.freeBuild=false;
            Check(ItemDrop.refunded==0&&Seen(DiagEvent.PatchUprooted)==freeUprooted+1,"NoBuildCost uproots without refund");
            AccessTools.Method(typeof(MushroomPatch),"OnDestroy").Invoke(second.GetComponent<MushroomPatch>(),null);
            Check(lingeringRing.sharedMaterial,"destroying one patch keeps shared ring material");
            Call(typeof(MushroomPatch),"ClearWorld",new GameObject().AddComponent<ZNetScene>());
            Check(lingeringRing.sharedMaterial,"old scene destroy keeps active ring");
            Call(typeof(MushroomPatch),"ClearWorld",scene);
            Check(!lingeringRing.sharedMaterial,"active scene destroy clears ring");
            Call(t,"ClearScene",scene);
            Check(table.m_pieces.Count==0 && !scene.prefabs["RaspberryBush"].GetComponent<Piece>(),"scene cleanup");
        }
        static void Plants(){
            var t=typeof(Planting);
            ZNetScene scene;PieceTable table;GameObject wood;Piece piece;
            object[] args;Item tool;ZNetView playerView;
            SetupPlantScene(out scene,out table,out wood);
            TestBerryPlanting(t,scene,table,out piece);
            TestPlantTranspilers(t,piece,out args,out tool,out playerView);
            foreach(var ghost in table.m_pieces.Skip(1).Take(3)){
                GameObject plant;ZNetView view;LineRenderer ring;
                TestMushroomRestoreAndSpacing(t,wood,ghost,out plant,out view,out ring);
                TestMushroomRemoveAndRefund(scene,wood,tool,playerView,plant,view,ring);
            }
            TestMushroomFreeBuildAndCleanup(t,scene,table,wood,args);
        }
        static void Press(GameObject target,bool key=true){
            player.hover=target;ZInput.key=key;Time.frameCount++;
            Hook("Hover",player);
        }
        static void TestChestDepositGuards(GameObject go,Container c,ZNetView view,Inventory bag){
            Hook("Chest",c,view);
            var hint=new object[]{c,"Open"};Hook("ChestHint",hint);
            Check(((string)hint[1]).Contains("Stack matching items"),"chest hint");
            Add(bag,"Wood",0,1,9);Add(c.inventory,"Wood",0,0,1);
            Add(bag,"Axe",1,1,1,Kind.Utility);
            c.accessError=true;Press(go);c.accessError=false;
            Check(Diagnostics.samples[DiagEvent.DepositFailure].SequenceEqual(new[]{1,0,0,0}),"deposit failure kind");
            view.grant(0);
            Check(Diagnostics.samples[DiagEvent.AccessDenied][1]==1,"invalid grant");
            Check(!QuickDeposit.Allowed(c,view,null),"missing requester denied");
            Check(Diagnostics.events.Contains(DiagEvent.DepositFailure)&&bag.NrOfItems()==2,"fail closed on access error");
            go.transform.position=new Vector3(10,0,0);view.grant(2);
            Check(view.IsOwner(),"remote requester out of reach");
            Check(Diagnostics.samples[DiagEvent.AccessDenied].SequenceEqual(new[]{3,4,view.data.GetPrefab(),1}),"range denial");
            go.transform.position=new Vector3();
            BuildIntent.Current.reserved=true;view.grant(2);BuildIntent.Current.reserved=false;
            Check(view.IsOwner(),"build reservation prevents handoff");
            Check(Diagnostics.samples[DiagEvent.AccessDenied][1]==3,"reserved denial");
            c.allowed=false;Press(go);
            Check(Diagnostics.samples[DiagEvent.AccessDenied][1]==5,"private denial");
            Check(bag.NrOfItems()==2 && player.message=="Storage unavailable","private chest");
            c.allowed=true;c.busy=true;Press(go);c.busy=false;
            Check(Diagnostics.samples[DiagEvent.AccessDenied][1]==2,"busy denial");
            Check(c.inventory.NrOfItems()==1,"open chest exclusion");
            view.data.owner=2;Time.unscaledTime=0;Press(go);
            Check(view.requests==1 && !(bool)Hook("Power",player),"request consumes power key");
            // Brief hover flicker within 0.30s grace keeps pending request alive; dodge also preserves it.
            Time.unscaledTime=0.10f;Press(null,false);
            Check(!Diagnostics.events.Contains(DiagEvent.DepositCancelled),"brief hover flicker within grace keeps pending");
            player.dodging=true;Time.unscaledTime=0.20f;Press(go,false);player.dodging=false;
            Check(!Diagnostics.events.Contains(DiagEvent.DepositCancelled),"dodge preserves pending deposit");
            Time.unscaledTime=0.25f;Press(null,false);
            Time.unscaledTime=0.60f;Press(null,false);
            Check((bool)Hook("Power",player)&&Diagnostics.events.Contains(DiagEvent.DepositCancelled),"cancel after hover grace elapses");
            TestChangedTarget(go);
            // Opening menu or pressing F away cancels pending immediately; action timeout reports timeout cleanly.
            Time.unscaledTime=1f;Press(go);InventoryGui.open=true;Press(go,false);InventoryGui.open=false;
            Time.unscaledTime=1f;Press(go);Press(null,true);
            Time.unscaledTime=1f;Press(go);player.dodging=true;Time.unscaledTime=3.5f;Press(go,false);player.dodging=false;
            Check(player.message=="Access timed out","action-held pending times out cleanly");
            Check(Diagnostics.samples[DiagEvent.AccessTimeout][3]==3,"held action timeout");
            Time.unscaledTime=0;Press(go);Time.unscaledTime=3;Press(go,false);
            Check(player.message=="Access timed out" && bag.NrOfItems()==2,"timeout");
            Check(Diagnostics.samples[DiagEvent.AccessTimeout].SequenceEqual(new[]{3,view.data.GetPrefab(),3000,1}),"owner timeout");
            view.data.owner=1;view.grant(2);
            Check(view.data.owner==2,"valid ownership handoff");
            Press(go);view.data.owner=1;Press(go,false);
            Check(c.inventory.CountItems("Wood",-1,true)==10 && bag.NrOfItems()==1,"deferred deposit exactly once");
            Press(go);Check(player.message.Contains("No matching"),"repeat deposit");
            Check(Diagnostics.samples[DiagEvent.QuickDeposit].SequenceEqual(new[]{0,0,0,1}),"no match");
        }
        static void TestChestDepositProtection(GameObject go,Container c,Inventory bag){
            Add(c.inventory,"TrophyDeer",4,0,7,Kind.Trophy).m_shared.m_maxStackSize=20;
            Add(bag,"TrophyDeer",2,3,1,Kind.Trophy);
            Add(c.inventory,"AncientSeed",5,0,2,Kind.Misc).m_shared.m_maxStackSize=20;
            Add(bag,"AncientSeed",3,2,3,Kind.Misc);
            // Sheathed hand items (R/swimming) and mid-equip queue items stay protected.
            Add(c.inventory,"SwordIron",6,0,1,Kind.Utility).m_shared.m_maxStackSize=1;
            var sheathedR=Add(bag,"SwordIron",4,0,1,Kind.Utility);
            var sheathedL=Add(bag,"SwordIron",5,0,1,Kind.Utility);
            var equipping=Add(bag,"SwordIron",6,0,1,Kind.Utility);
            player.m_hiddenRightItem=sheathedR;
            player.m_hiddenLeftItem=sheathedL;
            player.queuedEquip=equipping;
            Press(go);
            Check(player.message=="Deposited 4" && c.inventory.CountItems("TrophyDeer",-1,true)==8 &&
                c.inventory.CountItems("AncientSeed",-1,true)==5 &&
                c.inventory.CountItems("SwordIron",-1,true)==1 &&
                bag.CountItems("SwordIron",-1,true)==3 &&
                bag.CountItems("TrophyDeer",-1,true)==0 && bag.CountItems("AncientSeed",-1,true)==0,
                "F deposits matching trophy and Misc items while protecting sheathed and queued-equip gear");
            Check(Diagnostics.samples[DiagEvent.QuickDeposit].SequenceEqual(new[]{0,4,3,3}),"protected stacks");
            player.m_hiddenRightItem=player.m_hiddenLeftItem=player.queuedEquip=null;
            Hook("Reset");
        }
        static void TestDepositPotsAndLoot(){
            foreach(string name in new[]{"piece_pot1","piece_pot2_cracked","piece_pot3_red","piece_gift1"}){
                var store=new GameObject(name);
                store.AddComponent<Piece>();
                var pot=store.AddComponent<Container>();
                pot.m_nview=store.AddComponent<ZNetView>();
                Hook("Chest",pot,pot.m_nview);
                player.inventory=new Inventory();
                Add(player.inventory,"Wood",0,1,4);Add(pot.inventory,"Wood",0,0,1);
                pot.m_nview.data.DataRevision=2;Press(store);
                Check(pot.loads==1 && pot.inventory.CountItems("Wood",-1,true)==5,"refresh "+name);
            }
            var loot=new GameObject("TreasureChest_meadows");
            loot.AddComponent<Container>();Press(loot);
            Check((bool)Hook("Power",player),"loot keeps normal power key");
        }
        static void Deposits(){
            var go=new GameObject("Chest");go.AddComponent<Piece>();
            var c=go.AddComponent<Container>();
            var view=c.m_nview=go.AddComponent<ZNetView>();
            TestChestDepositGuards(go,c,view,player.inventory);
            TestChestDepositProtection(go,c,player.inventory);
            TestFullChest();
            foreach(string name in new[]{"Cart","Sled","Karve","VikingShip","VikingShip_Ashlands"})
                Cargo(name);
            TestDepositPotsAndLoot();
            TestQuickDepositEdgeGuards();
        }
        static void TestFullChest(){
            var go=new GameObject("Chest");go.AddComponent<Piece>();
            var chest=go.AddComponent<Container>();
            chest.m_nview=go.AddComponent<ZNetView>();
            chest.inventory=new Inventory("Full",null,1,1);
            var wood=Add(chest.inventory,"Wood",0,0,1);
            wood.m_shared.m_maxStackSize=50;
            var stack=Add(player.inventory=new Inventory(),"Wood",0,0,2);
            stack.m_cheated=true;
            Press(go);
            Check(Diagnostics.samples[DiagEvent.QuickDeposit].SequenceEqual(new[]{0,0,1,4}),"unmergeable provenance");
            wood.m_stack=50;Press(go);
            Check(Diagnostics.samples[DiagEvent.QuickDeposit].SequenceEqual(new[]{0,0,1,2}),"full chest");
        }
        static void TestChangedTarget(GameObject go){
            var field=AccessTools.Field(typeof(QuickDeposit),"pending");
            var other=new GameObject("Chest");
            other.AddComponent<Container>();
            foreach(bool attack in new[]{true,false}){
                Press(go);
                player.attacking=attack;player.dodging=!attack;
                Press(other);
                player.attacking=player.dodging=false;
                Check(field.GetValue(null)==null && Diagnostics.samples[DiagEvent.DepositCancelled][0]==3,"old target resurrected");
            }
            var gone=other.GetComponent<Container>();
            field.SetValue(null,gone);
            Press(null,false);
            UnityEngine.Object.Destroy(gone);
            Press(null,false);
            Check(field.GetValue(null)==null && Diagnostics.samples[DiagEvent.DepositCancelled][0]==4,"destroyed target pending");
        }
        static void TestQuickDepositEdgeGuards(){
            var uncachedGo=new GameObject("UncachedSmelter");
            var uncached=uncachedGo.AddComponent<Smelter>();
            var swGo=new GameObject("add_ore");swGo.transform.parent=uncachedGo.transform;
            var sw=uncached.m_addOreSwitch=swGo.AddComponent<Switch>();
            var hint=new object[]{sw,""};Hook("InputHint",hint);
            Check(((string)hint[1]).Contains("Fill input"),"uncached smelter switch falls back to parent lookup");
            var otherSw=new GameObject("other").AddComponent<Switch>();otherSw.transform.parent=uncachedGo.transform;
            var otherHint=new object[]{otherSw,""};Hook("InputHint",otherHint);
            Check((string)otherHint[1]=="","unrelated child switch ignored by fallback lookup");
            var scene=ZNetScene.instance??(ZNetScene.instance=new GameObject().AddComponent<ZNetScene>());
            var pendingField=AccessTools.Field(typeof(QuickDeposit),"pending");
            pendingField.SetValue(null,sw);
            Hook("OnSceneDestroy",new GameObject().AddComponent<ZNetScene>());
            Check(pendingField.GetValue(null)==sw,"foreign scene destroy keeps quick deposit state");
            Hook("OnSceneDestroy",scene);
            Check(pendingField.GetValue(null)==null,"active scene destroy resets quick deposit state");
        }

        static void SetupCargoVehicle(string name,out GameObject root,out ZNetView view,out GameObject hold,out Container c,out bool wagon){
            root=new GameObject(name);
            view=root.AddComponent<ZNetView>();root.AddComponent<Piece>();
            hold=new GameObject("Container");hold.transform.parent=root.transform;
            c=hold.AddComponent<Container>();c.m_rootObjectOverride=c.m_nview=view;
            wagon=name=="Cart"||name=="Sled";
            var hint=new object[]{null,"Use"};
            if(wagon){
                var cart=c.m_wagon=root.AddComponent<Vagon>();
                cart.m_container=c;hint[0]=cart;Hook("CartHint",hint);
                Check(Hook("Target",root)==c,"cart handle");
                cart.attached=true;
            }else{
                var ship=root.AddComponent<Ship>();ship.m_shipControlls=root.AddComponent<ShipControlls>();
                ship.m_shipControlls.busy=true;
                hint[0]=c;Hook("ChestHint",hint);
            }
            Check(((string)hint[1]).Contains("Stack matching items"),"cargo hint");
            Hook("Chest",c,view);
        }
        static void TestCargoGuards(GameObject root,ZNetView view,GameObject hold,Container c,bool wagon,Inventory bag){
            view.grant(2);Press(hold);
            Check(view.IsOwner() && bag.NrOfItems()==2 && !(bool)Hook("Power",player),"busy vehicle");
            if(wagon)c.m_wagon.attached=false;else root.GetComponent<Ship>().m_shipControlls.busy=false;
            c.allowed=false;Press(hold);c.allowed=true;
            Check(bag.NrOfItems()==2,"access denied");
            c.loading=true;view.grant(2);c.loading=false;
            Check(view.IsOwner(),"never surrender cargo mid-load");
            var saved=view.data;view.data=null;
            int failures=Seen(DiagEvent.DepositFailure);
            Press(hold);
            Check(player.message=="Storage unavailable" && Seen(DiagEvent.DepositFailure)==failures,"unloaded view");
            view.data=saved;
        }
        static void TestCargoHandoff(string name,GameObject root,ZNetView view,GameObject hold,Container c,bool wagon,Inventory bag){
            view.grant(2);Press(hold);
            Check(view.requests==1 && view.data.owner==2,"request cargo");
            view.data.owner=1;view.data.DataRevision=3;c.loading=true;
            Press(hold,false);
            Check(c.loads==0 && bag.NrOfItems()==2,"no recursive load");
            c.loading=false;c.updateVisual=true;Press(wagon?root:hold,false);
            Check(c.loads==1 && bag.NrOfItems()==2,"wait for use visual revision");
            Press(wagon?root:hold,false);
            Check(c.loads==2 && bag.NrOfItems()==1 && c.inventory.CountItems("Wood",-1,true)==8,"cargo handoff "+name);
            Check(Diagnostics.samples[DiagEvent.QuickDeposit][0]==(wagon?2:3),"cargo telemetry");
            var unsafeRoot=new GameObject("incinerator");
            c.m_rootObjectOverride=unsafeRoot.AddComponent<ZNetView>();
            Check(Hook("Target",hold)==null,"unrelated shared view");
        }
        static void Cargo(string name){
            GameObject root,hold;ZNetView view;Container c;bool wagon;
            SetupCargoVehicle(name,out root,out view,out hold,out c,out wagon);
            var bag=player.inventory=new Inventory();
            Add(bag,"Wood",0,1,7);Add(bag,"Stone",1,1,3);Add(c.inventory,"Wood",0,0,1);
            TestCargoGuards(root,view,hold,c,wagon,bag);
            TestCargoHandoff(name,root,view,hold,c,wagon,bag);
        }
        static void TestFurnaceMachines(){
            var go=new GameObject("Furnace");
            var machine=go.AddComponent<Smelter>();
            var view=machine.m_nview=go.AddComponent<ZNetView>();
            var fuel=new GameObject("Fuel");fuel.transform.parent=go.transform;
            var input=new GameObject("Input");input.transform.parent=go.transform;
            machine.m_addOreSwitch=input.AddComponent<Switch>();
            machine.m_addWoodSwitch=fuel.AddComponent<Switch>();
            var bag=player.inventory=new Inventory();
            machine.m_fuelItem=Add(bag,"Coal",0,1,25).m_dropPrefab.GetComponent<ItemDrop>();
            var copper=Add(bag,"Copper",1,1,4);
            var tin=Add(bag,"Tin",2,1,10);
            foreach(var mat in new[]{copper,tin})
                machine.m_conversion.Add(new Smelter.Conversion{m_from=mat.m_dropPrefab.GetComponent<ItemDrop>()});
            Hook("Machine",machine,view);
            var hint=new object[]{machine.m_addOreSwitch,""};Hook("InputHint",hint);
            Check(((string)hint[1]).Contains("Fill input"),"machine hint");
            machine.fuel=1.25f;
            Press(fuel);Press(fuel);
            Check(machine.fuel==19.25f&&bag.CountItems("Coal",-1,true)==7,"fractional fuel cap");
            machine.limit=6;
            Press(input);
            Check(machine.queue.Count==6 && bag.CountItems("Tin",-1,true)==8,"partial queue refund");
            Check(Diagnostics.samples[DiagEvent.DepositFailure].SequenceEqual(new[]{2,6,2,0}),"machine refund details");
            machine.limit=10;
            bag.m_onChanged=()=>view.data.owner=2;
            Press(input);
            Check(machine.queue.Count==6 && bag.CountItems("Tin",-1,true)==8,"ownership loss refund");
            bag.m_onChanged=null;view.data.owner=1;
            Press(input);Press(input);
            Check(machine.queue.Count==10&&bag.CountItems("Tin",-1,true)==4,"mixed ore no duplication");
            Check(Diagnostics.samples[DiagEvent.QuickDeposit].SequenceEqual(new[]{1,0,1,2}),"queue full");
            machine.queue.Clear();machine.queue.Add("Copper");
            foreach(var stack in bag.GetAllItems())stack.m_cheated=true;
            Press(input);
            Check(Diagnostics.samples[DiagEvent.QuickDeposit][3]==4,"incompatible provenance");
        }
        static Inventory TestWindmillAndReach(){
            // Windmill loads Consumable Oat from regular backpack rows while protecting active Dedicated Food Slots.
            var millGo=new GameObject("windmill");
            var mill=millGo.AddComponent<Smelter>();
            var millView=mill.m_nview=millGo.AddComponent<ZNetView>();
            var millIn=new GameObject("add_ore");millIn.transform.parent=millGo.transform;
            mill.m_addOreSwitch=millIn.AddComponent<Switch>();
            var millBag=player.inventory=new Inventory("Pack",null,8,6);
            SlotBags.Mark(millBag);
            var oatPack=Add(millBag,"Oat",0,2,6,Kind.Consumable);
            Add(millBag,"Oat",0,4,5,Kind.Consumable); // active dedicated food slot
            mill.m_conversion.Add(new Smelter.Conversion{m_from=oatPack.m_dropPrefab.GetComponent<ItemDrop>()});
            Hook("Machine",mill,millView);
            Press(millIn);
            Check(mill.queue.Count==6 && millBag.CountItems("Oat",-1,true)==5,"windmill loads Consumable Oat and protects dedicated food slot");

            // Haldor-expanded 6-row vanilla backpack (Dedicated Slots inactive) loads row 5 items into machines.
            var haldorBag=player.inventory=new Inventory("Pack",null,8,6);
            Add(haldorBag,"Oat",0,5,3,Kind.Consumable);
            Press(millIn);
            Check(mill.queue.Count==9 && haldorBag.CountItems("Oat",-1,true)==0,"Haldor-expanded row 5 loads into windmill");

            // Tall/wide smelters (eitrrefinery, piece_FrostKiln): root > 7m away, hovered switch within reach.
            millGo.transform.position=new Vector3(9,0,0);
            millIn.transform.position=new Vector3(4,0,0);
            mill.queue.Clear();
            Add(haldorBag,"Oat",0,1,2,Kind.Consumable);
            millView.data.owner=1;millView.grant(2);
            Check(millView.data.owner==2,"distant smelter root with reachable ore switch allows remote handoff");
            millView.data.owner=1;
            Press(millIn);
            Check(mill.queue.Count==2,"distant smelter root with reachable ore switch allows local deposit");
            millIn.transform.position=new Vector3(9,0,0);
            var millFuel=new GameObject("add_wood");millFuel.transform.parent=millGo.transform;
            millFuel.transform.position=new Vector3(4,0,0);
            mill.m_addWoodSwitch=millFuel.AddComponent<Switch>();
            mill.m_fuelItem=Add(haldorBag,"Coal",1,1,3).m_dropPrefab.GetComponent<ItemDrop>();
            Hook("Machine",mill,millView);
            Press(millFuel);
            Check(mill.fuel==3f,"distant smelter root with reachable wood switch allows fuel load");
            millFuel.transform.position=new Vector3(9,0,0);
            Add(haldorBag,"Coal",1,1,2);
            Press(millFuel);
            Check(player.message=="Storage unavailable" && mill.fuel==3f,"smelter rejects when both root and switches are out of reach");
            return haldorBag;
        }
        static void TestBatteringRamMachine(Inventory haldorBag){
            // BatteringRam (Vagon + child Smelter sharing root ZNetView): manned ram refuses ownership theft and local deposit.
            var ramGo=new GameObject("BatteringRam");
            var ramView=ramGo.AddComponent<ZNetView>();
            var ramVagon=ramGo.AddComponent<Vagon>();
            var engineGo=new GameObject("kiln engine");engineGo.transform.parent=ramGo.transform;
            var ramSmelter=engineGo.AddComponent<Smelter>();
            ramSmelter.m_nview=ramView;
            var ramIn=new GameObject("add_ore");ramIn.transform.parent=engineGo.transform;
            ramSmelter.m_addOreSwitch=ramIn.AddComponent<Switch>();
            var ramWood=Add(haldorBag,"Wood",2,1,4);
            ramSmelter.m_conversion.Add(new Smelter.Conversion{m_from=ramWood.m_dropPrefab.GetComponent<ItemDrop>()});
            Hook("Machine",ramSmelter,ramView);
            ramVagon.attached=true;
            ramView.grant(2);
            Check(ramView.IsOwner(),"manned BatteringRam refuses remote ownership theft");
            Press(ramIn);
            Check(player.message=="Storage unavailable" && ramSmelter.queue.Count==0,"manned BatteringRam blocks quick deposit");
            ramVagon.attached=false;
            Press(ramIn);
            Check(ramSmelter.queue.Count==4 && haldorBag.CountItems("Wood",-1,true)==0,"parked BatteringRam loads wood cleanly");
        }
        static void Machines(){
            TestFurnaceMachines();
            var haldorBag=TestWindmillAndReach();
            TestBatteringRamMachine(haldorBag);
        }
        static void TestBoatTrackingAndAwake(Type t,List<ZDO> objects,Minimap map,object[] args,out Sprite boat,out byte[] snapshot){
            int n=0;
            foreach(var name in new[]{"Cart","Raft","Karve","VikingShip","VikingShip_Ashlands","Rock"})
                objects.Add(new ZDO{prefab=name,m_uid=new ZDOID{id=++n},position=new Vector3(n,0,2)});
            for(int step=0;step<5;step++) CartMap.Tick(100+step);
            Call(t,"Render",args);
            var icon=map.pins[1].m_icon;
            boat=icon;
            Check(map.pins.Count==5 && !map.pins.Any(p=>p.m_save) &&
                map.pins[0].m_icon!=icon && map.pins.Skip(1).All(p=>p.m_icon==icon),"four boat types and one cart");
            snapshot=MapSync.packets.Last();
            objects[2].position.x=20;
            CartMap.Tick(105);Call(t,"Render",args);
            Check(map.pins.Count==5 && map.pins[2].m_pos.x==20,"Karve moved");
            // Newly spawned vehicles appear within 1 second via Awake hook without waiting for the 15s rescan.
            var awakeCart=new ZDO{prefab="Cart",m_uid=new ZDOID{id=50},position=new Vector3(50,0,2)};
            var awakeBoat=new ZDO{prefab="Karve",m_uid=new ZDOID{id=51},position=new Vector3(51,0,2)};
            var rock=new ZDO{prefab="Rock",m_uid=new ZDOID{id=52},position=new Vector3(52,0,2)};
            objects.Add(awakeCart);objects.Add(awakeBoat);objects.Add(rock);
            var cartView=new ZNetView{data=awakeCart};
            var boatView=new ZNetView{data=awakeBoat};
            ZNet.instance.host=false;
            Call(t,"TrackVehicle",cartView);
            ZNet.instance.host=true;
            Call(t,"TrackVehicle",new object[]{null});
            Call(t,"TrackVehicle",new ZNetView{data=null});
            Call(t,"TrackVehicle",new ZNetView{data=rock});
            CartMap.Tick(106);Call(t,"Render",args);
            Check(map.pins.Count==5,"Awake guards blocked non-server, invalid, and non-vehicle registrations");
            Call(t,"TrackVehicle",cartView);
            Call(t,"TrackVehicle",boatView);
            CartMap.Tick(107);Call(t,"Render",args);
            Check(map.pins.Count==7,"Awake immediately registered cart and boat within 1s");
        }
        static void TestBoatRescanAndSnapshots(Type t,List<ZDO> objects,Minimap map,object[] args,Sprite boat,byte[] snapshot){
            // Periodic full rescan waits 15 seconds after the last completed cycle (104 -> 119).
            var unhooked=new ZDO{prefab="Cart",m_uid=new ZDOID{id=53},position=new Vector3(53,0,2)};
            objects.Add(unhooked);
            CartMap.Tick(118.0);Call(t,"Render",args);
            Check(map.pins.Count==7,"Rescan did not run before 15s cooldown");
            CartMap.Tick(119.0);Call(t,"Render",args);
            Check(map.pins.Count==8,"Rescan ran after 15s cooldown");
            // Limit guard on Awake registration (512 per vehicle group).
            for(int id=100;id<620;id++)
                Call(t,"TrackVehicle",new ZNetView{data=new ZDO{prefab="Raft",m_uid=new ZDOID{id=id}}});
            var vehicles=(Array)t.GetField("vehicles",BindingFlags.NonPublic|BindingFlags.Static).GetValue(null);
            var raftIds=(HashSet<ZDOID>)vehicles.GetValue(1).GetType().GetField("Ids",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(vehicles.GetValue(1));
            Check(raftIds.Count==512,"Awake registration respected per-group Limit");
            objects.Clear();CartMap.Tick(135);Call(t,"Render",args);
            Check(map.pins.Count==0,"destroyed boats removed");
            CartMap.Receive(new ZPackage(snapshot),136);Call(t,"Render",args);
            Check(map.pins.Count==5 && map.pins[2].m_icon==boat && map.pins[2].m_pos.x==3,"mixed snapshot roundtrip");
            var same=map.pins.Select(p=>p.m_pos).ToList();
            CartMap.Receive(new ZPackage(CartMap.Encode(same,0).GetArray()),137);Call(t,"Render",args);
            Check(map.pins.Count==5 && map.pins.All(p=>p.m_icon==boat),"same position changed type");
            CartMap.ClearPositions();Call(t,"Render",args);
            Check(map.pins.Count==0,"boat disconnect cleanup");
            Call(t,"Reset",new object[]{null});
        }
        static void Boats(){
            var t=typeof(CartMap);
            var objects=ZDOMan.instance.carts;
            MapSync.packets.Clear();
            var map=new Minimap();
            var args=new object[]{map,map.pins,false};
            Sprite boat;byte[] snapshot;
            TestBoatTrackingAndAwake(t,objects,map,args,out boat,out snapshot);
            TestBoatRescanAndSnapshots(t,objects,map,args,boat,snapshot);
        }
        static void TestCartMarkerSizing(Type t,Minimap map){
            Call(t,"SizeMarkers",map); // off-screen
            var cart=map.pins[0].m_uiElement=new RectTransform();
            var other=new Minimap.PinData{m_uiElement=new RectTransform{localScale=new Vector3(1,1,1)}};
            map.pins.Add(other);
            map.m_mode=Minimap.MapMode.Large;
            map.LargeZoom=0.01f;Call(t,"SizeMarkers",map);
            float near=cart.localScale.x;
            map.LargeZoom=0.1f;Call(t,"SizeMarkers",map);
            float normal=cart.localScale.x;
            map.LargeZoom=1f;Call(t,"SizeMarkers",map);Call(t,"SizeMarkers",map);
            Check(near<1 && near>normal && normal>cart.localScale.x &&
                cart.localScale.x==0.4f && cart.localScale.y==0.4f,"bounded cart zoom");
            map.m_mode=Minimap.MapMode.Small;Call(t,"SizeMarkers",map);
            Check(cart.localScale.x==0.6f && other.m_uiElement.localScale.x==1,"only cart shrinks");
            map.pins.Remove(other);
        }
        static void TestCartLifecycleAndFaults(Type t,ZDO zdo,Minimap map,object[] args){
            CartMap.Tick(11);Check(MapSync.packets.Count==1,"stationary silence");
            zdo.position.x=9;CartMap.Tick(12);Call(t,"Render",args);
            Check(map.pins[0].m_pos.x==9 && MapSync.packets.Count==2,"moving marker");
            ZDOMan.instance.carts.Clear();CartMap.Tick(13);Call(t,"Render",args);
            Check(map.pins.Count==0,"despawn");
            ZNet.instance.host=false;
            CartMap.Receive(new ZPackage(MapSync.packets[0]),20);
            Call(t,"Render",args);Check(map.pins.Count==1,"remote cart");
            map.pins.Clear();Call(t,"Cleared");Call(t,"Render",args);
            Check(map.pins.Count==1,"reload");
            CartMap.Tick(51);Call(t,"Render",args);Check(map.pins.Count==0,"expired");
            ZNet.instance.host=true;
            ZDOMan.instance.fail=true;CartMap.Tick(52);
            Check(Diagnostics.events.Contains(DiagEvent.CartFailure),"failed scan isolated");
            ZDOMan.instance.fail=false;Call(t,"Reset",new object[]{null});
        }
        static void Carts(){
            var t=typeof(CartMap);
            Call(t,"Reset",new object[]{null});MapSync.packets.Clear();
            var zdo=new ZDO{position=new Vector3(6,7,8)};
            ZDOMan.instance.carts.Add(zdo);CartMap.SubscriberJoined();CartMap.Tick(10);
            var map=new Minimap();var args=new object[]{map,map.pins,false};
            Call(t,"Render",args);
            Check(map.pins.Count==1 && !map.pins[0].m_save && (bool)args[2],"transient cart");
            var pixels=map.pins[0].m_icon.texture.pixels;
            Check(pixels.Length==256&&pixels.Any(p=>p.alpha==255)&&pixels.Any(p=>p.alpha==0),"sprite pixels");
            TestCartMarkerSizing(t,map);
            TestCartLifecycleAndFaults(t,zdo,map,args);
        }
    }
}
