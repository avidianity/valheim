// Minimal deterministic scene, input and UI for invoking the actual hook bodies.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace UnityEngine
{
    class Object
    {
        public string name;
        bool destroyed;
        public static implicit operator bool(Object value) { return value != null && !value.destroyed; }
        public static void Destroy(Object value) { value.destroyed=true; }
        public static GameObject Instantiate(GameObject source,Transform parent,bool world)
        {
            var copy=new GameObject(source.name);
            copy.transform.SetParent(parent,world);
            return copy;
        }
    }

    class Component : Object
    {
        public GameObject gameObject {get;set;}
        public Transform transform {get{return gameObject.transform;}}
        public T GetComponent<T>() where T:class {return gameObject.GetComponent<T>();}
        public T GetComponentInParent<T>() where T:class {return gameObject.GetComponentInParent<T>();}
    }

    class Shader:Object { public static Shader Find(string name){return new Shader();} }
    class Material:Object { public Material(Shader shader){} }
    class LineRenderer:Component {
        public static LineRenderer last;
        public Material sharedMaterial;
        public bool useWorldSpace,loop;
        public Color32 startColor,endColor;
        public float startWidth,endWidth;
        public int positionCount;
        public void SetPosition(int i,Vector3 point){last=this;}
    }
    class GameObject : Object
    {
        public int layer;
        readonly List<Component> parts=new List<Component>();
        public RectTransform transform;
        public bool activeSelf=true;
        public void SetActive(bool enabled){activeSelf=enabled;}
        public GameObject(string id="") { name=id; transform=AddComponent<RectTransform>(); }
        public T AddComponent<T>() where T:Component,new()
        {
            var part=new T {gameObject=this,name=name};
            parts.Add(part);
            return part;
        }
        public T GetComponent<T>() where T:class {return parts.OfType<T>().FirstOrDefault();}
        public T GetComponentInParent<T>() where T:class
        {
            var value=GetComponent<T>();
            return value!=null || !transform.parent ? value : transform.parent.GetComponentInParent<T>();
        }
    }

    class Transform : Component
    {
        public Vector3 forward,right=new Vector3(1,0,0);
        public Transform parent;
        public Vector3 localScale;
        public Vector3 position;
        public Quaternion rotation;
        public void SetPositionAndRotation(Vector3 p,Quaternion r){position=p;rotation=r;}
        public void SetParent(Transform p,bool world){parent=p;}
        public Transform Find(string name){return gameObject.transform;}
        public Vector3 TransformDirection(Vector3 dir){return dir;}
    }
    struct Vector2
    {
        public float x,y;
        public Vector2(float a,float b){x=a;y=b;}
        public static Vector2 zero,one=new Vector2(1,1);
        public static Vector2 operator +(Vector2 a,Vector2 b){return new Vector2(a.x+b.x,a.y+b.y);}
        public static Vector2 operator *(float k,Vector2 v){return new Vector2(v.x*k,v.y*k);}
    }
    partial struct Vector3
    {
        public float x,y,z;
        public Vector3(float a,float b,float c){x=a;y=b;z=c;}
        public float sqrMagnitude {get{return x*x+y*y+z*z;}}
        public static float Distance(Vector3 a,Vector3 b){
            return (float)Math.Sqrt(new Vector3(a.x-b.x,a.y-b.y,a.z-b.z).sqrMagnitude);
        }
        public static bool operator ==(Vector3 a,Vector3 b){return a.Equals(b);}
        public static bool operator !=(Vector3 a,Vector3 b){return !a.Equals(b);}
        public override bool Equals(object b){return base.Equals(b);}
        public override int GetHashCode(){return base.GetHashCode();}
    }
    class Rect
    {
        public float width,height;
        public Rect(float x,float y,float w,float h){width=w;height=h;}
    }
    class RectTransform : Transform
    {
        public enum Axis { Horizontal, Vertical }
        public Rect rect=new Rect(0,0,640,480);
        public Vector2 anchoredPosition,anchorMin,anchorMax,offsetMin,offsetMax;
        public void SetSizeWithCurrentAnchors(Axis axis,float size){rect.height=size;}
    }
    struct Color32
    {
        public byte alpha;
        public Color32(byte r,byte g,byte b,byte a){alpha=a;}
    }
    enum TextureFormat { RGBA32 }
    enum FilterMode { Point }
    enum TextureWrapMode { Clamp }
    enum SpriteMeshType { FullRect }
    class Texture2D : Object
    {
        public FilterMode filterMode;
        public TextureWrapMode wrapMode;
        public Color32[] pixels;
        public Texture2D(int w,int h,TextureFormat format,bool mipmaps){}
        public void SetPixels32(Color32[] colors){pixels=colors;}
        public void Apply(bool mipmaps,bool discard){}
    }
    class Sprite : Object
    {
        public Texture2D texture;
        public static Sprite Create(Texture2D t,Rect r,Vector2 p,float scale,uint border,SpriteMeshType type)
        {return new Sprite {texture=t};}
    }
    enum KeyCode { None,F,B,F6 }
    class WaitForFixedUpdate {}
    static class Application { public static bool isBatchMode; }
    static class Time { public static float time,unscaledTime; public static double unscaledTimeAsDouble { get { return unscaledTime; } } public static double fixedTimeAsDouble,realtimeSinceStartupAsDouble; public static int frameCount; }
    static class Mathf
    {
        public static bool Approximately(float a,float b){return Math.Abs(a-b)<0.00001;}
        public static float Clamp(float x,float min,float max){return Math.Max(min,Math.Min(max,x));}
        public static float Abs(float x){return Math.Abs(x);}
        public static float Sqrt(float x){return (float)Math.Sqrt(x);}
        public static float Max(float a,float b){return Math.Max(a,b);}
    }
}
namespace TMPro
{
    enum TextAlignmentOptions { Top }
    class TMP_Text : Component
    {
        public RectTransform rectTransform {get{return gameObject.transform;}}
        public string text;
        public bool enabled,enableAutoSizing,raycastTarget;
        public float fontSizeMin,fontSizeMax;
        public TextAlignmentOptions alignment;
    }
}
namespace BepInEx
{
    class BepInPlugin:Attribute { public BepInPlugin(string id,string name,string version){} }
    class BepInIncompatibility:Attribute { public BepInIncompatibility(string id){} }
    namespace Logging {
        public class ManualLogSource {
            public void LogInfo(string value){}
            public void LogWarning(string value){}
            public void LogError(object value){}
        }
    }
    public class BaseUnityPlugin {
        public bool enabled=true;
        public void StartCoroutine(System.Collections.IEnumerator coroutine){coroutine.MoveNext();}
        public Logging.ManualLogSource Logger=new Logging.ManualLogSource();
        public Config Config=new Config();
    }
    public class Config {
        public class Entry<T>{public T Value;}
        public Entry<T> Bind<T>(string group,string name,T value,string desc){return new Entry<T>{Value=value};}
    }
}
namespace ValheimQoL
{
    // Patch installation is separately checked against both real game assemblies.
    class Harmony
    {
        public static bool fail,removed;
        public Harmony(string id){}
        public void PatchAll(System.Reflection.Assembly assembly){if(fail)throw new InvalidOperationException();}
        public void UnpatchSelf(){removed=true;}
    }
    static class Diagnostics
    {
        public static bool Enabled=true;
        public static int Features=1;
        public static readonly List<DiagEvent> events=new List<DiagEvent>();
        public static readonly Dictionary<DiagEvent,int[]> samples=new Dictionary<DiagEvent,int[]>();
        public static bool Allows(DiagEvent e){return Enabled;}
        public static void Event(DiagEvent e,params int[] values){events.Add(e);samples[e]=values;}
        public static void Count(DiagEvent e,int n=1){if(n>0)events.Add(e);}
        public static void Elapsed(DiagEvent e,long start){events.Add(e);}
        public static long StartTimer(){return 1;}
        public static void Tick(double now){}
        public static void Start(BepInEx.Config config){Enabled=true;}
        public static void Stop(){Enabled=false;}
    }
    static class BuildCamera { public static bool Active; }
}
static class ZInput
{
    public static bool key;
    public static string button;
    public static bool GetKeyDown(KeyCode code,bool repeat){return key;}
    public static bool GetButtonDown(string id){return id==button;}
    public static bool GetButton(string id){return id==button;}
}
class Hud : Component {
    public static Hud instance=new Hud();
    public static bool InRadial(){return false;}
    public static bool IsPieceSelectionVisible(){return false;}
}
class Heightmap:Component {}
class Location {public static bool blocked; public static bool IsInsideNoBuildLocation(Vector3 p){return blocked;}}
class GameCamera:Component {public static GameCamera instance;public static bool InFreeFly(){return false;}}
class Game {public static int m_worldLevel=0;}
class MessageHud {public enum MessageType{TopLeft,Center}}
class ZLog {public static void Log(string text){} public static void LogWarning(string text){}}
