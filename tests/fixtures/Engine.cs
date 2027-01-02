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
        public Quaternion localRotation { get { return rotation; } set { rotation = value; } }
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
    class MonoBehaviour : Component { public bool enabled=true; }
    class SerializeField : Attribute {}
    class DefaultExecutionOrder : Attribute { public DefaultExecutionOrder(int order){} }
    enum HumanBodyBones { Spine, Chest, UpperChest }
    struct AnimatorStateInfo
    {
        public int tagHash,shortNameHash;
        public float length,normalizedTime;
    }
    struct AnimatorTransitionInfo
    {
        public float normalizedTime;
    }
    class Animator : Component
    {
        public AnimatorStateInfo current,next,layer0,layer0Next;
        public AnimatorTransitionInfo layer0Trans,trans;
        public bool blending,layer0Blending,bowAim,encumbered,attachMast,attachDragon,failBones;
        public int layerCount=2,statei;
        public float speed=1f;
        public Transform spine,chest,upperChest;
        public float lastLookWeight,lastBodyWeight;
        public int lookCalls;
        public HashSet<int> missingStates=new HashSet<int>();
        public List<Tuple<int,float,int>> crossFades=new List<Tuple<int,float,int>>();
        public List<string> resetTriggers=new List<string>();
        public static int StringToHash(string name){return name.GetHashCode();}
        public int GetInteger(int id){return statei;}
        public bool HasState(int layer,int hash){return !missingStates.Contains(hash);}
        public void CrossFadeInFixedTime(int hash,float duration,int layer){crossFades.Add(Tuple.Create(hash,duration,layer));}
        public void ResetTrigger(string name){resetTriggers.Add(name);}
        public bool GetBool(int id){
            if(id==StringToHash("encumbered"))return encumbered;
            if(id==StringToHash("attach_mast"))return attachMast;
            if(id==StringToHash("attach_dragon"))return attachDragon;
            return bowAim;
        }
        public Transform GetBoneTransform(HumanBodyBones bone){
            if(failBones)throw new System.InvalidOperationException();
            if(bone==HumanBodyBones.Spine)return spine;
            if(bone==HumanBodyBones.Chest)return chest;
            return upperChest;
        }
        public void SetLookAtWeight(float w,float b,float h,float e,float c){lastLookWeight=w;lastBodyWeight=b;lookCalls++;}
        public AnimatorStateInfo GetCurrentAnimatorStateInfo(int layer){
            if(layer==0)return layer0;
            return layer==1?current:default(AnimatorStateInfo);
        }
        public bool IsInTransition(int layer){return layer==0?layer0Blending:(layer==1 && blending);}
        public AnimatorStateInfo GetNextAnimatorStateInfo(int layer){return layer==0?layer0Next:next;}
        public AnimatorTransitionInfo GetAnimatorTransitionInfo(int layer){return layer==0?layer0Trans:trans;}
    }
    struct Vector3
    {
        public static Vector3 zero,right=new Vector3(1,0,0),up=new Vector3(0,1,0),forward=new Vector3(0,0,1);
        public float x,y,z;
        public Vector3(float a,float b,float c){x=a;y=b;z=c;}
        public float sqrMagnitude {get{return x*x+y*y+z*z;}}
        public float magnitude {get{return (float)Math.Sqrt(sqrMagnitude);}}
        public Vector3 normalized {get{return this*(1f/magnitude);}}
        public static Vector3 Cross(Vector3 a,Vector3 b){return new Vector3(a.y*b.z-a.z*b.y,a.z*b.x-a.x*b.z,a.x*b.y-a.y*b.x);}
        public static float Dot(Vector3 a,Vector3 b){return a.x*b.x+a.y*b.y+a.z*b.z;}
        public static Vector3 ProjectOnPlane(Vector3 v,Vector3 n){return v-n*Dot(v,n);}
        public static Vector3 Lerp(Vector3 a,Vector3 b,float t){return a+(b-a)*t;}
        public static float Distance(Vector3 a,Vector3 b){
            return (float)Math.Sqrt(new Vector3(a.x-b.x,a.y-b.y,a.z-b.z).sqrMagnitude);
        }
        public static Vector3 operator +(Vector3 a,Vector3 b){return new Vector3(a.x+b.x,a.y+b.y,a.z+b.z);}
        public static Vector3 operator -(Vector3 a,Vector3 b){return new Vector3(a.x-b.x,a.y-b.y,a.z-b.z);}
        public static Vector3 operator *(Vector3 v,float f){return new Vector3(v.x*f,v.y*f,v.z*f);}
        public static bool operator ==(Vector3 a,Vector3 b){return a.Equals(b);}
        public static bool operator !=(Vector3 a,Vector3 b){return !a.Equals(b);}
        public override bool Equals(object b){return base.Equals(b);}
        public override int GetHashCode(){return base.GetHashCode();}
    }
    // Only the roll axis is needed by the deterministic clearance tests.
    struct Quaternion
    {
        public static Quaternion identity;
        public bool reversed;
        public float bank;
        public static Quaternion Inverse(Quaternion q){q.bank=-q.bank;return q;}
        public static Quaternion LookRotation(Vector3 heading,Vector3 up){return new Quaternion();}
        public static Quaternion AngleAxis(float angle,Vector3 axis){return new Quaternion{bank=angle};}
        public static Quaternion operator *(Quaternion a,Quaternion b){return new Quaternion{bank=a.bank+b.bank};}
        public static Vector3 operator *(Quaternion q,Vector3 v){
            if(q.reversed)return new Vector3(-v.x,v.y,-v.z);
            double a=q.bank*Math.PI/180;
            return new Vector3((float)(v.x*Math.Cos(a)-v.y*Math.Sin(a)),(float)(v.x*Math.Sin(a)+v.y*Math.Cos(a)),v.z);
        }
        public static float Angle(Quaternion a,Quaternion b){return Mathf.Abs(a.bank-b.bank);}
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
    class Rigidbody : Component
    {
        public bool useGravity=true,isKinematic;
        public Vector3 centerOfMass,position,linearVelocity,angularVelocity,torque;
        public Quaternion rotation;
        public float angularDamping,mass;
        public Vector3 GetPointVelocity(Vector3 target){return linearVelocity;}
        public void AddTorque(Vector3 t,ForceMode mode){torque=t;}
        public void GetComponentsInChildren<T>(bool inactive,List<T> result) where T:class {
            result.Clear();result.Add(gameObject.GetComponent<T>());
        }
    }
    struct SoftJointLimitSpring { public float spring,damper; }
    class ConfigurableJoint : Component
    {
        public Rigidbody connectedBody;
        public SoftJointLimitSpring linearLimitSpring;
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
    static class Time { public static float time,unscaledTime,deltaTime=0.016f; public static double timeAsDouble { get { return time; } } public static double unscaledTimeAsDouble { get { return unscaledTime; } } public static double fixedTimeAsDouble,realtimeSinceStartupAsDouble; public static int frameCount; }
    static class Mathf
    {
        public static bool Approximately(float a,float b){return Math.Abs(a-b)<0.00001;}
        public static float Clamp(float x,float min,float max){return Math.Max(min,Math.Min(max,x));}
        public static float Clamp01(float x){return Clamp(x,0f,1f);}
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
        public static int Features=1,UploadSeconds=30;
        public static int ConfigFlags(){return 99;}
        public static readonly List<DiagEvent> events=new List<DiagEvent>();
        public static readonly Dictionary<DiagEvent,int[]> samples=new Dictionary<DiagEvent,int[]>();
        public static readonly Dictionary<DiagEvent,int[]> tallies=new Dictionary<DiagEvent,int[]>();
        public static bool Allows(DiagEvent e){return Enabled;}
        public static void Event(DiagEvent e,params int[] values){events.Add(e);samples[e]=values;}
        public static void Count(DiagEvent e,int n=1){if(n>0)events.Add(e);}
        public static void Tally(DiagEvent e,int bucket,int amount=1){
            if(amount<=0||(uint)bucket>3u)return;
            int[] b;if(!tallies.TryGetValue(e,out b)){b=new int[4];tallies[e]=b;}
            b[bucket]+=amount;Count(e,amount);
        }
        public static void Elapsed(DiagEvent e,long start){events.Add(e);}
        public static long StartTimer(){return 1;}
        public static void Tick(double now){}
        public static void Start(BepInEx.Config config){Enabled=true;}
        public static void Stop(){Enabled=false;}
    }
    static class BuildCamera { public static bool Active; }
    static class FirstPerson { public static bool Active; public static System.Action BeforeEyeRead; }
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
class Heightmap:Component {
    public enum Biome { None=0, Meadows=1, Swamp=2, Mountain=4, BlackForest=8, Plains=16, AshLands=32, DeepNorth=64, Ocean=256, Mistlands=512 }
}
class Location {public static bool blocked; public static bool IsInsideNoBuildLocation(Vector3 p){return blocked;}}
class GameCamera:Component {public static GameCamera instance;public static bool InFreeFly(){return false;}}
class Game {public static int m_worldLevel=0;}
class MessageHud {public enum MessageType{TopLeft,Center}}
class ZLog {public static void Log(string text){} public static void LogWarning(string text){}}
