using UnityEngine;

namespace ValheimQoL
{
    public static partial class WorldTests
    {
        static bool TryStart(System.Type t,bool secondary,bool blocking,bool atk,bool secAtk,Attack cur,out object state)
        {
            var args=new object[]{player,secondary,blocking,atk,secAtk,cur,null};
            bool ok=(bool)Call(t,"SuppressHeldChainOnBlock",args);
            state=args[6];
            return ok;
        }

        static bool TryHit(System.Type t,Attack atk,out bool state)
        {
            var args=new object[]{atk,player,false};
            bool ok=(bool)Call(t,"BlockCancelledHit",args);
            state=(bool)args[2];
            return ok;
        }

        static void FireTrigger(System.Type t,Attack atk)
        {
            bool st;
            TryHit(t,atk,out st);
            Call(t,"RecordTrigger",atk,player,st);
        }

        static void SimulateBlockAttack(System.Type t,Humanoid actor,HitData hit,ref float blockTimer,bool result,bool blockedDamage,HitData otherDamageHit=null)
        {
            var widenArgs=new object[]{actor,hit,blockTimer,null};
            Call(t,"WidenParryWindow",widenArgs);
            blockTimer=(float)widenArgs[2];
            if(otherDamageHit!=null) Call(t,"RecordBlockedDamage",otherDamageHit);
            if(blockedDamage) Call(t,"RecordBlockedDamage",hit);
            Call(t,"UnlockCounterOnBlock",actor,result);
            var restoreArgs=new object[]{blockTimer,widenArgs[3]};
            Call(t,"RestoreBlockTimer",restoreArgs);
            blockTimer=(float)restoreArgs[0];
        }

        static void PreparePostHitCancel(System.Type t,Attack atk,Attack prev,Animator anim,ZNetView view,
            int statei,float speed,AnimatorStateInfo layer0,float time,bool trigger=true)
        {
            Time.time=time;
            atk.done=false;atk.stops=0;
            player.m_currentAttack=atk;
            player.attacking=true;
            anim.statei=statei;anim.speed=speed;
            anim.layer0=layer0;
            Call(t,"TrackBlockInput",player,false);
            Call(t,"TrackBlockInput",player,true);
            if(trigger) FireTrigger(t,atk);
            Call(t,"CancelIntoBlock",new object[]{player,true,atk,prev,anim,view});
            player.attacking=false;
        }

        static void AssertCooldownWindow(System.Type t,float blockedAt,float openAt,string blockedMsg,string openMsg)
        {
            object st;
            Time.time=blockedAt;
            Check(!TryStart(t,false,false,true,false,(Attack)null,out st),blockedMsg);
            Time.time=openAt;
            Check(TryStart(t,false,false,true,false,(Attack)null,out st),openMsg);
        }

        static void AssertGateBlocksCancel(System.Type t,object[] blkArgs,System.Action<bool> toggle,string msg)
        {
            toggle(true);
            blkArgs[1]=false;
            Call(t,"AllowRecoveryBlock",blkArgs);
            Check(!(bool)blkArgs[1],msg);
            toggle(false);
        }

        static void AssertParryWindowMap(System.Type t,Humanoid actor,HitData hit,float timer,float expectedMapped,string mapMsg)
        {
            var parryArgs=new object[]{actor,hit,timer,null};
            Call(t,"WidenParryWindow",parryArgs);
            Check(Mathf.Approximately((float)parryArgs[2],expectedMapped),mapMsg);
            var restoreArgs=new object[]{parryArgs[2],parryArgs[3]};
            Call(t,"RestoreBlockTimer",restoreArgs);
            Check(Mathf.Approximately((float)restoreArgs[0],timer),"RestoreBlockTimer restores "+timer);
        }

        static void AssertCancelBlocksHit(System.Type t,Attack atk,object[] blkArgs,int expectedCancels,
            string blockMsg,string hitMsg)
        {
            bool hitState;
            blkArgs[1]=false;
            Call(t,"AllowRecoveryBlock",blkArgs);
            Check((bool)blkArgs[1] && Seen(DiagEvent.BlockRecoveryCancel)==expectedCancels,blockMsg);
            Check(TryHit(t,atk,out hitState) && hitState,hitMsg);
        }

