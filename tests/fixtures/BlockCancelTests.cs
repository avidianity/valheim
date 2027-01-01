using UnityEngine;

namespace ValheimQoL
{
    public static partial class WorldTests
    {
        static void BlockCancelTests()
        {
            var t=typeof(BlockCancel);
            // Attack type eligibility.
            Check(!BlockCancel.Supported(null),"null attack unsupported");
            Check(BlockCancel.Supported(new Attack{m_attackType=Attack.AttackType.Horizontal}),"horizontal melee supported");
            Check(BlockCancel.Supported(new Attack{m_attackType=Attack.AttackType.Vertical}),"vertical melee supported");
            Check(BlockCancel.Supported(new Attack{m_attackType=Attack.AttackType.Area}),"area attack supported");
            Check(BlockCancel.Supported(new Attack{m_attackType=Attack.AttackType.Projectile,m_projectileBursts=1}),"single-burst projectile supported");
            Check(!BlockCancel.Supported(new Attack{m_attackType=Attack.AttackType.Projectile,m_projectileBursts=3}),"multi-burst projectile excluded");
            Check(!BlockCancel.Supported(new Attack{m_attackType=Attack.AttackType.None}),"non-attack excluded");
            Check(!BlockCancel.Supported(new Attack{m_attackType=Attack.AttackType.Horizontal,done=true}),"finished attack excluded");

            var swing=new Attack{m_attackType=Attack.AttackType.Horizontal};
            var nextSwing=new Attack{m_attackType=Attack.AttackType.Horizontal};
            var view=player.GetComponent<ZNetView>()??player.gameObject.AddComponent<ZNetView>();
            view.data.owner=1;

            // Before OnAttackTrigger (during wind-up), recovery block is NOT allowed.
            var blkArgs=new object[]{player,false,true,swing,view};
            Call(t,"AllowRecoveryBlock",blkArgs);
            Check(!(bool)blkArgs[1],"cannot cancel wind-up into block");

            // Staggered or remote trigger is ignored.
            player.staggering=true;
            Call(t,"RecordTrigger",swing,player);
            player.staggering=false;
            Call(t,"AllowRecoveryBlock",blkArgs);
            Check(!(bool)blkArgs[1],"staggered trigger ignored");

            // After OnAttackTrigger fires, pressing RMB allows recovery block immediately.
            Call(t,"RecordTrigger",swing,player);
            Call(t,"AllowRecoveryBlock",blkArgs);
            Check((bool)blkArgs[1],"post-hit recovery allows block");

            // Non-owner ZNetView rejected.
            view.data.owner=2;
            blkArgs[1]=false;
            Call(t,"AllowRecoveryBlock",blkArgs);
            Check(!(bool)blkArgs[1],"non-owner view cannot recovery block");
            view.data.owner=1;

            // All other vanilla block gates still apply (dodge, placeMode, encumbered, minorAction, staggering).
            player.dodging=true;blkArgs[1]=false;Call(t,"AllowRecoveryBlock",blkArgs);Check(!(bool)blkArgs[1],"dodge blocks recovery block");player.dodging=false;
            player.placeMode=true;blkArgs[1]=false;Call(t,"AllowRecoveryBlock",blkArgs);Check(!(bool)blkArgs[1],"place mode blocks recovery block");player.placeMode=false;
            player.encumbered=true;blkArgs[1]=false;Call(t,"AllowRecoveryBlock",blkArgs);Check(!(bool)blkArgs[1],"encumbered blocks recovery block");player.encumbered=false;
            player.minorAction=true;blkArgs[1]=false;Call(t,"AllowRecoveryBlock",blkArgs);Check(!(bool)blkArgs[1],"minor action blocks recovery block");player.minorAction=false;
            player.staggering=true;blkArgs[1]=false;Call(t,"AllowRecoveryBlock",blkArgs);Check(!(bool)blkArgs[1],"staggering blocks recovery block");player.staggering=false;

            // Next attack in a combo resets recovery block until its own hit triggers.
            blkArgs[1]=false;blkArgs[3]=nextSwing;
            Call(t,"AllowRecoveryBlock",blkArgs);
            Check(!(bool)blkArgs[1],"new combo swing wind-up cannot cancel");

            // Rotation speed restored to 1.0 during recovery block.
            var rotArgs=new object[]{player,0.2f,true,swing};
            Call(t,"FullTurnOnBlock",rotArgs);
            Check(Mathf.Approximately((float)rotArgs[1],1f),"full turn speed while recovery blocking");
            rotArgs[1]=0.2f;rotArgs[3]=nextSwing;
            Call(t,"FullTurnOnBlock",rotArgs);
            Check(Mathf.Approximately((float)rotArgs[1],0.2f),"untriggered swing keeps attack turn speed");

            // Queued attack timers cleared when blocking.
            var queueArgs=new object[]{player,true,0.4f,0.3f};
            Call(t,"ClearQueuedOnBlock",queueArgs);
            Check((float)queueArgs[2]==0f && (float)queueArgs[3]==0f,"blocking clears buffered attacks");
            queueArgs[1]=false;queueArgs[2]=0.4f;queueArgs[3]=0.3f;
            Call(t,"ClearQueuedOnBlock",queueArgs);
            Check((float)queueArgs[2]==0.4f,"not blocking keeps attack queue");

            // SuppressHeldChainOnBlock stops stale hold-chaining during attack, allows fresh attack click or idle counter-attack.
            player.attacking=true;
            Check(!(bool)Call(t,"SuppressHeldChainOnBlock",player,true,false,false),"stale hold-chain suppressed while blocking");
            Check((bool)Call(t,"SuppressHeldChainOnBlock",player,true,true,false),"fresh primary click can counter-attack");
            Check((bool)Call(t,"SuppressHeldChainOnBlock",player,true,false,true),"fresh secondary click can counter-attack");
            player.attacking=false;
            Check((bool)Call(t,"SuppressHeldChainOnBlock",player,true,false,false),"idle hold can attack");

            // UnfreezeOnBlock ends hitstop freeze-frame when blocking.
            var anim=new Animator{speed=0.0001f};
            player.blocking=true;
            var freezeArgs=new object[]{player,anim,0.15f,1.2f};
            Call(t,"UnfreezeOnBlock",freezeArgs);
            Check((float)freezeArgs[2]==0f && Mathf.Approximately(anim.speed,1.2f),"hitstop unfrozen to saved speed");
            anim.speed=0.0001f;
            freezeArgs[2]=0.15f;freezeArgs[3]=0f;
            Call(t,"UnfreezeOnBlock",freezeArgs);
            Check((float)freezeArgs[2]==0f && Mathf.Approximately(anim.speed,1f),"zero saved speed falls back to 1");
            player.blocking=false;
            freezeArgs[2]=0.15f;anim.speed=0.0001f;
            Call(t,"UnfreezeOnBlock",freezeArgs);
            Check(Mathf.Approximately((float)freezeArgs[2],0.15f),"not blocking keeps hitstop");

            // Stop clears lastTriggered; disabled toggle bypasses hooks.
            Call(t,"ClearOnStop",swing);
            blkArgs[1]=false;blkArgs[3]=swing;
            Call(t,"AllowRecoveryBlock",blkArgs);
            Check(!(bool)blkArgs[1],"stopped attack cleared");

            Plugin.ResponsiveBlock=false;
            Call(t,"RecordTrigger",swing,player);
            Check((bool)Call(t,"SuppressHeldChainOnBlock",player,true,false,false),"disabled toggle allows vanilla start");
            Plugin.ResponsiveBlock=true;
        }
    }
}
