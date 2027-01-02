# Compile unmodified map sources against a controllable clock, UI model and
# message recorder. The packet and save files use real .NET binary streams.
$ErrorActionPreference = 'Stop'
$source = @'
#pragma warning disable 0649
using System;
using System.Linq;
using System.IO;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using PinData = Minimap.PinData;

namespace HarmonyLib {
    [AttributeUsage(AttributeTargets.All, AllowMultiple = true)]
    class HarmonyPatch : Attribute { public HarmonyPatch(params object[] args) {} }
    class HarmonyPrefix : Attribute {}
    class HarmonyPostfix : Attribute {}
    class HarmonyFinalizer : Attribute {}
    class HarmonyPriority : Attribute { public HarmonyPriority(int p) {} }
    static class Priority { public const int High = 600; }
    static class AccessTools {
        public static FieldInfo Field(Type t,string name) { return t.GetField(name); }
        public static MethodInfo Method(Type t,string name,Type[] args=null) { return args==null?t.GetMethod(name):t.GetMethod(name,args); }
    }
}
namespace BepInEx { static class Paths { public static string ConfigPath; } }
namespace GUIFramework { class GuiInputField { public string text; public bool wasCanceled; } }
namespace UnityEngine {
    class Object {
        public bool destroyed;
        public static implicit operator bool(Object o) { return o != null && !o.destroyed; }
        public static void Destroy(Object o) { o.destroyed=true; }
    }
    class Component : Object {
        public GameObject gameObject;
        public RectTransform transform { get { return gameObject.transform; } }
    }
    class RectTransform : Component {
        public Vector3 localScale;
        public Vector2 anchorMin,anchorMax,pivot,anchoredPosition,sizeDelta,offsetMin,offsetMax;
        public void SetParent(RectTransform other,bool keep) {}
    }
    class GameObject : Object {
        public bool activeInHierarchy=true;
        public RectTransform transform;
        public GameObject(string name,params Type[] components) { transform=new RectTransform { gameObject=this }; }
        public T GetComponent<T>() where T:Component,new() {
            return typeof(T)==typeof(RectTransform) ? transform as T : AddComponent<T>();
        }
        public T AddComponent<T>() where T:Component,new() { return new T { gameObject=this }; }
        public void SetActive(bool state) { activeInHierarchy=state; }
    }
    struct Vector2 {
        public static Vector2 zero,one;
        public Vector2(float x,float y) {}
    }
    struct Vector3 {
        public float x,y,z;
        public Vector3(float a,float b,float c) { x=a; y=b; z=c; }
        public float sqrMagnitude { get { return x*x+y*y+z*z; } }
        public static float Distance(Vector3 a,Vector3 b) { return (float)Math.Sqrt(new Vector3(a.x-b.x,a.y-b.y,a.z-b.z).sqrMagnitude); }
        public override bool Equals(object other) { return other is Vector3 && this==(Vector3)other; }
        public override int GetHashCode() { return x.GetHashCode() ^ y.GetHashCode() ^ z.GetHashCode(); }
        public static bool operator ==(Vector3 a,Vector3 b) { return a.x==b.x && a.y==b.y && a.z==b.z; }
        public static bool operator !=(Vector3 a,Vector3 b) { return !(a==b); }
    }
    struct Color { public Color(float r,float g,float b,float a=1) {} }
    struct Color32 {
        public byte alpha;
        public Color32(byte r,byte g,byte b,byte a) { alpha=a; }
    }
    struct Rect { public Rect(int x,int y,int w,int h) {} }
    enum TextureFormat { RGBA32 }
    enum FilterMode { Point }
    enum TextureWrapMode { Clamp }
    enum SpriteMeshType { FullRect }
    class Texture2D : Object {
        public FilterMode filterMode;
        public TextureWrapMode wrapMode;
        public Color32[] pixels;
        public int updates;
        public static bool unavailable;
        public Texture2D(int w,int h,TextureFormat t,bool mip) {
            if (unavailable) throw new InvalidOperationException("Graphics context unavailable");
            pixels=new Color32[w*h];
        }
        public void SetPixels32(Color32[] data) { Array.Copy(data,pixels,data.Length); }
        public void Apply(bool mip=false,bool clear=false) { updates++; }
    }
    class Sprite : Object {
        public Texture2D texture;
        public static Sprite Create(Texture2D t,Rect r,Vector2 p,float scale,int border,SpriteMeshType type) {
            return new Sprite { texture=t };
        }
    }
    enum KeyCode { LeftShift,RightShift,Escape,Return,KeypadEnter }
    static class Time { public static float unscaledTime; public static double unscaledTimeAsDouble { get { return unscaledTime; } } }
    static class Application { public static bool isBatchMode; }
}
namespace UnityEngine.UI {
    class Image : Component { public Color color; }
    class Button : Component {
        public Image targetGraphic;
        public class Click {
            public Action Handler;
            public void AddListener(Action handler) { Handler=handler; }
        }
        public Click onClick=new Click();
    }
}
namespace TMPro {
    enum TextAlignmentOptions { Center }
    class TextMeshProUGUI : TMP_Text {}
    class TMP_Text : Component {
        public string text;
        public object font;
        public RectTransform rectTransform { get { return transform; } }
        public TextAlignmentOptions alignment;
        public Color color;
        public float fontSize;
        public bool raycastTarget;
    }
}
static class ZInput {
    public static KeyCode? Key;
    public static bool GetKey(KeyCode key,bool repeat) { return Key==key; }
    public static bool GetKeyDown(KeyCode key,bool repeat) { return false; }
    public static bool GetButton(string key) { return false; }
    public static bool IsGamepadActive() { return false; }
}
static class Utils {
    public static float DistanceXZ(Vector3 a,Vector3 b) {
        return (float)Math.Sqrt((a.x-b.x)*(a.x-b.x)+(a.z-b.z)*(a.z-b.z));
    }
}
class MessageHud { public enum MessageType { Center } }
class Player : UnityEngine.Object {
    public static Player m_localPlayer = new Player();
    public long GetPlayerID() { return 44; }
    public int messages;
    public void Message(MessageHud.MessageType type,string text) { messages++; }
}
class Minimap : UnityEngine.Object {
    public enum MapMode { None, Small, Large }
    public MapMode m_mode;
    public float LargeZoom;
    public static Minimap instance;
    public enum PinType { Icon0,Icon1,Icon2,Icon3,Death,Bed,Icon4,Shout,None }
    public struct Author { public bool IsValid; }
    public class Label { public TMP_Text PinNameText=new TMP_Text(); }
    public class PinData {
        public string m_name;
        public Vector3 m_pos;
        public bool m_checked,m_save;
        public PinType m_type;
        public long m_ownerID;
        public Author m_author;
        public Sprite m_icon;
        public RectTransform m_uiElement = new GameObject("marker").transform;
        public Label m_NamePinData=new Label();
    }
    public int m_textureSize=256;
    public bool m_hasGenerated=true;
    public BitArray m_explored=new BitArray(65536),m_exploredOthers=new BitArray(65536);
    public Texture2D m_fogTexture=new Texture2D(256,256,TextureFormat.RGBA32,false);
    public GameObject m_largeRoot=new GameObject("map");
    public TMP_Text m_biomeNameLarge=new TMP_Text();
    public bool[] m_visibleIconTypes=new bool[9];
    public List<PinData> m_pins=new List<PinData>();
    public PinData m_namePin,closest;
    public void HidePinTextInput(bool delay) { m_namePin=null; }
    public PinData GetClosestPinToCursor() { return closest; }
    public Func<PinData> openEditor;
    public void ShowPinNameInput(Vector3 pos) { m_namePin=openEditor(); }
    public bool ExploreOthers(int x,int y) {
        int pixel=y*m_textureSize+x;
        bool fresh=!m_exploredOthers[pixel];
        m_exploredOthers[pixel]=true;
        return fresh;
    }
    public PinData AddPin(Vector3 p,PinType type,string name,bool save,bool check) {
        m_visibleIconTypes[(int)type]=true;
        var pin=new PinData {m_pos=p,m_type=type,m_name=name,m_save=save,m_checked=check};
        m_pins.Add(pin);
        return pin;
    }
    public void RemovePin(PinData pin) { m_pins.Remove(pin); }
}
class ZPackage {
    readonly MemoryStream stream = new MemoryStream();
    readonly BinaryWriter writer;
    readonly BinaryReader reader;
    public ZPackage() { writer=new BinaryWriter(stream); reader=new BinaryReader(stream); }
    public ZPackage(byte[] bytes) : this() { writer.Write(bytes); stream.Position=0; }
    public byte[] GetArray() { return stream.ToArray(); }
    public int Size() { return (int)stream.Length; }
    public int GetPos() { return (int)stream.Position; }
    public void Write(int n) { writer.Write(n); }
    public void Write(string s) { writer.Write(s); }
    public void Write(bool b) { writer.Write(b); }
    public void Write(byte[] b) { writer.Write(b.Length); writer.Write(b); }
    public int ReadInt() { return reader.ReadInt32(); }
    public bool ReadBool() { return reader.ReadBoolean(); }
    public string ReadString() { return reader.ReadString(); }
    public Vector3 ReadVector3() { return new Vector3(reader.ReadSingle(),reader.ReadSingle(),reader.ReadSingle()); }
    public byte[] ReadByteArray(int n) { return reader.ReadBytes(n); }
}
class ZRpc {
    readonly Dictionary<string,Delegate> routes=new Dictionary<string,Delegate>();
    public bool broken;
    public bool IsConnected() { return true; }
    public readonly List<Tuple<string,object[]>> outgoing=new List<Tuple<string,object[]>>();
    public void Register(string name,Action<ZRpc> handler) { routes.Add(name,handler); }
    public void Register<T>(string name,Action<ZRpc,T> handler) { routes.Add(name,handler); }
    public void Register<T,U>(string name,Action<ZRpc,T,U> handler) { routes.Add(name,handler); }
    public void Invoke(string name,params object[] args) {
        if (broken) throw new IOException("Simulated disconnected peer");
        outgoing.Add(Tuple.Create(name,args));
    }
    public void Receive(string method,params object[] args) {
        var values=new List<object>{this};
        foreach (var arg in args) values.Add(arg is ZPackage ? new ZPackage(((ZPackage)arg).GetArray()) : arg);
        routes["ValheimQoL.Map."+method].DynamicInvoke(values.ToArray());
    }
    public int Count(string method) { return outgoing.Count(x=>x.Item1=="ValheimQoL.Map."+method); }
    public object[] Last(string method) { return outgoing.Last(x=>x.Item1=="ValheimQoL.Map."+method).Item2; }
}
class ZNetPeer {
    public ZRpc m_rpc=new ZRpc();
    public bool ready=true;
    public bool IsReady() { return ready; }
}
class ZNet : UnityEngine.Object {
    public bool enabled = true;
    public static ZNet instance;
    public bool host,failServer;
    public long world;
    public ZRpc upstream;
    public bool IsServer() { if (failServer) throw new InvalidOperationException("Simulated net fault"); return host; }
    public long GetWorldUID() { return world; }
    public ZRpc GetServerRPC() { return upstream; }
    public static bool IsOpenServer() { return true; }
    public static object GetWorldIfIsHost() { return instance.host ? instance : null; }
}
static class Names { public static int GetStableHashCode(this string name) { return name.GetHashCode(); } }
struct ZDOID { public int value; }
class ZDO {
    public ZDOID m_uid;
    public Vector3 pos;
    public int GetPrefab() { return "Cart".GetStableHashCode(); }
    public Vector3 GetPosition() { return pos; }
    public bool IsValid() { return true; }
}
class ZNetView : UnityEngine.Object {
    public ZDO zdo;
    public bool IsValid() { return zdo != null && zdo.IsValid(); }
    public ZDO GetZDO() { return zdo; }
}
class Vagon : UnityEngine.Object {}
class Ship : UnityEngine.Object {}
class ZDOMan {
    public static ZDOMan instance=new ZDOMan();
    public bool loading;
    public Dictionary<ZDOID,ZDO> objects = new Dictionary<ZDOID,ZDO>();
    public bool GetAllZDOsWithPrefabIterative(string name,List<ZDO> result,ref int cursor) {
        if (loading) throw new InvalidOperationException("World objects not available");
        if (cursor++==0) return false;
        result.AddRange(objects.Values);
        return true;
    }
    public ZDO GetZDO(ZDOID id) { ZDO value; objects.TryGetValue(id,out value); return value; }
}
namespace Fixture.ValheimQoL {
    static class FeatureHandshake {
        public static bool CompatibleWorld=true;
        public static bool Matches(ZRpc peer) { return CompatibleWorld; }
    }
    static class Plugin {
        public static bool SharedMap=true;
        internal static class Log {
            public static void LogInfo(string s) {}
            public static void LogWarning(string s) {}
            public static void LogError(string s) {}
        }
    }
    static class Diagnostics {
        public static List<DiagEvent> events=new List<DiagEvent>();
        public static Dictionary<DiagEvent,int[]> samples=new Dictionary<DiagEvent,int[]>();
        public static void Count(DiagEvent code,int amount=1) { events.Add(code); }
        public static void Event(DiagEvent code,params int[] args) { events.Add(code); samples[code]=args; }
        public static void Elapsed(DiagEvent code,long start) { events.Add(code); }
        public static long StartTimer() { return 1; }
    }
}
'@
# Wrap each file separately so its own using directives and line numbers survive.
foreach ($name in 'MapSync','MapPins','MapShareButton','MapImports','MapExploration','MapStore','MapRemovals','MapWire','CartMap','CartIcon','DiagRecord') {
    $path=(Resolve-Path "$PSScriptRoot\..\src\$name.cs").Path
    $source += "`nnamespace Fixture {`n#line 1 `"$path`"`n" + (Get-Content $path -Raw) + "`n#line default`n}`n"
}
$source += @'
namespace Fixture.ValheimQoL {
public static class MapScenario {
    static void Check(bool ok,string why) { if(!ok) throw new Exception(why); }
    static object Run(Type type,string method,params object[] args) {
        return type.GetMethod(method,BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,args);
    }
    static T Read<T>(Type type,string field) {
        return (T)type.GetField(field,BindingFlags.NonPublic|BindingFlags.Static).GetValue(null);
    }
    static readonly Type pins = typeof(MapPins);
    static ZNetPeer AddPeer() {
        var peer = new ZNetPeer();
        MapSync.Register(ZNet.instance,peer);
        return peer;
    }
    static void Tick(float now) { Time.unscaledTime=now; MapSync.Tick(); }
    static void Close() {
        Run(typeof(MapSync),"Close");
        Run(typeof(CartMap),"Reset",new object[]{null});
        Check(!MapSync.Ready && !MapSync.CanImport && !MapSync.HasSubscribers,"Leaked session state");
    }
    static SharedPin NewPin(string name) {
        return new SharedPin { Name=name,Type=2,Id=Guid.NewGuid().ToString("N"),Position=new Vector3(1,2,3) };
    }
    static void TestRejoin(ZRpc srv,Minimap map) {
        var shared=NewPin("Shared");
        MapPins.Apply(map,shared);
        map.m_namePin=map.m_pins.Single();
        var draft=map.AddPin(shared.Position,Minimap.PinType.Icon1,"Waiting",true,false);
        Run(pins,"Placed",map,draft);
        draft.m_save=true;
        Tick(21);
        var canonical=LastPin(srv);
        canonical.Revision=1;
        foreach(int delay in new[]{2,5,15,15,2}) {
            int joins=srv.Count("Join");
            Minimap.PinData naming=null;
            if(joins==1) {
                naming=map.AddPin(shared.Position,Minimap.PinType.Icon1,"",true,false);
                Run(pins,"Placed",map,naming);
                map.m_namePin=naming;
            }
            srv.Receive("Begin",-1);
            srv.Receive("Begin",-1);
            Check(!MapSync.Ready && map.m_namePin==null,"Reset left shared or draft editor open");
            if(naming!=null) Check(!map.m_pins.Contains(naming),"Reset left unsaved draft pin");
            Tick(Time.unscaledTime+delay-0.5f);
            Check(srv.Count("Join")==joins,"Premature rejoin");
            Tick(Time.unscaledTime+0.5f);
            Check(srv.Count("Join")==joins+1,"Missed rejoin");
            srv.Receive("Begin",65536);
            if(joins==4) srv.Receive("Loaded");
        }
        var distant=NewPin(canonical.Name);
        distant.Type=canonical.Type;
        distant.Position=new Vector3(2,2,3);
        MapPins.Apply(map,distant);
        Check(draft.m_save && map.m_pins.Count==2,"Distant marker adopted");
        canonical.Position=new Vector3(1.001f,2,3);
        MapPins.Apply(map,canonical);
        Check(map.m_pins.Count==2 && map.m_pins.Contains(draft) && !draft.m_save,"Unacknowledged proposal duplicated");
    }
    static void Host() {
        ZNet.instance=new ZNet {host=true,world=123};
        Minimap.instance=null;
        var avatar=Player.m_localPlayer;
        Player.m_localPlayer=null;
        CartMap.Tick(1);
        Player.m_localPlayer=avatar;
        var a=AddPeer();
        var b=AddPeer();
        var first=a.m_rpc;
        var second=b.m_rpc;
        a.ready=false;
        first.Receive("Join",65536);
        Check(!MapSync.HasSubscribers,"Unready peer subscribed");
        a.ready=true;
        first.Receive("Join",42);
        Check((int)first.Last("Begin")[0]==0,"Invalid resolution accepted");
        first.Receive("Join",65536);
        Check(MapSync.HasSubscribers && (int)first.Last("Begin")[0]==65536,"Map join failed");
        var start=NewPin("Meadow");
        first.Receive("Pin",MapWire.Pin(start));
        second.Receive("Join",65536);
        Check(second.Count("Begin")==0,"Uncommitted snapshot published");
        Tick(1);
        Check(first.Count("Pin")==1 && second.Count("Begin")==1,"Missing durable confirmation");
        Tick(2);
        Check(second.Count("Pin")==1 && second.Count("Loaded")==1,"Incomplete late-join snapshot");
        var area=MapWire.Area(0,new byte[]{4,0,2});
        first.Receive("Area",area);
        first.Receive("Area",area);
        Check(first.Count("Area")==0 && second.Count("Area")==1,"Duplicate or reflected area");
        var copy=NewPin("Meadow");
        second.Receive("Pin",MapWire.Pin(copy));
        Tick(3);
        Check(second.Count("Resolution")==1 && (string)second.Last("Resolution")[0]==copy.Id,"Wrong duplicate receipt");
        var canonical=MapWire.ReadPin(new ZPackage(((ZPackage)second.Last("Resolution")[1]).GetArray()));
        Check(canonical.Id==start.Id && canonical.Revision==1,"Duplicate not resolved");
        first.Receive("Pin",new ZPackage());
        second.Receive("Area",new ZPackage());
        Check(Diagnostics.events.Contains(DiagEvent.MapPacketRejected),"Bad packets not reported");
        for(int i=0;i<105;i++) first.Receive("Area",area);
        Tick(5);
        Check(first.Count("ResendArea")==1,"Rate limit failed to request a snapshot");
        var car=new ZDO {m_uid=new ZDOID{value=1},pos=new Vector3(1,2,3)};
        ZDOMan.instance.objects.Add(car.m_uid,car);
        CartMap.Tick(5);
        CartMap.Tick(6);
        int deliveries=second.Count("Carts");
        Check(deliveries>0 && Diagnostics.samples[DiagEvent.CartPopulation][2]==0,"Server CartPopulation records c=0");
        CartMap.Tick(7);
        Check(second.Count("Carts")==deliveries,"Stationary cart spam");
        first.broken=true;
        car.pos=new Vector3(3,2,1);
        CartMap.Tick(8);
        Check(second.Count("Carts")==deliveries+1 && Diagnostics.events.Contains(DiagEvent.CartSendFailed),"Peer failure stopped cart forwarding");
        first.broken=false;
        car.pos=new Vector3(float.NaN,0,0);
        CartMap.Tick(9);
        Check(Diagnostics.events.Contains(DiagEvent.CartInvalid),"Invalid server position reached clients");
        ZDOMan.instance.objects.Clear();
        ZDOMan.instance.loading=true;
        CartMap.Tick(15);
        ZDOMan.instance.loading=false;
        var tickFail=Diagnostics.samples[DiagEvent.CartFailure];
        Check(Diagnostics.events.Contains(DiagEvent.CartFailure) && tickFail[0]==1 && tickFail[3]==1 &&
            MapSync.HasSubscribers,"Scan failure packed stage=1 isServer=1 without affecting subscribers");
        Run(typeof(MapSync),"Disconnect",ZNet.instance,a);
        Run(typeof(MapSync),"Disconnect",ZNet.instance,b);
        Close();
    }
    static SharedPin LastPin(ZRpc rpc) {
        return MapWire.ReadPin(new ZPackage(((ZPackage)rpc.Last("Pin")[0]).GetArray()));
    }
    static void Client() {
        ZNet.instance=new ZNet { world=124 };
        var host=AddPeer();
        var rpc=ZNet.instance.upstream=host.m_rpc;
        var other=AddPeer().m_rpc;
        var map=Minimap.instance=new Minimap();
        map.m_explored[0]=true;
        map.m_explored[65535]=true;
        Tick(1);
        Check((int)rpc.Last("Join")[0]==65536,"Client did not negotiate pixel count");
        other.Receive("Begin",65536);
        rpc.Receive("Begin",262144);
        Check(!MapSync.Ready,"Foreign or mismatched map accepted");
        rpc.Receive("Begin",65536);
        Check(MapSync.Ready && !MapSync.CanImport,"Imported before initial pins arrived");
        Tick(2);
        int offset;
        var initial=MapWire.ReadArea(new ZPackage(((ZPackage)rpc.Last("Area")[0]).GetArray()),8192,out offset);
        Check(offset==0 && initial.Length==8192 && initial[0]==1 && initial[8191]==128,"Wrong initial exploration bits");
        other.Receive("Area",MapWire.Area(0,new byte[]{16}));
        rpc.Receive("Area",MapWire.Area(0,new byte[]{3}));
        Tick(3);
        Check(!map.m_exploredOthers[0] && map.m_exploredOthers[1] && !map.m_exploredOthers[4],"Exploration crossed ownership boundaries");
        Check(map.m_fogTexture.updates==1,"Missing fog refresh");
        rpc.Receive("Area",MapWire.Area(0,new byte[]{2}));
        Tick(4);
        Check(map.m_fogTexture.updates==1,"Repeated exploration redrew fog");
        Run(typeof(MapExploration),"Discovered",map,8,1,true);
        Tick(5);
        var delta=MapWire.ReadArea(new ZPackage(((ZPackage)rpc.Last("Area")[0]).GetArray()),8192,out offset);
        Check(offset==33 && delta.Length==1 && delta[0]==1,"Exploration delta was not packed");
        rpc.Receive("ResendArea");
        Tick(6);
        Check(rpc.Count("Area")==3,"Server resend request ignored");

        var camp=NewPin("Camp");
        camp.Revision=1;
        rpc.Receive("Pin",MapWire.Pin(camp));
        rpc.Receive("Loaded");
        Check(!MapSync.CanImport,"Queued markers were not drained before import");
        Tick(7);
        Check(MapSync.CanImport && map.m_pins.Count==1 && !map.m_visibleIconTypes[2],"Sync changed pin filters");
        var shared=map.m_pins.Single();
        Check(!shared.m_save && shared.m_name=="Camp","Shared marker leaked into profile");
        object[] hit={map,camp.Position,3f,true,null};
        Run(pins,"IncludeShared",hit);
        Check(hit[4]==shared,"Shared marker was not selectable");
        shared.m_uiElement.gameObject.SetActive(false);
        hit[4]=null;
        Run(pins,"IncludeShared",hit);
        Check(hit[4]==null,"Hidden marker selectable");
        shared.m_uiElement.gameObject.SetActive(true);

        var duplicate=map.AddPin(camp.Position,Minimap.PinType.Icon2,camp.Name,true,false);
        // Equality and hashing must still agree when keys are boxed by a
        // non-generic collection, including markers at different altitudes.
        var key=pins.GetNestedType("PinKey",BindingFlags.NonPublic).GetConstructors(BindingFlags.NonPublic|BindingFlags.Instance).Single();
        var index=new Hashtable();
        index.Add(key.Invoke(new object[]{shared}),shared);
        Check(index[key.Invoke(new object[]{duplicate})]==shared,"Equivalent marker keys lost in index");
        duplicate.m_pos=new Vector3(1,3,3);
        Check(!index.Contains(key.Invoke(new object[]{duplicate})),"Merge crossed altitude");
        duplicate.m_pos=camp.Position;
        var personal=map.AddPin(new Vector3(34,1,9),Minimap.PinType.Icon0,"Tin",true,false);
        var secret=map.AddPin(camp.Position,Minimap.PinType.Icon1,"!Private",true,false);
        var imported=map.AddPin(camp.Position,Minimap.PinType.Icon3,"Imported",true,false);
        imported.m_ownerID=95;
        Tick(8);
        var button=Read<Button>(pins,"shareButton");
        var label=Read<TMP_Text>(pins,"shareLabel");
        Check(button.gameObject.activeInHierarchy && label.text.EndsWith("(2)"),"Share button included other people's or private pins");
        button.onClick.Handler();
        Check(label.text=="Confirm sharing 2?" && rpc.Count("Pin")==0,"First click shared markers");
        Tick(17);
        Check(label.text.EndsWith("(2)"),"Expired confirmation still active");
        button.onClick.Handler();
        button.onClick.Handler();
        Check(!map.m_pins.Contains(duplicate) && !button.gameObject.activeInHierarchy,"Duplicate stayed or button remained visible");
        Tick(18);
        var proposed=LastPin(rpc);
        Check(personal.m_save && proposed.Name=="Tin" && rpc.Count("Pin")==1,"Data lost before receipt");
        proposed.Revision=1;
        rpc.Receive("Pin",MapWire.Pin(proposed));
        Tick(19);
        Check(!personal.m_save && secret.m_save && imported.m_save && !button.gameObject.activeInHierarchy,"Receipt changed unrelated pins");

        object[] table={map.m_pins,null};
        Run(pins,"FilterTable",table);
        Check(!((List<PinData>)table[0]).Contains(secret),"Private pin leaked to table");
        Run(pins,"RestoreTable",table);
        Check(table[0]==map.m_pins && secret.m_save,"Table filtering changed profile");
        Editor(map,rpc,shared,camp);
        CartClient(map,rpc,other);
        Run(typeof(MapSync),"Disconnect",ZNet.instance,host);
        Check(!MapSync.Ready && !MapSync.CanImport && !map.m_pins.Contains(personal),"Disconnected client kept shared pins");
        Close();
    }
    static void Editor(Minimap map,ZRpc rpc,PinData shared,SharedPin camp) {
        map.closest=shared;
        map.openEditor=delegate {
            object[] reuse={map,null};
            Check(!(bool)Run(pins,"ReusePin",reuse),"Rename allocated a new pin");
            return (PinData)reuse[1];
        };
        var input=new GUIFramework.GuiInputField();
        object[] click={map,null,input,3f};
        Check((bool)Run(pins,"Rename",click),"Regular click intercepted");
        ZInput.Key=KeyCode.LeftShift;
        map.closest=new PinData();
        Check((bool)Run(pins,"Rename",click),"Untracked pin opened rename editor");
        map.closest=shared;
        Check(!(bool)Run(pins,"Rename",click) && input.text==camp.Name && map.m_namePin==shared,"Shift-click did not edit the shared marker");
        var update=camp.Copy();
        update.Revision++;
        update.Name="Docks";
        rpc.Receive("Pin",MapWire.Pin(update));
        Tick(20);
        Check(map.m_pins.Contains(shared) && shared.m_name=="Camp","Remote edit interrupted local typing");
        map.m_namePin=null;
        Run(typeof(MapSync),"NamedPin");
        Tick(21);
        Check(!map.m_pins.Contains(shared) && map.m_pins.Any(x=>x.m_name=="Docks"),"Deferred edit not applied");
        var cancelled=map.AddPin(camp.Position,Minimap.PinType.Icon0,"",true,false);
        Run(pins,"Placed",map,cancelled);
        Check(!cancelled.m_save,"Draft escaped to profile");
        ZInput.Key=KeyCode.Escape;
        Run(pins,"Submitting",cancelled,input);
        Run(pins,"RefreshLabel",map,cancelled);
        Run(pins,"Submitted");
        Check(!map.m_pins.Contains(cancelled),"Escape committed draft");
        // Another player shared a matching marker after our upload was sent.
        var duplicate=map.AddPin(camp.Position,Minimap.PinType.Icon2,"Docks",true,false);
        Run(pins,"Placed",map,duplicate);
        input.text="Docks";
        ZInput.Key=KeyCode.Return;
        Run(pins,"Submitting",duplicate,input);
        Run(pins,"RefreshLabel",map,duplicate);
        Run(pins,"Submitted");
        Tick(21.25f);
        var pending=LastPin(rpc);
        rpc.Receive("Resolution",pending.Id,new ZPackage(new byte[]{1}));
        Tick(21.5f);
        Check(duplicate.m_save && map.m_pins.Contains(duplicate),"Bad resolution discarded personal marker");
        rpc.Receive("Resolution",pending.Id,MapWire.Pin(update));
        Tick(21.75f);
        Check(!map.m_pins.Contains(duplicate) && map.m_pins.Count(x=>x.m_name=="Docks")==1,"Canonical duplicate unresolved");
        var draft=map.AddPin(camp.Position,Minimap.PinType.Icon1,"Mine",true,false);
        Run(pins,"Placed",map,draft);
        ZInput.Key=KeyCode.Return;
        input.text="Mine";
        Run(pins,"Submitting",draft,input);
        Run(pins,"RefreshLabel",map,draft);
        Run(pins,"Submitted");
        Tick(22);
        var proposal=LastPin(rpc);
        Check(proposal.Name=="Mine" && draft.m_save,"Draft not submitted");
        rpc.Receive("Resolution",proposal.Id,new ZPackage());
        Tick(23);
        Check(draft.m_save && Player.m_localPlayer.messages==1,"Rejected pin lost local copy");
        var privatePin=map.AddPin(camp.Position,Minimap.PinType.Icon1,"redacted",true,false);
        Run(pins,"Placed",map,privatePin);
        input.text="<redacted>";
        Run(pins,"Submitting",privatePin,input);
        Run(pins,"RefreshLabel",map,privatePin);
        Run(pins,"Submitted");
        Tick(24);
        Check(privatePin.m_name=="!redacted" && privatePin.m_NamePinData.PinNameText.text==privatePin.m_name,"Private input leaked after sanitizing");
        Run(pins,"Clearing",map);
        map.m_pins.RemoveAll(x=>!x.m_save);
        MapPins.Reloaded(map);
        Check(map.m_pins.Count(x=>x.m_name=="Docks")==1 && map.m_pins.Count(x=>x.m_name=="Tin")==1,"Reload lost shared entries");
        var dock=map.m_pins.Single(x=>x.m_name=="Docks");
        map.RemovePin(dock);
        Run(pins,"OnRemovePin",map,true);
        Run(typeof(MapSync),"RemovedPin",true);
        Tick(25);
        var removal=LastPin(rpc);
        Check(removal.Deleted && removal.Id==camp.Id && removal.Revision==2,"Wrong delete sent after reload");
        removal.Revision++;
        rpc.Receive("Pin",MapWire.Pin(removal));
        Tick(26);
        Check(!map.m_pins.Any(x=>x.m_name=="Docks"),"Removed pin came back on echo");
    }
    static void ReopenAsHost() {
        // Open the previous dedicated world as a player host, using its last
        // committed exploration and marker snapshots rather than an empty map.
        ZNet.instance=new ZNet {host=true,world=123};
        var map=Minimap.instance=new Minimap();
        map.m_explored[2]=true;
        map.m_explored[5]=true;
        Tick(10);
        Check(MapSync.Ready && map.m_pins.Any(x=>x.m_name=="Meadow"),"Host lost saved discovery");
        Check(map.m_exploredOthers[17] && !map.m_exploredOthers[2],"Host lost merged exploration");
        MapExploration.Apply(map,8192,new byte[]{1});
        Tick(11);
        var late=AddPeer().m_rpc;
        late.Receive("Join",65536);
        Tick(12);
        int offset;
        var combined=MapWire.ReadArea(new ZPackage(((ZPackage)late.Last("Area")[0]).GetArray()),8192,out offset);
        Check(offset==0 && combined[0]==36 && combined[2]==2,"New peer missed host discoveries");
        var legacy=map.AddPin(new Vector3(4,1,3),Minimap.PinType.Icon1,"Legacy",true,false);
        legacy.m_ownerID=1001;
        Run(pins,"RememberImport",true,legacy);
        legacy.m_ownerID=0;
        object[] args={map.m_pins,null};
        Run(pins,"SaveImportOwners",args);
        Check(legacy.m_ownerID==1001,"Temporary legacy owner missing on save");
        Run(pins,"RestoreClaims",args[1]);
        Check(legacy.m_ownerID==0,"Claim state lost after save");
        Check(!(bool)Run(pins,"Eligible",legacy),"Legacy import became public");
        Close();

        // A resolution mismatch is recoverable. Do not destroy the file or
        // prevent a later connection carrying the correct pixel count.
        Minimap.instance=null;
        var rpc=AddPeer().m_rpc;
        rpc.Receive("Join",262144);
        Check((int)rpc.Last("Begin")[0]==0,"Wrong map resolution admitted");
        rpc.Receive("Join",65536);
        Check(MapSync.HasSubscribers,"Correct resolution could not join after mismatch");
        rpc.broken=true;
        Diagnostics.events.Clear();
        Tick(14);
        Check(Diagnostics.events.Contains(DiagEvent.MapPacketRejected) && !Diagnostics.events.Contains(DiagEvent.MapStopped) && !MapSync.HasSubscribers,
            "Failed delivery did not isolate broken peer while keeping session alive");
        Close();

        ZNet.instance.world=456;
        var file=Path.Combine(BepInEx.Paths.ConfigPath,"ValheimQoL","456.map");
        File.WriteAllBytes(file,new byte[]{1,2});
        Diagnostics.events.Clear();
        AddPeer().m_rpc.Receive("Join",65536);
        Check(!MapSync.HasSubscribers && Diagnostics.events.Contains(DiagEvent.MapStopped),"Corrupt map accepted");
        Close();
        Check(File.ReadAllBytes(file).Length==2,"Corrupt file replaced");
        HostEdgeFaults();
    }

    static void HostEdgeFaults() {
        // Headless server rejects non-2048x2048 map creation when no existing store file exists.
        ZNet.instance=new ZNet {host=true,world=789};
        Minimap.instance=null;
        Application.isBatchMode=true;
        var batchPeer=AddPeer().m_rpc;
        batchPeer.Receive("Join",65536);
        Application.isBatchMode=false;
        Check(!MapSync.HasSubscribers && (int)batchPeer.Last("Begin")[0]==0,"Dedicated server accepted non-2048 fresh map");
        Close();

        // Broken peer RPC on Join, Broadcast, and SendResolution isolates only the broken peer.
        ZNet.instance=new ZNet {host=true,world=123};
        var failingJoin=AddPeer().m_rpc;
        failingJoin.broken=true;
        failingJoin.Receive("Join",65536);
        Check(!MapSync.HasSubscribers,"Broken peer subscribed despite failed Begin RPC");
        var good=AddPeer().m_rpc;
        var dropOnArea=AddPeer().m_rpc;
        var dropOnRes=AddPeer().m_rpc;
        good.Receive("Join",65536);
        dropOnArea.Receive("Join",65536);
        dropOnRes.Receive("Join",65536);
        dropOnArea.broken=true;
        good.Receive("Area",MapWire.Area(0,new byte[]{64}));
        Check(!Read<IDictionary>(typeof(MapSync),"clients").Contains(dropOnArea),"Broadcast kept broken peer");
        Tick(15);
        Tick(16);
        Tick(17);
        var dup=NewPin("Meadow");
        dropOnRes.Receive("Pin",MapWire.Pin(dup));
        dropOnRes.broken=true;
        Tick(20);
        Check(!Read<IDictionary>(typeof(MapSync),"clients").Contains(dropOnRes),"SendResolution kept broken peer");

        // Stranded peer sending an area packet after drop gets Begin(-1) so client resets and rejoins.
        dropOnArea.broken=false;
        dropOnArea.Receive("Area",MapWire.Area(0,new byte[]{16}));
        Check((int)dropOnArea.Last("Begin")[0]==-1,"Stranded peer not told to re-subscribe");
        int notices=dropOnArea.Count("Begin");
        dropOnArea.Receive("Area",MapWire.Area(0,new byte[]{16}));
        Check(dropOnArea.Count("Begin")==notices,"Repeated reset during cooldown");
        Time.unscaledTime+=2.1f;
        dropOnArea.Receive("Area",MapWire.Area(0,new byte[]{16}));
        Check(dropOnArea.Count("Begin")==notices+1,"Reset cooldown never expired");

        // OnShutdown ignores foreign ZNet instances and closes the active instance; Shutdown also closes cleanly.
        Run(typeof(MapSync),"OnShutdown",new ZNet());
        Check(MapSync.HasSubscribers,"Foreign ZNet shutdown closed active map sync");
        Run(typeof(MapSync),"OnShutdown",ZNet.instance);
        Check(!MapSync.HasSubscribers,"OnShutdown did not close active map sync");
        good.Receive("Join",65536);
        Check(MapSync.HasSubscribers,"Rejoin after OnShutdown failed");
        MapSync.Shutdown();
        Check(!MapSync.HasSubscribers,"MapSync.Shutdown did not close map sync");

        // Client Accept(-1) resets Ready so the client rejoins automatically.
        ZNet.instance=new ZNet {host=false,world=123};
        var srv=new ZRpc();ZNet.instance.upstream=srv;
        var reconnectPeer=new ZNetPeer {m_rpc=srv};
        MapSync.Register(ZNet.instance,reconnectPeer);
        Player.m_localPlayer=new Player();
        Minimap.instance=new Minimap();
        ZNet.instance.enabled=false;
        Tick(20);
        Check(srv.Count("Join")==0,"Disabled network joined map");
        ZNet.instance.enabled=true;
        Tick(20.1f);
        srv.Receive("Begin",65536);
        Check(MapSync.Ready,"Client did not accept initial Begin");
        TestRejoin(srv,Minimap.instance);
        Close();

        // Unexpected Tick exception stops sync cleanly.
        ZNet.instance=new ZNet {host=true,world=123,failServer=true};
        Diagnostics.events.Clear();
        Tick(21);
        ZNet.instance.failServer=false;
        Check(Diagnostics.events.Contains(DiagEvent.MapStopped),"Tick fault did not record MapStopped");
        Close();
    }

    static bool Render(Minimap map) {
        object[] args={map,map.m_pins,false};
        Run(typeof(CartMap),"Render",args);
        return (bool)args[2];
    }
    static void CartClient(Minimap map,ZRpc rpc,ZRpc other) {
        int before=map.m_pins.Count;
        var positions=new List<Vector3> { new Vector3(20,3,16) };
        other.Receive("Carts",CartMap.Encode(positions,positions.Count));
        Check(!Render(map) && map.m_pins.Count==before,"Foreign sender placed a cart");
        rpc.Receive("Carts",CartMap.Encode(positions,positions.Count));
        Check(Diagnostics.samples[DiagEvent.CartPopulation][2]==1,"Client CartPopulation records c=1");
        Application.isBatchMode=true;
        Check(!Render(map),"Headless render");
        Application.isBatchMode=false;
        Check(Render(map) && map.m_pins.Count==before+1,"Cart not rendered");
        var marker=map.m_pins.Last();
        var sprite=marker.m_icon;
        Check(!marker.m_save && marker.m_type==Minimap.PinType.None && marker.m_pos==positions[0],"Cart became persistent");
        Check(sprite.texture.pixels.Length==256 && sprite.texture.pixels.Any(x=>x.alpha==0) &&
            sprite.texture.pixels.Any(x=>x.alpha==255) && sprite.texture.updates==1,"Broken cart icon");
        positions[0]=new Vector3(33,4,23);
        rpc.Receive("Carts",CartMap.Encode(positions,positions.Count));
        Check(Render(map) && map.m_pins.Last()==marker && marker.m_pos==positions[0],"Cart duplicated on movement");
        var invalid=new ZPackage();
        invalid.Write(513);
        rpc.Receive("Carts",invalid);
        Check(!Render(map) && map.m_pins.Last()==marker,"Bad packet erased cart");
        map.m_pins.Remove(marker);
        Run(typeof(CartMap),"Cleared");
        Check(Render(map) && map.m_pins.Last().m_icon==sprite,"Map clear lost icon");
        CartMap.Tick(Time.unscaledTime+31);
        Check(Render(map) && map.m_pins.Count==before,"Expired cart left a marker");
        Run(typeof(CartMap),"Reset",new object[]{null});
        Check(sprite.destroyed && sprite.texture.destroyed,"Cart teardown leaked graphics");
        Diagnostics.events.Clear();
        Texture2D.unavailable=true;
        try {
            rpc.Receive("Carts",CartMap.Encode(positions,positions.Count));
            Check(!Render(map) && Diagnostics.events.Contains(DiagEvent.CartFailure) &&
                Diagnostics.samples[DiagEvent.CartFailure][0]==2 &&
                Diagnostics.samples[DiagEvent.CartFailure][1]==1 &&
                Diagnostics.samples[DiagEvent.CartFailure][2]==0 &&
                Diagnostics.samples[DiagEvent.CartFailure][3]==0 && MapSync.Ready,
                "Graphics failure packed stage=2, counts and isServer=0 without escaping");
            Diagnostics.events.Clear();
            rpc.Receive("Carts",CartMap.Encode(positions,positions.Count));
            Check(!Diagnostics.events.Contains(DiagEvent.CartReceived),"Disabled cart map still accepted packets");
        } finally { Texture2D.unavailable=false; }
        Run(typeof(CartMap),"Reset",new object[]{null});
    }
    public static void Test(string directory) {
        BepInEx.Paths.ConfigPath=directory;
        Host();
        ReopenAsHost();
        Client();
    }
}
}
'@
if (Test-Path Function:\Import-CoveredFixture) { Import-CoveredFixture -Source $source }
else { Add-Type -TypeDefinition $source }
$root=Join-Path $env:TEMP ('valheim-map-runtime-'+[guid]::NewGuid().ToString('N'))
try { [Fixture.ValheimQoL.MapScenario]::Test($root) }
finally {
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}
'Verified simulated map runtime.'
