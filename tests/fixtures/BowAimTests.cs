using System;
using UnityEngine;

class Attack
{
    public enum AttackType { Horizontal, Vertical, Projectile, None, Area, TriggerProjectile }
    public AttackType m_attackType;
    public int m_projectileBursts=1;
    public float m_launchAngle;
    public string m_attackAnimation;
    public int m_attackChainLevels,m_attackRandomAnimations,stops;
    public bool m_useCharacterFacing,m_useCharacterFacingYAim,m_loopingAttack,m_consumeItem,done,canChain;
    public Action onStop;
    public bool IsDone(){return done;}
    public bool CanStartChainAttack(){return canChain;}
    public void Stop(){done=true;stops++;if(onStop!=null)onStop();}
}

class CharacterAnimEvent : Component {}

namespace ValheimQoL
{
    public static partial class WorldTests
    {
        static void TestBowPitchAndFacing()
        {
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
        }

        static void TestBowAimExpansion(Type t)
        {
            // ExpandProjectileAim hook guards, launchAngle clamping, and BowAimSteep deduplication (>45 deg only).
            int steepBefore=Seen(DiagEvent.BowAimSteep);
            var attack=new Attack{m_useCharacterFacing=true,m_useCharacterFacingYAim=true};
            player.lookDir=new Vector3(0,(float)Math.Sin(20*Math.PI/180),(float)Math.Cos(20*Math.PI/180));
            var aimArgs=new object[]{attack,Vector3.zero,Vector3.forward,player};
            Call(t,"ExpandProjectileAim",aimArgs);
            Check(Seen(DiagEvent.BowAimSteep)==steepBefore,"shallow aim does not inflate BowAimSteep");
            player.lookDir=new Vector3(0,(float)Math.Sin(70*Math.PI/180),(float)Math.Cos(70*Math.PI/180));
            Call(t,"ExpandProjectileAim",aimArgs);
            Call(t,"ExpandProjectileAim",aimArgs); // second call from FireProjectileBurst for same shot
            Check(Mathf.Approximately(((Vector3)aimArgs[2]).y,(float)Math.Sin(70*Math.PI/180)) &&
                Seen(DiagEvent.BowAimSteep)==steepBefore+1,"steep aim expanded and counted once per attack");
            // Non-zero launchAngle reduces max pitch so pitch + |m_launchAngle| never crosses 90 degrees.
            var lob=new Attack{m_useCharacterFacing=true,m_useCharacterFacingYAim=true,m_launchAngle=-20f};
            player.lookDir=new Vector3(0,1f,0);
            var lobArgs=new object[]{lob,Vector3.zero,Vector3.forward,player};
            Call(t,"ExpandProjectileAim",lobArgs);
            Check(Mathf.Approximately(((Vector3)lobArgs[2]).y,(float)Math.Sin(65*Math.PI/180)),"launchAngle reserves headroom below zenith");
            attack.m_useCharacterFacingYAim=false;
            aimArgs[2]=Vector3.forward;
            Call(t,"ExpandProjectileAim",aimArgs);
            Check((Vector3)aimArgs[2]==Vector3.forward,"non-Y-aim projectile untouched");
            attack.m_useCharacterFacingYAim=true;
            Plugin.BowAim=false;
            Call(t,"ExpandProjectileAim",aimArgs);
            Check((Vector3)aimArgs[2]==Vector3.forward,"disabled BowAim leaves projectile untouched");
            Plugin.BowAim=true;
        }

