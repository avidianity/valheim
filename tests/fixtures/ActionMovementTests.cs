using UnityEngine;

namespace UnityEngine
{
    enum HumanBodyBones { Spine, Chest, UpperChest }
    struct AnimatorStateInfo
    {
        public int tagHash,shortNameHash;
    }
    class Animator : Component
    {
        public AnimatorStateInfo current,next;
        public bool blending,bowAim;
        public float speed=1f;
        public Transform spine,chest,upperChest;
        public float lastLookWeight,lastBodyWeight;
        public int lookCalls;
        public static int StringToHash(string name){return name.GetHashCode();}
        public bool GetBool(int id){return bowAim;}
        public Transform GetBoneTransform(HumanBodyBones bone){
            if(bone==HumanBodyBones.Spine)return spine;
            if(bone==HumanBodyBones.Chest)return chest;
            return upperChest;
        }
        public void SetLookAtWeight(float w,float b,float h,float e,float c){lastLookWeight=w;lastBodyWeight=b;lookCalls++;}
        public AnimatorStateInfo GetCurrentAnimatorStateInfo(int layer){return layer==1?current:default(AnimatorStateInfo);}
        public bool IsInTransition(int layer){return layer==1 && blending;}
        public AnimatorStateInfo GetNextAnimatorStateInfo(int layer){return next;}
    }
}

namespace ValheimQoL
{
    public static partial class WorldTests
    {
        static bool Slow(Player actor,Animator animator,bool original=true)
        {
            object[] args={actor,animator,original};
            Call(typeof(ActionMovement),"MaintainSpeed",args);
            return (bool)args[2];
        }

        static void Movement()
        {
            var anim=new Animator();
            var idle=new AnimatorStateInfo{shortNameHash=-542986255};
            var reload=new AnimatorStateInfo{shortNameHash=-2147186036,tagHash=1984454536};
            foreach(int id in new[]{-662453572,-1697431782,-907140060,-19621299,941043792})
            {
                var action=new AnimatorStateInfo{shortNameHash=id,tagHash=-844742277};
                anim.current=action;anim.blending=false;
                Check(!Slow(player,anim),"action speed "+id);
                anim.blending=true;anim.next=idle;
                Check(!Slow(player,anim),"exit blend");
                anim.current=idle;anim.next=action;
                Check(!Slow(player,anim),"entry blend");
                anim.current=reload;
                Check(Slow(player,anim),"reload exit");
                anim.current=action;anim.next=reload;
                Check(Slow(player,anim),"reload entry");
            }
            anim.blending=false;
            Check(Slow(new Player(),anim) && Slow(player,null),"remote or missing animator");
            Plugin.RemoveActionSlowdown=false;
            Check(Slow(player,anim),"movement toggle");
            Plugin.RemoveActionSlowdown=true;
            player.attacking=true;Check(Slow(player,anim),"attack");player.attacking=false;
            player.blocking=true;Check(Slow(player,anim),"block");player.blocking=false;
            player.drawing=true;Check(Slow(player,anim),"draw");player.drawing=false;
            player.swimming=true;Check(Slow(player,anim),"swim");player.swimming=false;
            anim.current.shortNameHash=123;
            Check(Slow(player,anim) && !Slow(player,anim,false),"unknown action unchanged");
            Check(Diagnostics.events.FindAll(e=>e==DiagEvent.ActionSpeedMaintained).Count==15,"count assisted checks only");
        }
    }
}