        static void TestBlockCancelEligibility()
        {
            Check(!BlockCancel.Supported(null),"null attack unsupported");
            Check(BlockCancel.Supported(new Attack{m_attackType=Attack.AttackType.Horizontal}),"horizontal melee supported");
            Check(BlockCancel.Supported(new Attack{m_attackType=Attack.AttackType.Vertical}),"vertical melee supported");
            Check(BlockCancel.Supported(new Attack{m_attackType=Attack.AttackType.Area}),"area attack supported");
            Check(BlockCancel.Supported(new Attack{m_attackType=Attack.AttackType.Projectile,m_projectileBursts=1}),"single-burst projectile supported");
            Check(!BlockCancel.Supported(new Attack{m_attackType=Attack.AttackType.Projectile,m_projectileBursts=3}),"multi-burst projectile excluded");
            Check(!BlockCancel.Supported(new Attack{m_attackType=Attack.AttackType.None}),"non-attack excluded");
            Check(!BlockCancel.Supported(new Attack{m_attackType=Attack.AttackType.Horizontal,done=true}),"finished attack excluded");
            Check(!BlockCancel.Supported(new Attack{m_attackType=Attack.AttackType.Horizontal,m_loopingAttack=true}),"looping attack excluded");
            Check(!BlockCancel.CanCancelAttack(null,null),"null actor unsupported");

            var statePairs=new[]{
                System.Tuple.Create(0,"Unarmed Blocking"),System.Tuple.Create(1,"One handed Blocking"),
                System.Tuple.Create(5,"One handed Blocking"),System.Tuple.Create(14,"One handed Blocking"),
                System.Tuple.Create(2,"Two handed blocking"),System.Tuple.Create(13,"Two handed blocking"),
                System.Tuple.Create(3,"Bow blocking"),System.Tuple.Create(4,"Shield blocking"),
                System.Tuple.Create(6,"Shield blocking"),System.Tuple.Create(7,"Atgeir Blocking"),
                System.Tuple.Create(8,"Battleaxe Blocking"),System.Tuple.Create(10,"Crossbow Blocking"),
                System.Tuple.Create(11,"Dual Wield Blocking"),System.Tuple.Create(15,"Dual Wield Blocking"),
                System.Tuple.Create(12,"Staff Blocking"),System.Tuple.Create(16,"One handed Blocking"),
                System.Tuple.Create(17,"Two handed blocking"),System.Tuple.Create(99,"Unarmed Blocking")
            };
            foreach(var pair in statePairs)
                Check(BlockCancel.BlockingStateHash(pair.Item1)==Animator.StringToHash(pair.Item2),"block hash "+pair.Item1);

            var cadences=new[]{
                System.Tuple.Create("spear_poke",1.30f,0.30f,1.0f),
                System.Tuple.Create("battleaxe_attack 2",1.00f,0.30f,0.4f),
                System.Tuple.Create("swing_pickaxe",1.20f,0.30f,1.1f),
                System.Tuple.Create("swing_sledge",1.10f,0.50f,1.0f),
                System.Tuple.Create("spear_throw",1.00f,0.25f,1.0f)
            };
            foreach(var expected in cadences)
            {
                var c=BlockCancel.GetCadence(Animator.StringToHash(expected.Item1));
                Check(Mathf.Approximately(c.Exit,expected.Item2) && Mathf.Approximately(c.Transition,expected.Item3) &&
                    Mathf.Approximately(c.PostHitSpeed,expected.Item4),"cadence "+expected.Item1);
            }
        }

        static void TestToggleBlockPreservesMultiHit(System.Type t,Attack swing,Attack prevSwing,
            Animator anim,ZNetView view,out object[] blkArgs)
        {
            object st;
            bool hitState;
            player.m_currentAttack=swing;
            player.m_previousAttack=prevSwing;

            // Toggle Block (m_blocking already true before attack starts) must NOT auto-cancel Hit 1 or Hit 2!
            Call(t,"TrackBlockInput",player,true);
            Check(TryStart(t,false,true,true,false,(Attack)null,out st),"fresh attack starts under Toggle Block");
            Call(t,"OnAttackStarted",player,true,swing,st);
            FireTrigger(t,swing);
            blkArgs=new object[]{player,false,true,swing,anim,view};
            Call(t,"AllowRecoveryBlock",blkArgs);
            Check(!(bool)blkArgs[1] && TryHit(t,swing,out hitState),"Toggle Block does not auto-cancel multi-hit Hit 2");
            var cancelArgs=new object[]{player,true,swing,prevSwing,anim,view};
            Call(t,"CancelIntoBlock",cancelArgs);
            Check(cancelArgs[2]==swing && cancelArgs[3]==prevSwing && anim.crossFades.Count==0,"Toggle Block does not crossfade-cancel attack");
            Call(t,"TrackBlockInput",player,false);
            Call(t,"ClearOnStop",swing);
        }

        static void TestWindupCancelCrossfade(System.Type t,Attack swing,Attack prevSwing,
            Animator anim,ZNetView view,int attackTag,object[] blkArgs)
        {
            bool hitState;
            // Wind-up cancel: pressing Block BEFORE OnAttackTrigger immediately allows block, suppresses hit & TrailOn,
            // stops attack, clears m_previousAttack, resets chain triggers, crossfades Layer 0, and keeps stale held LMB suppressed.
            Time.time=10f;
            player.attacking=true;
            anim.layer0=new AnimatorStateInfo{tagHash=attackTag,shortNameHash=Animator.StringToHash("swing_sword 2"),length=0.833f,normalizedTime=0.15f};
            Call(t,"TrackBlockInput",player,true);
            int cancels=Seen(DiagEvent.BlockRecoveryCancel);
            AssertCancelBlocksHit(t,swing,blkArgs,cancels,"AllowRecoveryBlock stays read-only without premature count",
                "quick RMB tap before UpdateBlock does not ghost-swallow OnAttackTrigger");
            var cancelArgs=new object[]{player,true,swing,prevSwing,anim,view};
            Call(t,"CancelIntoBlock",cancelArgs);
            Check(cancelArgs[2]==null && cancelArgs[3]==null && swing.stops==1 && swing.done,"CancelIntoBlock stops/nulls current attack and clears m_previousAttack");
            Check(Seen(DiagEvent.BlockRecoveryCancel)==cancels+1,"CancelIntoBlock counts recovery cancel once");
            Check(anim.resetTriggers.Count==3 && anim.resetTriggers[0]=="swing_sword0" && anim.resetTriggers[2]=="swing_sword2","chain attack triggers reset");
            Check(anim.crossFades.Count==1 && anim.crossFades[0].Item1==Animator.StringToHash("Shield blocking") && anim.crossFades[0].Item3==0,"Layer 0 crossfaded to Shield blocking");
            Check(!TryHit(t,swing,out hitState) && !hitState,"stray wind-up animation event suppressed after CancelIntoBlock");
            Call(t,"RecordTrigger",swing,player,hitState);
            Check(!(bool)Call(t,"SuppressCancelledTrail",player),"TrailOn suppressed during crossfade");
            cancelArgs[2]=null;
            Call(t,"CancelIntoBlock",cancelArgs);
            Check(anim.crossFades.Count==1,"CancelIntoBlock does not double-crossfade on same block");
            player.attacking=false;
        }