        static void TestBowPoseSetupAndBlend(Type t,out CharacterAnimEvent ev,out Animator anim,
            out Transform spine,out Transform chest,out Transform upper)
        {
            var evGo=new GameObject("Anim");
            ev=evGo.AddComponent<CharacterAnimEvent>();
            anim=evGo.AddComponent<Animator>();
            spine=new GameObject("Spine").transform;
            chest=new GameObject("Chest").transform;
            upper=new GameObject("UpperChest").transform;
            anim.spine=spine;anim.chest=chest;anim.upperChest=upper;

            // Non-player ignored.
            Call(t,"PitchBowPose",ev,0.1f,new Character(),anim,new Vector3(0,1,0));
            Check(spine.rotation.bank==0f,"non-player ignored");

            // Idle player and FishingRod (IsDrawingBow without bow_aim bool) stay unpitched and leave LookAt IK untouched.
            player.drawing=true;anim.bowAim=false;
            Call(t,"PitchBowPose",ev,0.1f,player,anim,Vector3.forward);
            Call(t,"BlendLookAt",ev,player,anim,1f,0.5f,1f,0f,0.5f);
            Check(spine.rotation.bank==0f && anim.lookCalls==0,"FishingRod / non-bow_aim stays unpitched and LookAt untouched");
            player.drawing=false;

            // Drawing bow blends in and distributes pitch across Spine/Chest/UpperChest (35/35/30).
            anim.bowAim=true;
            player.lookDir=new Vector3(0,-1f,0); // straight down -> +80 deg
            Call(t,"PitchBowPose",ev,0.05f,player,anim,Vector3.zero); // blend = 0.4
            Check(Mathf.Approximately(spine.rotation.bank,80f*0.4f*0.35f) &&
                Mathf.Approximately(chest.rotation.bank,80f*0.4f*0.35f) &&
                Mathf.Approximately(upper.rotation.bank,80f*0.4f*0.30f),"partial blend 3-bone pitch");
            Call(t,"BlendLookAt",ev,player,anim,1f,0.5f,1f,0f,0.5f);
            Check(anim.lookCalls==1 && Mathf.Approximately(anim.lastLookWeight,0.6f) && Mathf.Approximately(anim.lastBodyWeight,0.5f),"LookAt IK fades out linearly as spine pitch blends in");

            // Consecutive LateUpdates without an Animator step (AnimatePhysics >50 FPS) must NOT stack pitch!
            Call(t,"PitchBowPose",ev,0.1f,player,anim,Vector3.zero); // blend = 1.0 without OnAnimatorMove
            Call(t,"PitchBowPose",ev,0.01f,player,anim,Vector3.zero); // another render frame, still no OnAnimatorMove
            Check(Mathf.Approximately(spine.rotation.bank,28f) && Mathf.Approximately(chest.rotation.bank,28f) &&
                Mathf.Approximately(upper.rotation.bank,24f),"non-physics render frames do not double-rotate bones");

            // CullUpdateTransforms: OnAnimatorMove fires while bones stay at Applied* -> must restore Base* instead of stacking!
            Call(t,"MarkAnimUpdated",ev);
            Call(t,"PitchBowPose",ev,0.01f,player,anim,Vector3.zero);
            Check(Mathf.Approximately(spine.rotation.bank,28f) && Mathf.Approximately(chest.rotation.bank,28f) &&
                Mathf.Approximately(upper.rotation.bank,24f),"culled animator bones do not stack pitch");
        }

        static void TestBowPoseResetAndRelease(Type t,CharacterAnimEvent ev,Animator anim,Transform spine,Transform chest,Transform upper)
        {
            // When Animator evaluates (OnAnimatorMove) with a fresh base pose, capture the new base instead of restoring stale pose.
            spine.rotation=new Quaternion{bank=5f};
            chest.rotation=new Quaternion{bank=3f};
            upper.rotation=new Quaternion{bank=2f};
            Call(t,"MarkAnimUpdated",ev);
            Call(t,"PitchBowPose",ev,0.01f,player,anim,Vector3.zero);
            Check(Mathf.Approximately(spine.rotation.bank,33f) && Mathf.Approximately(chest.rotation.bank,31f) &&
                Mathf.Approximately(upper.rotation.bank,26f),"fresh Animator pose captured after OnAnimatorMove");

            // Toggling into FirstPerson on the same frame after PitchBowPose ran restores base pose BEFORE GetHeadPoint() runs (no 1-frame jump).
            Check(FirstPerson.BeforeEyeRead!=null,"BowAim wires FirstPerson.BeforeEyeRead pose reset");
            FirstPerson.BeforeEyeRead();
            Check(Mathf.Approximately(spine.rotation.bank,5f) && Mathf.Approximately(chest.rotation.bank,3f) &&
                Mathf.Approximately(upper.rotation.bank,2f),"FirstPerson toggle-in callback immediately restores base pose before eye read");

            // Re-pitch then confirm FirstPerson.Active continues suppressing local torso pitch.
            Call(t,"PitchBowPose",ev,0.1f,player,anim,Vector3.zero);
            FirstPerson.Active=true;
            Call(t,"PitchBowPose",ev,0.01f,player,anim,Vector3.zero);
            Check(Mathf.Approximately(spine.rotation.bank,5f) && Mathf.Approximately(chest.rotation.bank,3f),"first-person suppresses local torso pitch");
            FirstPerson.Active=false;

            // Re-pitch then switch to level aim on a non-physics frame to restore base pose.
            Call(t,"PitchBowPose",ev,0.1f,player,anim,Vector3.zero);
            player.lookDir=new Vector3(0,0,1);
            Call(t,"PitchBowPose",ev,0.01f,player,anim,Vector3.zero);
            Check(Mathf.Approximately(spine.rotation.bank,5f) && Mathf.Approximately(chest.rotation.bank,3f) &&
                Mathf.Approximately(upper.rotation.bank,2f),"level look restores unpitched base pose");
            TestBowReleaseHold(t,ev,anim,spine,chest,upper);
        }

