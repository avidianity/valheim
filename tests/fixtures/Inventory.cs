using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Item=ItemDrop.ItemData;

struct Vector2i {
    public int x,y;
    public Vector2i(int a,int b){x=a;y=b;}
    public static bool operator ==(Vector2i a,Vector2i b){return a.x==b.x && a.y==b.y;}
    public static bool operator !=(Vector2i a,Vector2i b){return !(a==b);}
    public override bool Equals(object b){return base.Equals(b);}
    public override int GetHashCode(){return x*31+y;}
}
class Version {public enum Item {Current}}
class ObjectDB {
    public static ObjectDB instance=new ObjectDB();
    public Dictionary<string,GameObject> items=new Dictionary<string,GameObject>();
    public GameObject GetItemPrefab(string id){return items[id];}
}
class ItemDrop : Component {
    public static int refunded;
    public static GameObject refund;
    public static Vector3 lastDropPos;
    public static ItemDrop DropItem(ItemData item,int count,Vector3 p,Quaternion r){
        refunded+=count;refund=item.m_dropPrefab;lastDropPos=p;return refund.GetComponent<ItemDrop>();
    }
    public ItemData m_itemData=new ItemData();
    public class ItemData {
        public enum ItemType {Helmet,Chest,Legs,Shoulder,Utility,Trinket,Material,Consumable,Ammo,AmmoNonEquipable,Trophy,Misc,Fish}
        public class SharedData {
            public string m_name;
            public ItemType m_itemType=ItemType.Material;
            public float m_food,m_foodStamina,m_foodEitr,m_timedBlockBonus=2f;
            public int m_maxStackSize=50,m_maxQuality=4;
            public PieceTable m_buildPieces;
        }
        public SharedData m_shared=new SharedData();
        public int m_stack=1,m_quality=1,m_variant,m_worldLevel;
        public bool m_equipped,m_cheated;
        public GameObject m_dropPrefab;
        public Vector2i m_gridPos;
        public Sprite GetIcon(){return new Sprite();}
        public ItemData Clone(){return (ItemData)MemberwiseClone();}
        public bool IsSameType(ItemData other){return m_shared.m_name==other.m_shared.m_name;}
        public static Tuple<string,ItemData> Load(ZPackage packet,Version.Item version){
            var id=packet.reader.ReadString();
            var item=ObjectDB.instance.GetItemPrefab(id).GetComponent<ItemDrop>().m_itemData.Clone();
            item.m_gridPos=new Vector2i(packet.ReadInt(),packet.ReadInt());
            item.m_stack=packet.ReadInt();item.m_variant=packet.ReadInt();
            return Tuple.Create(id,item);
        }
    }
}
class Inventory {
    readonly List<Item> items=new List<Item>();
    public Action m_onChanged;
    int width,height;
    public bool failSave;
    public static bool corrupt;
    public Inventory(string name="",Sprite sprite=null,int w=8,int h=4){width=w;height=h;}
    public int GetHeight(){return height;}
    public int GetWidth(){return width;}
    public void SetHeight(int h){height=h;}
    public List<Item> GetAllItems(){return items;}
    public Item GetItemAt(int x,int y){return items.FirstOrDefault(i=>i.m_gridPos==new Vector2i(x,y));}
    public int NrOfItems(){return items.Count;}
    public float GetTotalWeight(){return items.Count;}
    public int CountItems(string id,int quality,bool all){return items.Where(i=>id==null||i.m_shared.m_name==id).Sum(i=>i.m_stack);}
    public bool ContainsItem(Item item){return items.Contains(item);}
    public bool ContainsItemByName(string id){return items.Any(i=>i.m_shared.m_name==id);}
    public bool HaveItem(string name,bool world){return ContainsItemByName(name);}
    public int GetEmptySlots(){return width*height-items.Count;}
    public bool AddItem(Item item){items.Add(item);return true;}
    public bool RemoveItem(Item item,int n){
        if(!items.Contains(item)||item.m_stack<n)return false;
        if(n==item.m_stack)items.Remove(item);else item.m_stack-=n;
        if(m_onChanged!=null)m_onChanged();
        return true;
    }
    public void MoveItemToThis(Inventory bag,Item item){bag.items.Remove(item);items.Add(item);}
    public void MoveItemToThis(Inventory bag,Item item,int count,int x,int y){
        var stack=GetItemAt(x,y);
        stack.m_stack+=count;item.m_stack-=count;
        if(item.m_stack==0)bag.items.Remove(item);
    }
    public void UpdateTotalWeight(){}
    // Simplified record stream for testing slot separation and recovery logic.
    public void Save(ZPackage data){
        if(failSave || data==null)throw new IOException();
        data.Write(108); data.writer.Write((ushort)items.Count);
        foreach(var i in items){
            data.writer.Write(i.m_shared.m_name);data.Write(i.m_gridPos.x);data.Write(i.m_gridPos.y);
            data.Write(i.m_stack);data.Write(i.m_variant);
        }
    }
    public void Load(ZPackage data){
        ZNetView.m_forceDisableInit=true;
        var version=(Version.Item)data.ReadInt();
        int n=data.ReadUShort();
        for(int k=0;k<n;k++){
            var item=Item.Load(data,version).Item2;
            if(corrupt)item.m_variant++;
            items.Add(item);
        }
    }
}
class HitData {
    public enum HitType { Undefined=0, EnemyHit=1, PlayerHit=2, Fall=3, Drowning=4, Burning=5, Freezing=6, Poisoned=7, Water=8, Smoke=9, EdgeOfWorld=10, Impact=11, Cart=12, Tree=13, Self=14, Structural=15, Turret=16, Boat=17, Stagger=18 }
    public HitType m_hitType;
    public float totalDamage;
    public float GetTotalDamage(){return totalDamage;}
}
class TombStone:Component {}
class Humanoid:Character {
    public Attack m_currentAttack,m_previousAttack;
    public float m_attackDrawTime;
    public Item m_hiddenLeftItem,m_hiddenRightItem;
    public Item rightItem,blocker;
    public bool noBlocker;
    public Item GetRightItem(){return rightItem;}
    public Item GetCurrentBlocker(){return noBlocker?null:(blocker??rightItem??new Item());}
    public Vector3 GetAimDir(Vector3 fromPoint){return lookDir;}
}
class Player:Humanoid {
    public float m_maxPlaceDistance=5,m_removePressedTime;
    public int m_placeRayMask,m_buildRemoveDebt;
    public enum PlacementStatus { Valid, Invalid, MoreSpace }
    public PlacementStatus m_placementStatus;
    public Heightmap.Biome biome=Heightmap.Biome.Meadows;
    public float staminaPct=1f;
    public Heightmap.Biome GetCurrentBiome(){return biome;}
    public float GetStaminaPercentage(){return staminaPct;}
    public static Player m_localPlayer;
    public static List<Player> allPlayers=new List<Player>();
    public static List<Player> GetAllPlayers(){return allPlayers;}
    public Inventory inventory=new Inventory();
    public Dictionary<string,string> m_customData=new Dictionary<string,string>();
    public string rows,message;
    public bool dead,attacking,inBed;
    public float m_maxInteractDistance=4, weight=300;
    public GameObject hover;
    public Inventory GetInventory(){return inventory;}
    public GameObject GetHoverObject(){return hover;}
    public bool TryGetUniqueKeyValue(string key,out string result){result=rows;return rows!=null;}
    public long GetPlayerID(){return 1;}
    public override bool IsDead(){return dead;}
    public bool InBed(){return inBed;}
    public bool InCutscene(){return false;}
    public override bool InAttack(){return attacking;}
    public bool swimming,blocking,drawing;
    public override bool IsSwimming(){return swimming;}
    public override bool IsBlocking(){return blocking;}
    public override bool IsDrawingBow(){return drawing;}
    public override bool InDodge(){return dodging;}
    public bool TakeInput(){return !dead;}
    public Item queuedEquip;
    public bool IsItemEquiped(Item item){return item.m_equipped;}
    public bool IsEquipActionQueued(Item item){return ReferenceEquals(queuedEquip,item);}
    public void UseItem(Inventory bag,Item item,bool equip){item.m_equipped=true;}
    public float GetMaxCarryWeight(){return weight;}
    public void Message(MessageHud.MessageType type,string text){message=text;}
}
class InventoryGrid:Component {
    public Inventory bag;
    public Inventory GetInventory(){return bag;}
    public Vector2i m_selected;
    public bool jumpToNextContainer;
    public Action<Vector2i> OnMoveToLowerInventoryGrid;
    public RectTransform m_gridRoot;
    public float m_elementSpace=64;
}
class InventoryElement:Component { public bool m_used; }
class InventoryGui:Component {
    public static InventoryGui instance;
    public static bool open;
    public InventoryGrid m_playerGrid;
    public RectTransform m_player;
    public bool IsSplitDropping {get;set;}
    public void SetupDragItem(Item item,Inventory inventory,int amount){}
    public static bool IsVisible(){return open;}
}