        static void TestWindupCancelHoldSuppression(System.Type t,Attack nextSwing)
        {
            object st;
            Check(!TryStart(t,false,true,false,false,(Attack)null,out st),"wind-up cancel enforces 0.08s cooldown");
            Time.time=10.085f;
            int holdSuppressed=Seen(DiagEvent.BlockQueueCleared);
            Check(!TryStart(t,false,true,false,false,(Attack)null,out st) &&
                !TryStart(t,false,true,false,false,(Attack)null,out st) &&
                Seen(DiagEvent.BlockQueueCleared)==holdSuppressed+1,"stale held LMB stays suppressed after crossfade into Blocking and counts once");
            Check(TryStart(t,true,true,false,true,(Attack)null,out st),"fresh MMB click permitted while holding LMB+RMB");
            Check(!TryStart(t,false,true,false,false,(Attack)null,out st),"stale held LMB stays suppressed after failed/unstarted MMB click");
            Call(t,"TrackBlockInput",player,false);
            Check(!(bool)Call(t,"SuppressCancelledTrail",player),"TrailOn stays suppressed after quick block tap until crossfade finishes");
            Check(TryStart(t,false,false,true,false,(Attack)null,out st),"wind-up cancel unlocks on fresh press after 0.08s");
            Call(t,"OnAttackStarted",player,true,nextSwing,st);
            Check((bool)Call(t,"SuppressCancelledTrail",player),"new attack immediately re-enables TrailOn");
        }

        static void TestToggleAndWindupCancel(System.Type t,Attack swing,Attack prevSwing,Attack nextSwing,
            Animator anim,ZNetView view,int attackTag)
        {
            object[] blkArgs;
            TestToggleBlockPreservesMultiHit(t,swing,prevSwing,anim,view,out blkArgs);
            TestWindupCancelCrossfade(t,swing,prevSwing,anim,view,attackTag,blkArgs);
            TestWindupCancelHoldSuppression(t,nextSwing);
        }