        static void TestBowReleaseHold(Type t,CharacterAnimEvent ev,Animator anim,Transform spine,Transform chest,Transform upper)
        {
            // Reset to clean zero pose via Animator step for release-hold test.
            spine.rotation=chest.rotation=upper.rotation=new Quaternion();
            Call(t,"MarkAnimUpdated",ev);
            player.lookDir=new Vector3(0,1f,0); // straight up -> -80 deg
            Call(t,"PitchBowPose",ev,0.1f,player,anim,Vector3.zero);
            Call(t,"PitchBowPose",ev,0.1f,player,anim,Vector3.zero); // blend = 1.0

            // Release hold keeps pitch active briefly, then blends smoothly down to 0 and restores base.
            anim.bowAim=false;
            Call(t,"PitchBowPose",ev,0.1f,player,anim,Vector3.zero); // Hold 0.35 -> 0.25, still target 1
            Check(Mathf.Approximately(spine.rotation.bank,-28f),"release follow-through holds pitch");
            for(int i=0;i<6;i++) Call(t,"PitchBowPose",ev,0.1f,player,anim,Vector3.zero);
            Check(Mathf.Approximately(spine.rotation.bank,0f) && Mathf.Approximately(chest.rotation.bank,0f) &&
                Mathf.Approximately(upper.rotation.bank,0f),"blends back to zero and restores base pose");
        }

        static void TestBowInterruptsAndCustomRigs(Type t,CharacterAnimEvent ev,Animator anim,Transform spine)
        {
            // Disabling BowAim mid-draw restores bones immediately on a non-physics frame.
            anim.bowAim=true;
            Call(t,"PitchBowPose",ev,0.1f,player,anim,Vector3.zero);
            Plugin.BowAim=false;
            Call(t,"PitchBowPose",ev,0.01f,player,anim,Vector3.zero);
            Check(Mathf.Approximately(spine.rotation.bank,0f),"disabling BowAim resets pitched pose");
            Plugin.BowAim=true;

            // Soft interrupt (blocking/dodge/stagger/emote) clears hold; hard interrupt (teleport/dead/attached) snaps blend to 0 immediately.
            Call(t,"PitchBowPose",ev,0.1f,player,anim,Vector3.zero);
            Call(t,"PitchBowPose",ev,0.1f,player,anim,Vector3.zero);
            player.teleporting=true;
            Call(t,"PitchBowPose",ev,0.01f,player,anim,Vector3.zero);
            Check(Mathf.Approximately(spine.rotation.bank,0f),"teleporting snaps pose to base immediately");
            player.teleporting=false;

            Call(t,"PitchBowPose",ev,0.1f,player,anim,Vector3.zero);
            Call(t,"PitchBowPose",ev,0.1f,player,anim,Vector3.zero);
            anim.bowAim=false;player.dodging=true;
            Call(t,"PitchBowPose",ev,0.1f,player,anim,Vector3.zero);
            Call(t,"PitchBowPose",ev,0.1f,player,anim,Vector3.zero);
            player.dodging=false;
            anim.lookCalls=0;
            Call(t,"BlendLookAt",ev,player,anim,1f,0.5f,1f,0f,0.5f);
            Check(anim.lookCalls==0,"dodge clears hold and restores LookAt IK");

            // Custom rig without humanoid spine/chest bones keeps Blend at 0 so LookAt IK is never zeroed.
            var evEmpty=new GameObject("AnimEmpty").AddComponent<CharacterAnimEvent>();
            var animEmpty=evEmpty.gameObject.AddComponent<Animator>();
            animEmpty.bowAim=true;
            Call(t,"PitchBowPose",evEmpty,0.1f,player,animEmpty,Vector3.zero);
            Call(t,"BlendLookAt",evEmpty,player,animEmpty,1f,0.5f,1f,0f,0.5f);
            Check(animEmpty.lookCalls==0,"boneless custom rig leaves LookAt IK untouched");
        }

