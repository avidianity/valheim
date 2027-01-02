using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;
using Item=ItemDrop.ItemData;

class ZPackage {
    readonly MemoryStream bytes;
    public readonly BinaryReader reader;
    public readonly BinaryWriter writer;
    public ZPackage(byte[] source=null) {
        bytes=source==null?new MemoryStream():new MemoryStream(source);
        reader=new BinaryReader(bytes);writer=new BinaryWriter(bytes);
    }
    public int Size(){return (int)bytes.Length;}
    public int GetPos(){return (int)bytes.Position;}
    public void SetPos(int pos){bytes.Position=pos;}
    public void Write(int x){writer.Write(x);}
    public int ReadInt(){return reader.ReadInt32();}
    public ushort ReadUShort(){return reader.ReadUInt16();}
    public Vector3 ReadVector3(){return new Vector3(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle());}
    public byte[] GetArray(){return bytes.ToArray();}
}
static class Stable { public static int GetStableHashCode(this string text){return text.GetHashCode();} }
class ZRpc {
    public Dictionary<string,Action<ZRpc,string>> callbacks=new Dictionary<string,Action<ZRpc,string>>();
    public string last;
    public object payload;
    public void Register<T>(string key,Action<ZRpc,T> callback){callbacks[key]=(s,x)=>callback(s,(T)(object)x);}
    public void Unregister(string key){callbacks.Remove(key);}
    public void Invoke(string key,object value){last=key;payload=value;}
}
class ZNetPeer {public ZRpc m_rpc=new ZRpc();}
class ZNet : MonoBehaviour {
    public enum ConnectionStatus {ErrorVersion}
    public static ZNet instance=new ZNet();
    public bool host=true,dedicated;
    public float SaveStartTime=10,SaveThreadStartTime=11,SaveDoneTime=13;
    public List<ZNetPeer> peers=new List<ZNetPeer>();
    public List<ZNetPeer> GetPeers(){return peers;}
    public float localQuality=1f,remoteQuality=1f;
    public void GetNetStats(out float l,out float r,out int ping,out float sent,out float received){
        l=localQuality;r=remoteQuality;ping=22;sent=42;received=81;
    }
    public ZRpc upstream;
    public bool IsDedicated(){return dedicated;}
    public bool IsServer(){return host;}
    public ZRpc GetServerRPC(){return upstream;}
}
class Trader { public class TradeItem { public string m_incrementKey; } }
class StoreGui { }
class ZNetScene : MonoBehaviour {
    public GameObject removed;
    public void Destroy(GameObject go){removed=go;}
    public static ZNetScene instance;
    public int NrOfInstances(){return 45;}
    public Dictionary<string,GameObject> prefabs=new Dictionary<string,GameObject>();
    public GameObject GetPrefab(string key){GameObject obj;return prefabs.TryGetValue(key,out obj)?obj:null;}
}
struct ZDOID { public int id; }
class ZDOVars { public static int s_rightItem=6,s_inUse=1,s_cheatedQueued=2,s_fuel=3,s_forward=4,s_rudder=5,s_pickedTime=7,s_cheated=8; }
class ZDO {
    public long owner=1;
    public float fuel;
    public void SetPosition(Vector3 p){position=p;}
    public void SetRotation(Quaternion r){}
    public void Set(int key,int x){}
    public void Set(int key,float x){}
    public float GetFloat(int key,float d){return fuel;}
    public int inUse;
    public bool cheated;
    public uint DataRevision;
    public Vector3 position;
    public ZDOID m_uid;
    public int rightItem;
    public long pickedTime;
    public long GetLong(int key,long d){return key==ZDOVars.s_pickedTime?pickedTime:d;}
    public int GetInt(int key,int d){return key==ZDOVars.s_rightItem?rightItem:(key==ZDOVars.s_cheated?(cheated?2:0):inUse);}
    private readonly HashSet<int> flags=new HashSet<int>();
    public void Set(int key,bool value){if(value)flags.Add(key);else flags.Remove(key);}
    public bool GetBool(int key,bool d){return flags.Contains(key)||cheated;}
    public long GetOwner(){return owner;}
    public void SetOwner(long sender){owner=sender;}
    public bool IsValid(){return true;}
    public Vector3 GetPosition(){return position;}
    public string prefab="Cart";
    public int GetPrefab(){return prefab.GetStableHashCode();}
}
class ZDOMan {
    public static ZDOMan instance=new ZDOMan();
    public int NrOfObjects(){return 1024;}
    public List<ZDO> carts=new List<ZDO>();
    public bool fail;
    public void ForceSendZDO(long sender,ZDOID id){}
    public bool GetAllZDOsWithPrefabIterative(string prefab,List<ZDO> found,ref int cursor){
        if(fail)throw new IOException();
        found.AddRange(carts.Where(z=>z.prefab==prefab));return true;
    }
    public ZDO GetZDO(ZDOID id){return carts.FirstOrDefault(x=>x.m_uid.id==id.id);}
}
class ZNetView : Component {
    public static bool m_forceDisableInit;
    public bool m_persistent=true;
    public ZDO data=new ZDO();
    public Action<long> grant;
    public int requests;
    public ZDO GetZDO(){return data;}
    public bool IsValid(){return data!=null;}
    public bool IsOwner(){return data.owner==1;}
    public bool HasOwner(){return data.owner!=0;}
    public void ClaimOwnership(){data.owner=1;}
    public void Register(string request,Action<long> callback){grant=callback;}
    public void InvokeRPC(string request){requests++;}
}
class Minimap:Component {
    public enum MapMode { None, Small, Large }
    public MapMode m_mode;
    public float LargeZoom;
    public enum PinType {None}
    public class PinData {
        public RectTransform m_uiElement;
        public PinType m_type;
        public bool m_save;
        public Sprite m_icon;
        public string m_name;
        public Vector3 m_pos;
    }
    public List<PinData> pins=new List<PinData>();
    public void RemovePin(PinData pin){pins.Remove(pin);}
}
class PieceTable : Component {
    public List<GameObject> m_pieces=new List<GameObject>();
    public List<Piece.PieceCategory> m_categories=new List<Piece.PieceCategory>();
}
class Piece : Component {
    public bool invalid;
    public void SetInvalidPlacementHeightlight(bool b){invalid=b;}
    public enum PieceCategory {Misc}
    public PieceCategory m_category;
    public string m_name,m_description;
    public Sprite m_icon;
    public bool m_canBeRemoved,m_noInWater,m_notOnFloor,m_groundOnly,m_clipGround;
    public bool placed=true;
    public bool IsPlacedByPlayer(){return placed;}
    public Requirement[] m_resources;
    public class Requirement {
        public ItemDrop m_resItem;
        public int m_amount,m_amountPerLevel;
        public bool m_recover;
    }
}
class Pickable : Component {
    public bool picked;
    public long m_pickedTime;
    private void SetPicked(bool state){
        picked=state;
        var view=GetComponent<ZNetView>();
        if(state&&view&&view.IsOwner())view.GetZDO().pickedTime=123456L;
    }
    public GameObject m_itemPrefab;
    public float m_respawnTimeMinutes;
}
interface Interactable {}
class Switch:Component,Interactable {}
class Container:Component,Interactable {
    public Inventory inventory=new Inventory();
    public ZNetView m_nview;
    public ZNetView m_rootObjectOverride;
    public Vagon m_wagon;
    public bool busy,accessError,allowed=true,loading;
    public int loads;
    public bool updateVisual;
    void CheckForChanges(){
        loads++;
        m_nview.data.DataRevision=updateVisual?1u:0u;
        updateVisual=false;
    }
    public bool IsInUse(){return busy;}
    public Inventory GetInventory(){return inventory;}
    bool CheckAccess(long id){
        if(accessError)throw new InvalidOperationException("Access check unavailable");
        return allowed;
    }
}
class Smelter:Component {
    public ZNetView m_nview;
    public int m_maxOre=10,m_maxFuel=20;
    public Switch m_addWoodSwitch,m_addOreSwitch;
    public ItemDrop m_fuelItem;
    public class Effect { public int played; public void Create(Vector3 pos,Quaternion rotation){played++;} }
    public Effect m_fuelAddedEffects=new Effect(),m_oreAddedEffects=new Effect();
    public class Conversion {public ItemDrop m_from;}
    public List<Conversion> m_conversion=new List<Conversion>();
    public List<string> queue=new List<string>();
    public int limit=10;
    public float fuel;
    float GetFuel(){return fuel;}
    void SetFuel(float value){fuel=value;}
    int GetQueueSize(){return queue.Count;}
    void QueueOre(string name,bool cheated){if(queue.Count<limit)queue.Add(name);}
}
namespace ValheimQoL {
    static class MapSync {
        public static bool HasSubscribers=true;
        public static List<byte[]> packets=new List<byte[]>();
        public static void SendCarts(ZPackage p){packets.Add(p.GetArray());}
        public static void Tick(){}
        public static void Shutdown(){}
        public static void Register(ZNet net,ZNetPeer peer){}
    }
    static class MapWire {
        public static void WritePosition(ZPackage p,Vector3 pos){
            p.writer.Write(pos.x);p.writer.Write(pos.y);p.writer.Write(pos.z);
        }
    }
    static class DiagnosticWire {public static void Register(ZNet net,ZNetPeer peer){}}
    static class SleepProgress {public static void Register(ZNet net,ZNetPeer peer){}}
    static class BuildChests {
        public static readonly List<Container> nearby=new List<Container>();
        public static List<Container> Nearby(Player player,bool paying){return nearby;}
        public static bool PrepareFuelChest(Container c,Player player){
            if(c.busy)Diagnostics.Event(DiagEvent.AccessDenied,4,2,c.m_nview.data.GetPrefab(),1);
            return !c.busy && c.allowed && c.m_nview.IsOwner() && ChestState.Current(c,c.m_nview.data.DataRevision);
        }
        public static void InvalidateMenus(){}
        public static void EndIntent(){BuildIntent.Current.End();}
        public static bool IsChest(Container c){return c && c.gameObject.name=="Chest";}
        public static Player Requester(long sender){return Player.m_localPlayer;}
        public static bool WardAccess(Player p,Vector3 pos){return true;}
    }
    class BuildIntent {
        public static BuildIntent Current=new BuildIntent();
        public static BuildIntent Deposit=new BuildIntent();
        public bool reserved;
        public void Begin(float now){reserved=true;}
        public void Include(Inventory bag){}
        public void End(){reserved=false;}
        public bool Keep(Inventory bag,long owner,long sender,float now){return reserved;}
    }
    static class ChestState {
        public static bool IsLoading(Container chest){return chest.loading;}
        public static bool Current(Container chest,uint revision){return !chest.loading && revision==0;}
    }
}