        static void TestPostHitCadenceAndCounter(System.Type t,Attack singleSwing,Attack nextSwing,Attack bowShot,
            Attack prevSwing,Animator anim,ZNetView view,int attackTag)
        {
            object st;
            // Post-hit cancel with spear_poke (len=0.367, exit=1.30, dur=0.30): 0.168 + 0.30 = 0.468s.
            anim.crossFades.Clear();anim.resetTriggers.Clear();anim.current=default(AnimatorStateInfo);
            PreparePostHitCancel(t,singleSwing,prevSwing,anim,view,1,1f,
                new AnimatorStateInfo{tagHash=attackTag,shortNameHash=Animator.StringToHash("spear_poke"),length=0.367f,normalizedTime=0.842f},15f);
            Check(anim.resetTriggers.Count==1 && anim.resetTriggers[0]=="spear_poke","single attack trigger reset");
            Check(anim.crossFades.Count==1 && anim.crossFades[0].Item1==Animator.StringToHash("One handed Blocking"),"one-handed blocking crossfade");
            AssertCooldownWindow(t,15.40f,15.48f,"spear_poke exit + 0.30s transition prevents DPS exploit","spear_poke unlocks at exact vanilla exit + transition");

            // Bow rapid-fire guard.
            PreparePostHitCancel(t,bowShot,prevSwing,anim,view,3,1f,
                new AnimatorStateInfo{tagHash=attackTag,shortNameHash=Animator.StringToHash("bow fire"),length=0.700f,normalizedTime=0.239f},16f);
            Time.time=16.30f;
            Check(!(bool)Call(t,"DelayBowDrawDuringCooldown",player,0f),"fresh bow draw delayed during post-shot cancel cooldown (no 2.7x rapid-fire)");
            Check((bool)Call(t,"DelayBowDrawDuringCooldown",player,0.25f),"active bow draw never dropped by cooldown");
            Check((bool)Call(t,"DelayBowDrawDuringCooldown",player,-1f),"cancelled bow draw reset still allowed");
            Time.time=16.61f;
            Check((bool)Call(t,"DelayBowDrawDuringCooldown",player,0f),"bow draw allowed once exact vanilla recoil elapses");

            // Mid-swing Speed() recovery protection: battleaxe_attack 2 -> 1.428s.
            PreparePostHitCancel(t,singleSwing,prevSwing,anim,view,8,2.0f,
                new AnimatorStateInfo{tagHash=attackTag,shortNameHash=Animator.StringToHash("battleaxe_attack 2"),length=0.400f,normalizedTime=0.661f},17f);
            AssertCooldownWindow(t,18.20f,18.45f,"battleaxe_attack 2 accounts for post-hit Speed(0.4) + 0.30s transition","battleaxe_attack 2 unlocks at exact vanilla recovery");

            // Exit transition cancel: swing_sledge -> Movement (trans.norm=0.20 -> 0.40s remaining).
            anim.layer0Blending=true;
            anim.layer0Next=default(AnimatorStateInfo);
            anim.layer0Trans=new AnimatorTransitionInfo{normalizedTime=0.20f};
            PreparePostHitCancel(t,singleSwing,prevSwing,anim,view,2,1.0f,
                new AnimatorStateInfo{tagHash=attackTag,shortNameHash=Animator.StringToHash("swing_sledge"),length=1.667f,normalizedTime=1.10f},19f);
            anim.layer0Blending=false;
            AssertCooldownWindow(t,19.30f,19.42f,"cancelling during attack -> Movement exit transition preserves remaining transition duration","exit transition cooldown expires cleanly");

            // Same-tick cancel-parry: UnlockCounterOnBlock runs BEFORE CancelIntoBlock.
            Time.time=19.6f;
            singleSwing.done=false;singleSwing.stops=0;
            player.m_currentAttack=singleSwing;player.attacking=true;
            anim.layer0=new AnimatorStateInfo{tagHash=attackTag,shortNameHash=Animator.StringToHash("spear_poke"),length=0.367f,normalizedTime=0.50f};
            Call(t,"TrackBlockInput",player,false);Call(t,"TrackBlockInput",player,true);
            FireTrigger(t,singleSwing);
            player.blocking=true;
            float sameTickTimer=-1f;
            SimulateBlockAttack(t,player,new HitData(),ref sameTickTimer,true,true);
            player.blocking=false;
            Call(t,"CancelIntoBlock",new object[]{player,true,singleSwing,prevSwing,anim,view});
            player.attacking=false;
            Check(TryStart(t,false,true,true,false,(Attack)null,out st),"same-tick cancel-parry unlock not clobbered by CancelIntoBlock");

            // Missing blocking state fallback + Layer 1 clear + genuine BlockDamage counter unlock.
            anim.crossFades.Clear();anim.resetTriggers.Clear();
            anim.missingStates.Add(Animator.StringToHash("Battleaxe Blocking"));
            anim.current=new AnimatorStateInfo{tagHash=attackTag,shortNameHash=Animator.StringToHash("Shovel 1"),length=1.2f,normalizedTime=0.10f};
            anim.blending=false;
            PreparePostHitCancel(t,nextSwing,prevSwing,anim,view,8,1.0f,
                new AnimatorStateInfo{tagHash=attackTag,shortNameHash=Animator.StringToHash("battleaxe_attack 1"),length=1.0f,normalizedTime=0.50f},20f);
            Check(anim.resetTriggers.Count==2 && anim.resetTriggers[0]=="swing_axe0" && anim.resetTriggers[1]=="swing_axe1","random attack triggers reset");
            Check(anim.crossFades.Count==2 &&
                anim.crossFades[0].Item1==Animator.StringToHash("Movement") && anim.crossFades[0].Item3==0 &&
                anim.crossFades[1].Item1==Animator.StringToHash("None") && anim.crossFades[1].Item3==1,"missing blocking state falls back to Movement and clears Layer 1 attack");
            Time.time=20.60f;
            Check(!TryStart(t,false,false,true,false,(Attack)null,out st),"post-hit cancel enforces anti-DPS recovery cooldown");
            float bt=0.10f;
            SimulateBlockAttack(t,player,new HitData(),ref bt,false,false);
            Check(!TryStart(t,false,false,true,false,(Attack)null,out st),"failed BlockAttack does not unlock counter-attack");
            SimulateBlockAttack(t,player,new HitData(),ref bt,true,false,new HitData());
            Check(!TryStart(t,false,false,true,false,(Attack)null,out st),"guard-broken/out-of-stamina BlockAttack without BlockDamage does not unlock counter-attack");
            SimulateBlockAttack(t,player,new HitData(),ref bt,true,true);
            Check(TryStart(t,false,false,true,false,(Attack)null,out st),"real block/parry with BlockDamage immediately unlocks counter-attack");
        }