        static void TestBowRemoteRigsAndFaults(Type t)
        {
            // 2-bone rig (no UpperChest) and remote player via synced bow_aim + m_headLookDir (even when local is FirstPerson).
            FirstPerson.Active=true;
            var remotePlayer=new GameObject("Remote").AddComponent<Player>();
            var ev2=new GameObject("Anim2").AddComponent<CharacterAnimEvent>();
            var anim2=ev2.gameObject.AddComponent<Animator>();
            var s2=new GameObject("S2").transform;
            var c2=new GameObject("C2").transform;
            anim2.spine=s2;anim2.chest=c2;anim2.bowAim=true;
            Call(t,"PitchBowPose",ev2,0.1f,remotePlayer,anim2,new Vector3(0,-1f,0));
            Call(t,"PitchBowPose",ev2,0.1f,remotePlayer,anim2,new Vector3(0,-1f,0));
            Check(Mathf.Approximately(s2.rotation.bank,80f*0.45f) && Mathf.Approximately(c2.rotation.bank,80f*0.55f),"2-bone remote player bow pitch without stacking");
            FirstPerson.Active=false;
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
            Call(t,"PitchBowPose",ev3,0.1f,remotePlayer,anim3,new Vector3(0,1f,0));
            Check(Mathf.Approximately(s3.rotation.bank,-80f),"single-bone fallback pitch without stacking");

            var ev4=new GameObject("Anim4").AddComponent<CharacterAnimEvent>();
            var anim4=ev4.gameObject.AddComponent<Animator>();
            var c4=new GameObject("C4").transform;
            anim4.chest=c4;anim4.bowAim=true;
            Call(t,"PitchBowPose",ev4,0.1f,remotePlayer,anim4,new Vector3(0,1f,0));
            Call(t,"PitchBowPose",ev4,0.1f,remotePlayer,anim4,new Vector3(0,1f,0));
            Check(Mathf.Approximately(c4.rotation.bank,-80f),"chest-only fallback pitch without stacking");

            // Telemetry & fault isolation: exception disables BowAim only for that character and emits BowAimFailure.
            var evFail=new GameObject("AnimFail").AddComponent<CharacterAnimEvent>();
            var animFail=evFail.gameObject.AddComponent<Animator>();
            animFail.bowAim=true;animFail.failBones=true;
            int failures=Seen(DiagEvent.BowAimFailure);
            Call(t,"PitchBowPose",evFail,0.1f,remotePlayer,animFail,new Vector3(0,1f,0));
            Call(t,"PitchBowPose",evFail,0.1f,remotePlayer,animFail,new Vector3(0,1f,0));
            Check(Seen(DiagEvent.BowAimFailure)==failures+1,"bow aim exception isolated and reported once");
            Check(Diagnostics.events.Contains(DiagEvent.BowAimSteep) &&
                Diagnostics.events.Contains(DiagEvent.BowAimRestored) &&
                Diagnostics.events.Contains(DiagEvent.BowAimTiming),"bow aim telemetry emitted");
            player.lookDir=new Vector3(0,0,1);
        }

        static void BowAimTests()
        {
            var t=typeof(BowAim);
            TestBowPitchAndFacing();
            TestBowAimExpansion(t);
            CharacterAnimEvent ev;Animator anim;Transform spine,chest,upper;
            TestBowPoseSetupAndBlend(t,out ev,out anim,out spine,out chest,out upper);
            TestBowPoseResetAndRelease(t,ev,anim,spine,chest,upper);
            TestBowInterruptsAndCustomRigs(t,ev,anim,spine);
            TestBowRemoteRigsAndFaults(t);
        }
    }
}
