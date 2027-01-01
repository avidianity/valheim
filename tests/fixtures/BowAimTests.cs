using System;
using UnityEngine;

class Attack
{
    public enum AttackType { Horizontal, Vertical, Projectile, None, Area, TriggerProjectile }
    public AttackType m_attackType;
    public int m_projectileBursts=1;
    public bool m_useCharacterFacing,m_useCharacterFacingYAim,done;
    public bool IsDone(){return done;}
}

class CharacterAnimEvent : Component {}

namespace ValheimQoL
{
    public static partial class WorldTests
    {
        static void BowAimTests()
        {
            var t=typeof(BowAim);
            // PitchDegrees: up -> negative angle, down -> positive angle, clamped at +/-80, invalid -> 0.
            Check(Mathf.Approximately(BowAim.PitchDegrees(new Vector3(0,0,1)),0f),"level pitch is zero");
            Check(Mathf.Approximately(BowAim.PitchDegrees(new Vector3(0,0.5f,(float)Math.Sqrt(0.75))),-30f),"upward 30 degrees");
            Check(Mathf.Approximately(BowAim.PitchDegrees(new Vector3(0,-0.5f,(float)Math.Sqrt(0.75))),30f),"downward 30 degrees");
            Check(Mathf.Approximately(BowAim.PitchDegrees(new Vector3(0,1f,0)),-80f),"clamped upward at 80 degrees");
            Check(Mathf.Approximately(BowAim.PitchDegrees(new Vector3(0,-1f,0)),80f),"clamped downward at 80 degrees");
            Check(BowAim.PitchDegrees(Vector3.zero)==0f && BowAim.PitchDegrees(new Vector3(float.NaN,0,0))==0f,"invalid look direction");

            // FacingAim preserves steep elevation up to 85 degrees instead of vanilla 45-degree cap.
            var dir=BowAim.FacingAim(player.transform,(float)Math.Sin(75*Math.PI/180));
            Check(Mathf.Approximately(dir.y,(float)Math.Sin(75*Math.PI/180)) && Mathf.Approximately(dir.sqrMagnitude,1f),"75 degree steep aim preserved");
            var capped=BowAim.FacingAim(player.transform,1f);
            Check(Mathf.Approximately(capped.y,BowAim.MaxAimVertical) && Mathf.Approximately(capped.sqrMagnitude,1f),"85 degree aim cap unit length");
            Check(BowAim.FacingAim(null,0.5f)==Vector3.forward && BowAim.FacingAim(player.transform,float.NaN)==Vector3.forward,"invalid facing aim fallback");

            // ExpandProjectileAim hook guards & override.
            var attack=new Attack{m_useCharacterFacing=true,m_useCharacterFacingYAim=true};
            player.lookDir=new Vector3(0,(float)Math.Sin(70*Math.PI/180),(float)Math.Cos(70*Math.PI/180));
            var aimArgs=new object[]{attack,Vector3.zero,Vector3.forward,player};
            Call(t,"ExpandProjectileAim",aimArgs);
            Check(Mathf.Approximately(((Vector3)aimArgs[2]).y,(float)Math.Sin(70*Math.PI/180)),"expanded facing projectile aim");
            attack.m_useCharacterFacingYAim=false;
            aimArgs[2]=Vector3.forward;
            Call(t,"ExpandProjectileAim",aimArgs);
            Check((Vector3)aimArgs[2]==Vector3.forward,"non-Y-aim projectile untouched");
            attack.m_useCharacterFacingYAim=true;
            Plugin.BowAim=false;
            Call(t,"ExpandProjectileAim",aimArgs);
            Check((Vector3)aimArgs[2]==Vector3.forward,"disabled BowAim leaves projectile untouched");
            Plugin.BowAim=true;

            // PitchBowPose & BlendLookAt across 3-bone, 2-bone, and 1-bone rigs, remote players, release hold, and cancel.
            var evGo=new GameObject("Anim");
            var ev=evGo.AddComponent<CharacterAnimEvent>();
            var anim=evGo.AddComponent<Animator>();
            var spine=new GameObject("Spine").transform;
            var chest=new GameObject("Chest").transform;
            var upper=new GameObject("UpperChest").transform;
            anim.spine=spine;anim.chest=chest;anim.upperChest=upper;

            // Non-player ignored.
            Call(t,"PitchBowPose",ev,0.1f,new Character(),anim,new Vector3(0,1,0));
            Check(spine.rotation.bank==0f,"non-player ignored");

            // Idle player stays unpitched and does not touch LookAt IK.
            player.drawing=false;anim.bowAim=false;
            Call(t,"PitchBowPose",ev,0.1f,player,anim,Vector3.forward);
            Call(t,"BlendLookAt",ev,player,anim,1f,0.5f,1f,0f,0.5f);
            Check(anim.lookCalls==0,"idle player LookAt untouched");

            // Drawing bow blends in and distributes pitch across Spine/Chest/UpperChest (35/35/30).
            player.drawing=true;
            player.lookDir=new Vector3(0,-1f,0); // straight down -> +80 deg
            Call(t,"PitchBowPose",ev,0.05f,player,anim,Vector3.zero); // blend = 0.4
            Check(Mathf.Approximately(spine.rotation.bank,80f*0.4f*0.35f) &&
                Mathf.Approximately(chest.rotation.bank,80f*0.4f*0.35f) &&
                Mathf.Approximately(upper.rotation.bank,80f*0.4f*0.30f),"partial blend 3-bone pitch");
            Call(t,"BlendLookAt",ev,player,anim,1f,0.5f,1f,0f,0.5f);
            Check(anim.lookCalls==1 && Mathf.Approximately(anim.lastLookWeight,0.6f) && Mathf.Approximately(anim.lastBodyWeight,0.3f),"LookAt IK fades out as spine pitch blends in");

            // Full blend after another 0.1s; level aim skips bone rotation cleanly.
            spine.rotation=chest.rotation=upper.rotation=new Quaternion();
            Call(t,"PitchBowPose",ev,0.1f,player,anim,Vector3.zero);
            Check(Mathf.Approximately(spine.rotation.bank,28f) && Mathf.Approximately(chest.rotation.bank,28f) &&
                Mathf.Approximately(upper.rotation.bank,24f),"full 80-degree 3-bone pitch");
            spine.rotation=new Quaternion();
            player.lookDir=new Vector3(0,0,1);
            Call(t,"PitchBowPose",ev,0.1f,player,anim,Vector3.zero);
            Check(spine.rotation.bank==0f,"level look applies zero rotation");

            // Release hold keeps pitch active briefly, then blends smoothly down to 0.
            player.drawing=false;
            player.lookDir=new Vector3(0,1f,0); // straight up -> -80 deg
            spine.rotation=chest.rotation=upper.rotation=new Quaternion();
            Call(t,"PitchBowPose",ev,0.1f,player,anim,Vector3.zero); // Hold 0.35 -> 0.25, still target 1
            Check(Mathf.Approximately(spine.rotation.bank,-28f),"release follow-through holds pitch");
            for(int i=0;i<5;i++) Call(t,"PitchBowPose",ev,0.1f,player,anim,Vector3.zero);
            spine.rotation=new Quaternion();
            Call(t,"PitchBowPose",ev,0.1f,player,anim,Vector3.zero);
            Check(spine.rotation.bank==0f,"blends back to zero after release hold");

            // Blocking cancels release hold immediately.
            player.drawing=true;
            Call(t,"PitchBowPose",ev,0.1f,player,anim,Vector3.zero);
            Call(t,"PitchBowPose",ev,0.1f,player,anim,Vector3.zero);
            player.drawing=false;player.blocking=true;
            Call(t,"PitchBowPose",ev,0.1f,player,anim,Vector3.zero);
            Call(t,"PitchBowPose",ev,0.1f,player,anim,Vector3.zero);
            player.blocking=false;
            anim.lookCalls=0;
            Call(t,"BlendLookAt",ev,player,anim,1f,0.5f,1f,0f,0.5f);
            Check(anim.lookCalls==0,"blocking clears hold and restores LookAt IK");

            // 2-bone rig (no UpperChest) and remote player via synced bow_aim + m_headLookDir.
            var remotePlayer=new GameObject("Remote").AddComponent<Player>();
            var ev2=new GameObject("Anim2").AddComponent<CharacterAnimEvent>();
            var anim2=ev2.gameObject.AddComponent<Animator>();
            var s2=new GameObject("S2").transform;
            var c2=new GameObject("C2").transform;
            anim2.spine=s2;anim2.chest=c2;anim2.bowAim=true;
            Call(t,"PitchBowPose",ev2,0.1f,remotePlayer,anim2,new Vector3(0,-1f,0));
            s2.rotation=c2.rotation=new Quaternion();
            Call(t,"PitchBowPose",ev2,0.1f,remotePlayer,anim2,new Vector3(0,-1f,0));
            Check(Mathf.Approximately(s2.rotation.bank,80f*0.45f) && Mathf.Approximately(c2.rotation.bank,80f*0.55f),"2-bone remote player bow pitch");
            remotePlayer.attached=true;
            Call(t,"BlendLookAt",ev2,remotePlayer,anim2,1f,0.5f,1f,0f,0.5f);
            Check(anim2.lastBodyWeight==0f,"attached character uses zero body look weight");

            // 1-bone fallback rig (only Spine or only Chest).
            var ev3=new GameObject("Anim3").AddComponent<CharacterAnimEvent>();
            var anim3=ev3.gameObject.AddComponent<Animator>();
            var s3=new GameObject("S3").transform;
            anim3.spine=s3;anim3.bowAim=true;
            remotePlayer.attached=false;
            Call(t,"PitchBowPose",ev3,0.1f,remotePlayer,anim3,new Vector3(0,1f,0));
            s3.rotation=new Quaternion();
            Call(t,"PitchBowPose",ev3,0.1f,remotePlayer,anim3,new Vector3(0,1f,0));
            Check(Mathf.Approximately(s3.rotation.bank,-80f),"single-bone fallback pitch");

            var ev4=new GameObject("Anim4").AddComponent<CharacterAnimEvent>();
            var anim4=ev4.gameObject.AddComponent<Animator>();
            var c4=new GameObject("C4").transform;
            anim4.chest=c4;anim4.bowAim=true;
            Call(t,"PitchBowPose",ev4,0.1f,remotePlayer,anim4,new Vector3(0,1f,0));
            c4.rotation=new Quaternion();
            Call(t,"PitchBowPose",ev4,0.1f,remotePlayer,anim4,new Vector3(0,1f,0));
            Check(Mathf.Approximately(c4.rotation.bank,-80f),"chest-only fallback pitch");

            player.lookDir=new Vector3(0,0,1);
        }
    }
}