        static void TestHitstopLengthAndFallbacks(System.Type t,Attack singleSwing,Attack prevSwing,
            Animator anim,ZNetView view,int attackTag)
        {
            // Same-tick hitstop unfreeze -> CancelIntoBlock preserves real 1.667s sledge length.
            Time.time=25f;
            singleSwing.done=false;singleSwing.stops=0;
            player.m_currentAttack=singleSwing;player.attacking=true;player.blocking=true;
            anim.missingStates.Clear();anim.crossFades.Clear();anim.resetTriggers.Clear();
            anim.statei=2;anim.speed=0.0001f;
            anim.layer0=new AnimatorStateInfo{tagHash=attackTag,shortNameHash=Animator.StringToHash("swing_sledge"),length=16670f,normalizedTime=0.80f};
            anim.current=default(AnimatorStateInfo);
            Call(t,"TrackBlockInput",player,false);Call(t,"TrackBlockInput",player,true);
            FireTrigger(t,singleSwing);
            Call(t,"UnfreezeOnBlock",new object[]{player,anim,0.10f,1.0f});
            player.blocking=false;
            Call(t,"CancelIntoBlock",new object[]{player,true,singleSwing,prevSwing,anim,view});
            player.attacking=false;
            AssertCooldownWindow(t,25.90f,26.15f,"same-tick hitstop unfreeze preserves real 1.667s sledge length instead of 0.5s fallback","same-tick hitstop sledge cooldown expires cleanly");

            // Frozen speed entering-attack transition reading (10000 * 0.0001 = 1.0 -> 0.70s).
            anim.layer0Blending=true;anim.blending=true;
            anim.layer0Next=new AnimatorStateInfo{tagHash=attackTag,shortNameHash=Animator.StringToHash("knife slash 2"),length=10000f,normalizedTime=0.50f};
            anim.current=default(AnimatorStateInfo);anim.next=default(AnimatorStateInfo);
            PreparePostHitCancel(t,singleSwing,prevSwing,anim,view,1,0.0001f,default(AnimatorStateInfo),30f);
            AssertCooldownWindow(t,30.60f,30.72f,"frozen speed length*speed recovery preserves real clip duration + transition","frozen speed cooldown expires cleanly");

            // Post-hit 0.2x speed (len=5.5f > 5f, speed=0.2f -> unscaled=1.1s, sword_secondary exit=1.0, trans=0.2, post=0.2).
            anim.layer0Blending=false;anim.blending=false;
            PreparePostHitCancel(t,singleSwing,prevSwing,anim,view,1,0.2f,
                new AnimatorStateInfo{tagHash=attackTag,shortNameHash=Animator.StringToHash("sword_secondary"),length=5.5f,normalizedTime=0.80f},31f);
            AssertCooldownWindow(t,32.90f,33.15f,"0.2x post-hit clip with len>5 preserves real unscaled length instead of 0.5s fallback","0.2x post-hit cooldown expires cleanly");

            // NaN clip length falls back safely to 0.5s; valid length with invalid speed uses raw len.
            PreparePostHitCancel(t,singleSwing,prevSwing,anim,view,1,float.NaN,
                new AnimatorStateInfo{tagHash=attackTag,shortNameHash=Animator.StringToHash("knife slash 2"),length=1.0f,normalizedTime=0.50f},34f);
            AssertCooldownWindow(t,34.60f,34.72f,"invalid animSpeed falls back to raw valid clip length","raw clip length cooldown expires cleanly");
            PreparePostHitCancel(t,singleSwing,prevSwing,anim,view,1,1.0f,
                new AnimatorStateInfo{tagHash=attackTag,shortNameHash=Animator.StringToHash("knife slash 2"),length=float.NaN,normalizedTime=0.50f},35f);
            AssertCooldownWindow(t,35.40f,35.46f,"NaN clip length falls back safely to 0.5s","NaN fallback cooldown expires cleanly");
            Check((bool)Call(t,"SuppressCancelledTrail",player),"TrailOn allowed once crossfade window elapses");
        }

        static void TestSubTickAndOrphanCancel(System.Type t,Attack swing,Attack prevSwing,Attack sideAttack,
            Animator anim,ZNetView view,int attackTag)
        {
            bool hitState;
            player.m_currentAttack=swing;
            anim.statei=4;anim.speed=1.0f;anim.crossFades.Clear();
            Call(t,"TrackBlockInput",player,false);Call(t,"TrackBlockInput",player,true);

            // Staggered or non-current trigger does not mark post-hit recovery; second hit suppressed.
            player.staggering=true;FireTrigger(t,swing);player.staggering=false;
            FireTrigger(t,sideAttack);
            int cancels=Seen(DiagEvent.BlockRecoveryCancel);
            Check(TryHit(t,swing,out hitState) && hitState,"first hit allowed before cancel");
            Call(t,"RecordTrigger",swing,player,hitState);
            var blkArgs=new object[]{player,false,true,swing,anim,view};
            Call(t,"AllowRecoveryBlock",blkArgs);
            Check((bool)blkArgs[1] && Seen(DiagEvent.BlockRecoveryCancel)==cancels,"post-hit recovery allows block without mutating cancel state");
            // Sub-tick cancel-parry marks lastCancelled when an incoming hit arrives before UpdateBlock.
            player.blocking=true;
            float subTimer=-1f;
            SimulateBlockAttack(t,player,new HitData(),ref subTimer,true,true);
            player.blocking=false;
            Check(Seen(DiagEvent.BlockRecoveryCancel)==cancels+1 && !TryHit(t,swing,out hitState) && !hitState,
                "sub-tick incoming hit marks cancel and suppresses follow-up hit");
            Call(t,"RecordTrigger",swing,player,hitState);

            // Thrown spear / last-in-stack consumable + stale orphanedRecovery cleanup.
            Time.time=40f;
            var spear=new Attack{m_attackType=Attack.AttackType.Projectile,m_projectileBursts=1,m_consumeItem=true};
            player.m_currentAttack=spear;player.attacking=true;
            Check(TryHit(t,spear,out hitState) && hitState,"spear throw eligible before ConsumeItem");
            spear.done=true;Call(t,"ClearOnStop",spear);player.m_currentAttack=null;
            Call(t,"RecordTrigger",spear,player,hitState);
            var spearBlk=new object[]{player,false,true,(Attack)null,anim,view};
            Call(t,"AllowRecoveryBlock",spearBlk);
            Check((bool)spearBlk[1],"thrown spear / last bomb allows recovery block during follow-through");
            anim.crossFades.Clear();
            anim.layer0=new AnimatorStateInfo{tagHash=attackTag,shortNameHash=Animator.StringToHash("spear_throw"),length=1.0f,normalizedTime=0.60f};
            int orphanCancels=Seen(DiagEvent.BlockRecoveryCancel);
            var cancelArgs=new object[]{player,true,(Attack)null,prevSwing,anim,view};
            Call(t,"CancelIntoBlock",cancelArgs);
            Check(anim.crossFades.Count==1 && cancelArgs[3]==null && Seen(DiagEvent.BlockRecoveryCancel)==orphanCancels+1,"orphaned spear throw crossfades, clears previous attack and counts cancel");
            player.attacking=false;
            Call(t,"TrackBlockInput",player,false);
            Call(t,"CancelIntoBlock",new object[]{player,false,(Attack)null,(Attack)null,anim,view});
            player.attacking=true;Call(t,"TrackBlockInput",player,true);
            spearBlk[1]=false;Call(t,"AllowRecoveryBlock",spearBlk);
            Check(!(bool)spearBlk[1],"stale orphanedRecovery cleared on first non-attack UpdateBlock tick");
            player.attacking=false;
        }

        static void TestBlockCancelGatesAndQueues(System.Type t,Attack prevSwing,Attack sideAttack,
            Animator anim,ZNetView view,int attackTag,Player other)
        {
            object st;
            var swing=new Attack{m_attackType=Attack.AttackType.Horizontal};
            var nextSwing=new Attack{m_attackType=Attack.AttackType.Horizontal};
            TestSubTickAndOrphanCancel(t,swing,prevSwing,sideAttack,anim,view,attackTag);

            // Restore swing and verify exclusion gates.
            player.m_currentAttack=swing;FireTrigger(t,swing);
            Call(t,"TrackBlockInput",player,false);Call(t,"TrackBlockInput",player,true);
            var blkArgs=new object[]{player,false,true,swing,anim,view};
            Call(t,"AllowRecoveryBlock",blkArgs);
            Check((bool)blkArgs[1],"swing restored for subsequent gate checks");
            anim.statei=9;
            blkArgs[1]=false;Call(t,"AllowRecoveryBlock",blkArgs);Check(!(bool)blkArgs[1],"fishing rod excluded from block cancel");
            anim.crossFades.Clear();
            var cancelArgs=new object[]{player,true,swing,prevSwing,anim,view};
            Call(t,"CancelIntoBlock",cancelArgs);
            Check(cancelArgs[2]==swing && anim.crossFades.Count==0,"fishing rod excluded from CancelIntoBlock");
            anim.statei=4;
            view.data.owner=2;
            blkArgs[1]=false;Call(t,"AllowRecoveryBlock",blkArgs);Check(!(bool)blkArgs[1],"non-owner view cannot recovery block");
            Call(t,"CancelIntoBlock",cancelArgs);Check(cancelArgs[2]==swing,"non-owner view cannot CancelIntoBlock");
            view.data.owner=1;
            Call(t,"CancelIntoBlock",new object[]{other,true,swing,prevSwing,anim,view});
            Check(anim.crossFades.Count==0,"remote player ignored by CancelIntoBlock");

            AssertGateBlocksCancel(t,blkArgs,v=>{player.dodging=v;},"dodge blocks cancel");
            AssertGateBlocksCancel(t,blkArgs,v=>{player.placeMode=v;},"place mode blocks cancel");
            AssertGateBlocksCancel(t,blkArgs,v=>{player.encumbered=v;},"encumbered blocks cancel");
            AssertGateBlocksCancel(t,blkArgs,v=>{player.minorAction=v;},"minor action blocks cancel");
            AssertGateBlocksCancel(t,blkArgs,v=>{player.staggering=v;},"staggering blocks cancel");
            AssertGateBlocksCancel(t,blkArgs,v=>{player.dead=v;},"dead blocks cancel");
            AssertGateBlocksCancel(t,blkArgs,v=>{player.swimming=v;},"swimming blocks cancel");
            AssertGateBlocksCancel(t,blkArgs,v=>{player.drawing=v;},"bow draw excluded from block cancel");

            // Failed chain attempt preserves orphaned recovery until !InAttack().
            Time.time=42f;player.attacking=true;
            Check(TryStart(t,false,true,true,false,swing,out st),"fresh chain click starts attempt");
            Call(t,"ClearOnStop",swing);player.m_currentAttack=null;
            Call(t,"OnAttackStarted",player,false,(Attack)null,st);
            var orphanBlk=new object[]{player,false,true,(Attack)null,anim,view};
            Call(t,"AllowRecoveryBlock",orphanBlk);
            Check((bool)orphanBlk[1],"failed out-of-stamina chain keeps recovery block up while InAttack");
            player.attacking=false;orphanBlk[1]=false;
            Call(t,"AllowRecoveryBlock",orphanBlk);
            Check(!(bool)orphanBlk[1],"orphaned recovery clears once animation finishes");
            player.m_currentAttack=swing;FireTrigger(t,swing);

            // FullTurnOnBlock + rising-edge queue clear + per-channel SuppressHeldChainOnBlock.
            player.blocking=false;
            var rotArgs=new object[]{player,0.2f,true,swing,anim};
            Call(t,"FullTurnOnBlock",rotArgs);Check(Mathf.Approximately((float)rotArgs[1],0.2f),"full turn requires active IsBlocking");
            player.blocking=true;Call(t,"FullTurnOnBlock",rotArgs);Check(Mathf.Approximately((float)rotArgs[1],1f),"full turn speed while cancel-blocking");
            rotArgs[1]=0.2f;anim.statei=9;Call(t,"FullTurnOnBlock",rotArgs);Check(Mathf.Approximately((float)rotArgs[1],0.2f),"fishing rod keeps normal turn speed");
            anim.statei=4;rotArgs[1]=0.2f;rotArgs[3]=new Attack{m_attackType=Attack.AttackType.None};
            Call(t,"FullTurnOnBlock",rotArgs);Check(Mathf.Approximately((float)rotArgs[1],0.2f),"unsupported attack keeps attack turn speed");
            player.blocking=false;

            Call(t,"TrackBlockInput",player,false);Call(t,"TrackBlockInput",player,true);
            int cleared=Seen(DiagEvent.BlockQueueCleared);
            var queueArgs=new object[]{player,true,0.4f,0.3f};
            Call(t,"ClearQueuedOnBlock",queueArgs);
            Check((float)queueArgs[2]==0f && (float)queueArgs[3]==0f && Seen(DiagEvent.BlockQueueCleared)==cleared+1,"rising edge of block clears buffered attacks");
            queueArgs[2]=0.4f;queueArgs[3]=0.3f;Call(t,"ClearQueuedOnBlock",queueArgs);
            Check(Mathf.Approximately((float)queueArgs[2],0.4f) && Seen(DiagEvent.BlockQueueCleared)==cleared+1,"held/toggled block preserves counter-attack buffer");

            int chainCleared=Seen(DiagEvent.BlockQueueCleared);
            Check(!TryStart(t,false,true,false,false,swing,out st),"stale primary hold-chain suppressed while blocking");
            Check(!TryStart(t,false,true,false,false,swing,out st) && Seen(DiagEvent.BlockQueueCleared)==chainCleared+1,"stale hold-chain counted once per block");
            Check(!TryStart(t,false,true,false,true,swing,out st),"secondary press does not allow primary hold-chain");
            object secSt;
            Check(TryStart(t,true,true,false,true,swing,out secSt),"fresh secondary press counter-attacks cleanly");
            Check(!TryStart(t,false,true,false,false,swing,out st),"primary hold stays suppressed until secondary actually starts");
            Call(t,"OnAttackStarted",player,true,nextSwing,secSt);
            Check(TryStart(t,false,true,false,false,nextSwing,out st),"Toggle Block combo continues once attack started");
            Call(t,"TrackBlockInput",player,false);
            queueArgs[1]=false;queueArgs[2]=0.4f;queueArgs[3]=0.3f;Call(t,"ClearQueuedOnBlock",queueArgs);
            Check(Mathf.Approximately((float)queueArgs[2],0.4f),"not blocking keeps attack queue");
        }

        static void TestHitstopUnfreezeAndParry(System.Type t,Animator anim,ZNetView view,int attackTag,Player other)
        {
            object st;
            var swing=new Attack{m_attackType=Attack.AttackType.Horizontal};
            var nextSwing=new Attack{m_attackType=Attack.AttackType.Horizontal};
            player.m_currentAttack=swing;

            // UnfreezeOnBlock ends hitstop freeze-frame while deferring skipped hitstop until Chain/Stop.
            Time.time=50f;
            var freezeAnim=new Animator{speed=0.0001f};
            freezeAnim.layer0=new AnimatorStateInfo{tagHash=attackTag,length=1.0f,normalizedTime=0.5f};
            player.blocking=true;player.attacking=true;swing.canChain=true;
            Call(t,"TrackBlockInput",player,true);
            var freezeArgs=new object[]{player,freezeAnim,0.15f,1.2f};
            Call(t,"UnfreezeOnBlock",freezeArgs);
            Check((float)freezeArgs[2]==0f && Mathf.Approximately(freezeAnim.speed,1.2f),"hitstop unfrozen to saved speed");
            Time.time=50.30f;Call(t,"DelayChainAfterUnfreeze",player);
            Check(!TryStart(t,false,true,true,false,swing,out st),"post-chain hitstop cooldown blocks early combo swing (no DPS exploit)");
            player.drawing=true;Check(TryStart(t,false,false,false,false,(Attack)null,out st),"bow release bypasses hitstop cooldown");player.drawing=false;
            Time.time=50.50f;Call(t,"ClearOnStop",swing);player.attacking=false;
            Check(!TryStart(t,true,true,false,true,(Attack)null,out st),"secondary attack after Stop waits full skipped hitstop");
            Time.time=50.66f;Check(TryStart(t,true,true,false,true,(Attack)null,out st),"secondary attack allowed once vanilla Stop+hitstop elapses");
            Call(t,"OnAttackStarted",player,true,nextSwing,st);

            // Non-chaining weapon waits until Attack.Stop(); zero saved speed falls back to 1.
            swing.canChain=false;player.attacking=true;Time.time=60f;
            freezeAnim.speed=0.0001f;freezeAnim.layer0=default(AnimatorStateInfo);
            freezeAnim.current=new AnimatorStateInfo{tagHash=attackTag,length=float.NaN};
            freezeArgs[2]=0.15f;freezeArgs[3]=0f;
            Call(t,"UnfreezeOnBlock",freezeArgs);
            Check((float)freezeArgs[2]==0f && Mathf.Approximately(freezeAnim.speed,1f),"zero saved speed falls back to 1");
            Time.time=60.20f;Call(t,"DelayChainAfterUnfreeze",player);
            Time.time=60.40f;Call(t,"ClearOnStop",swing);player.attacking=false;
            AssertCooldownWindow(t,60.40f,60.56f,"non-chaining stop enforces full skipped hitstop cooldown","non-chaining next swing allowed at exact vanilla cadence");

            // Fallback activation, null-attack non-leak, and not-blocking guard.
            Time.time=70f;freezeArgs[2]=0.10f;Call(t,"UnfreezeOnBlock",freezeArgs);
            Check(!TryStart(t,false,false,true,false,(Attack)null,out st),"fallback activates hitstop cooldown when not in attack");
            Time.time=70.15f;player.m_currentAttack=null;freezeArgs[2]=0.15f;Call(t,"UnfreezeOnBlock",freezeArgs);
            Check((float)freezeArgs[2]==0f && TryStart(t,false,false,true,false,(Attack)null,out st),"null-attack unfreeze does not leak pending hitstop");
            player.m_currentAttack=swing;player.blocking=false;freezeArgs[2]=0.15f;freezeAnim.speed=0.0001f;
            Call(t,"UnfreezeOnBlock",freezeArgs);
            Check(Mathf.Approximately((float)freezeArgs[2],0.15f),"not blocking keeps hitstop");

            // Parry window extension and sub-tick -1f parry fix.
            var hit=new HitData();
            Plugin.ParryWindow=0.35f;
            AssertParryWindowMap(t,player,hit,0.30f,0f,"parry window extended to 0.35s maps 0.30s -> 0s");
            AssertParryWindowMap(t,player,hit,0.10f,0.10f,"within vanilla window untouched");
            AssertParryWindowMap(t,player,hit,0.36f,0.36f,"past ParryWindow stays normal block");
            Plugin.ParryWindow=0.25f;
            AssertParryWindowMap(t,player,hit,0.30f,0.30f,"vanilla 0.25s ParryWindow leaves 0.30s untouched");
            Plugin.ResponsiveBlock=false;player.blocking=true;
            AssertParryWindowMap(t,player,hit,-1f,-1f,"pure vanilla skips sub-tick fix");
            Plugin.ParryWindow=0.35f;
            AssertParryWindowMap(t,player,hit,-1f,0f,"ParryWindow > 0.25 enables sub-tick -1f fix even with ResponsiveBlock=false");
            Plugin.ResponsiveBlock=true;player.blocking=false;
            AssertParryWindowMap(t,player,hit,-1f,-1f,"-1f ignored when not blocking");
            AssertParryWindowMap(t,other,hit,0.30f,0.30f,"remote player parry window untouched");

            // Teardown & disabled toggle.
            FireTrigger(t,swing);
            Call(t,"TrackBlockInput",player,false);Call(t,"TrackBlockInput",player,true);
            Call(t,"ClearOnPlayerDestroy",player);
            var blkArgs=new object[]{player,false,true,swing,anim,view};
            Call(t,"AllowRecoveryBlock",blkArgs);
            Check(!(bool)blkArgs[1],"player destroy clears static attack state");
            Plugin.ResponsiveBlock=false;FireTrigger(t,swing);
            Check(TryStart(t,false,true,false,false,swing,out st),"disabled toggle allows vanilla start");
            Plugin.ResponsiveBlock=true;player.m_currentAttack=null;Time.time=0f;
            Check(Diagnostics.events.Contains(DiagEvent.BlockQueueCleared) &&
                Diagnostics.events.Contains(DiagEvent.BlockUnfreeze),"block cancel telemetry emitted");
        }

        static void BlockCancelTests()
        {
            var t=typeof(BlockCancel);
            Call(t,"ClearOnSessionStop");
            TestBlockCancelEligibility();

            var prevSwing=new Attack{m_attackType=Attack.AttackType.Horizontal};
            var swing=new Attack{m_attackType=Attack.AttackType.Horizontal,m_attackAnimation="swing_sword",m_attackChainLevels=3};
            swing.onStop=()=>{Call(t,"ClearOnStop",swing);};
            var nextSwing=new Attack{m_attackType=Attack.AttackType.Horizontal,m_attackAnimation="swing_axe",m_attackRandomAnimations=2};
            var singleSwing=new Attack{m_attackType=Attack.AttackType.Vertical,m_attackAnimation="spear_poke"};
            var bowShot=new Attack{m_attackType=Attack.AttackType.Projectile,m_projectileBursts=1,m_attackAnimation="bow_fire"};
            var sideAttack=new Attack{m_attackType=Attack.AttackType.Area};
            var view=player.GetComponent<ZNetView>()??player.gameObject.AddComponent<ZNetView>();
            view.data.owner=1;
            var anim=new Animator{statei=4};
            var other=new GameObject("Other").AddComponent<Player>();
            int attackTag=Animator.StringToHash("attack");

            TestToggleAndWindupCancel(t,swing,prevSwing,nextSwing,anim,view,attackTag);
            TestPostHitCadenceAndCounter(t,singleSwing,nextSwing,bowShot,prevSwing,anim,view,attackTag);
            TestHitstopLengthAndFallbacks(t,singleSwing,prevSwing,anim,view,attackTag);
            TestBlockCancelGatesAndQueues(t,prevSwing,sideAttack,anim,view,attackTag,other);
            TestHitstopUnfreezeAndParry(t,anim,view,attackTag,other);
        }
    }
}
