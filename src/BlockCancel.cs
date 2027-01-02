using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    [HarmonyPatch]
    internal static class BlockCancel
    {
        private const float VanillaParryWindow = 0.25f;
        private const float CancelFadeSeconds = 0.04f;
        private const float TrailSuppressMargin = 0.05f;
        private const float WindupCancelCooldown = 0.08f;
        private const float MaxRecoveryCooldown = 3.0f;
        private const int FishingRodState = 9;

        internal struct AttackCadence
        {
            internal readonly float Exit, Transition, PostHitSpeed;
            internal AttackCadence(float exit, float transition, float postHitSpeed = 1f)
            {
                Exit = exit;
                Transition = transition;
                PostHitSpeed = postHitSpeed;
            }
        }

        private static readonly AttackCadence DefaultCadence = new AttackCadence(1.0f, 0.25f, 1.0f);
        private static readonly FieldInfo currentAttackField = AccessTools.Field(typeof(Humanoid), "m_currentAttack");
        private static readonly Func<Humanoid, ItemDrop.ItemData> CurrentBlocker =
            (Func<Humanoid, ItemDrop.ItemData>)Delegate.CreateDelegate(typeof(Func<Humanoid, ItemDrop.ItemData>),
                AccessTools.Method(typeof(Humanoid), "GetCurrentBlocker"));
        private static readonly int StateIHash = Animator.StringToHash("statei");
        private static readonly int AttackTagHash = Animator.StringToHash("attack");
        private static readonly int MovementHash = Animator.StringToHash("Movement");
        private static readonly int NoneHash = Animator.StringToHash("None");
        private static readonly int UnarmedBlockHash = Animator.StringToHash("Unarmed Blocking");
        private static readonly int OneHandBlockHash = Animator.StringToHash("One handed Blocking");
        private static readonly int TwoHandBlockHash = Animator.StringToHash("Two handed blocking");
        private static readonly int BowBlockHash = Animator.StringToHash("Bow blocking");
        private static readonly int ShieldBlockHash = Animator.StringToHash("Shield blocking");
        private static readonly int AtgeirBlockHash = Animator.StringToHash("Atgeir Blocking");
        private static readonly int BattleaxeBlockHash = Animator.StringToHash("Battleaxe Blocking");
        private static readonly int CrossbowBlockHash = Animator.StringToHash("Crossbow Blocking");
        private static readonly int DualWieldBlockHash = Animator.StringToHash("Dual Wield Blocking");
        private static readonly int StaffBlockHash = Animator.StringToHash("Staff Blocking");

        // Exact Player_animator attack -> Movement / None exit times, fixed transition
        // durations, and post-hit AnimationEvent Speed() multipliers so block-cancelling
        // matches vanilla swing cadence without DPS exploits or over-penalties.
        private static readonly Dictionary<int, AttackCadence> AttackCadences = new Dictionary<int, AttackCadence>
        {
            { Animator.StringToHash("spear_poke"), new AttackCadence(1.30f, 0.30f) },
            { Animator.StringToHash("swing_pickaxe"), new AttackCadence(1.20f, 0.30f, 1.1f) },
            { Animator.StringToHash("swing_sledge"), new AttackCadence(1.10f, 0.50f) },
            { Animator.StringToHash("swing_axe 0"), new AttackCadence(1.00f, 0.25f, 0.8f) },
            { Animator.StringToHash("swing_axe 1"), new AttackCadence(0.99f, 0.20f, 0.8f) },
            { Animator.StringToHash("swing_axe 2"), new AttackCadence(1.00f, 0.20f, 0.4f) },
            { Animator.StringToHash("axe_secondary"), new AttackCadence(1.00f, 0.30f) },
            { Animator.StringToHash("knife slash 1"), new AttackCadence(1.00f, 0.20f, 0.5f) },
            { Animator.StringToHash("knife slash 2"), new AttackCadence(1.00f, 0.20f) },
            { Animator.StringToHash("knife slash 3"), new AttackCadence(1.00f, 0.20f) },
            { Animator.StringToHash("knife secondary"), new AttackCadence(1.00f, 0.20f, 0.5f) },
            { Animator.StringToHash("dual knives slash 1"), new AttackCadence(1.00f, 0.20f) },
            { Animator.StringToHash("dual knives slash 2"), new AttackCadence(1.00f, 0.20f) },
            { Animator.StringToHash("dual knives slash 3"), new AttackCadence(1.00f, 0.20f) },
            { Animator.StringToHash("dual knives secondary"), new AttackCadence(1.00f, 0.20f) },
            { Animator.StringToHash("sword_secondary"), new AttackCadence(1.00f, 0.20f, 0.2f) },
            { Animator.StringToHash("atgeir_attack 0"), new AttackCadence(1.00f, 0.20f) },
            { Animator.StringToHash("atgeir_attack 1"), new AttackCadence(1.00f, 0.20f) },
            { Animator.StringToHash("atgeir_attack 2"), new AttackCadence(1.00f, 0.30f, 0.2f) },
            { Animator.StringToHash("atgeir_secondary"), new AttackCadence(1.00f, 0.20f) },
            { Animator.StringToHash("battleaxe_attack 2"), new AttackCadence(1.00f, 0.30f, 0.4f) },
            { Animator.StringToHash("swing_greatsword 0"), new AttackCadence(1.00f, 0.30f) },
            { Animator.StringToHash("swing_greatsword 1"), new AttackCadence(1.00f, 0.40f) },
            { Animator.StringToHash("swing_greatsword 2"), new AttackCadence(1.00f, 0.20f) },
            { Animator.StringToHash("greatsword_secondary"), new AttackCadence(1.00f, 0.20f) },
            { Animator.StringToHash("crossbow fire"), new AttackCadence(1.00f, 0.20f) },
            { Animator.StringToHash("throw_bomb"), new AttackCadence(1.00f, 0.25f, 1.5f) },
            { Animator.StringToHash("staff_fireball 0"), new AttackCadence(1.00f, 0.10f) },
            { Animator.StringToHash("swing_sword 2"), new AttackCadence(0.921f, 0.195f) },
            { Animator.StringToHash("DualAxes_secondary"), new AttackCadence(0.92f, 0.15f) },
            { Animator.StringToHash("swing_sword 0"), new AttackCadence(0.90f, 0.20f) },
            { Animator.StringToHash("battleaxe_attack 0"), new AttackCadence(0.90f, 0.40f) },
            { Animator.StringToHash("battleaxe_powerattack"), new AttackCadence(0.90f, 0.20f) },
            { Animator.StringToHash("Unarmed punch 1"), new AttackCadence(0.90f, 0.30f) },
            { Animator.StringToHash("Unarmed punch 2"), new AttackCadence(0.90f, 0.30f, 2.0f) },
            { Animator.StringToHash("Unarmed kick"), new AttackCadence(0.90f, 0.20f) },
            { Animator.StringToHash("staff_summon"), new AttackCadence(0.90f, 0.15f) },
            { Animator.StringToHash("staff_thunder"), new AttackCadence(0.90f, 0.25f) },
            { Animator.StringToHash("staff_frostorb"), new AttackCadence(0.90f, 0.25f) },
            { Animator.StringToHash("staff_Ahri"), new AttackCadence(0.833f, 0.25f) },
            { Animator.StringToHash("Shovel secondary"), new AttackCadence(0.833f, 0.25f) },
            { Animator.StringToHash("bow fire"), new AttackCadence(0.80f, 0.20f) },
            { Animator.StringToHash("swing_sword 1"), new AttackCadence(0.80f, 0.20f) },
            { Animator.StringToHash("battleaxe_attack 1"), new AttackCadence(0.80f, 0.30f, 1.5f) },
            { Animator.StringToHash("mace_secondary"), new AttackCadence(0.80f, 0.20f) },
            { Animator.StringToHash("DualAxes 1"), new AttackCadence(0.80f, 0.40f) },
            { Animator.StringToHash("staff_fireball 1"), new AttackCadence(0.75f, 0.20f) },
            { Animator.StringToHash("DualAxes 0"), new AttackCadence(0.75f, 0.40f) },
            { Animator.StringToHash("DualAxes 2"), new AttackCadence(0.75f, 0.40f) },
            { Animator.StringToHash("DualAxes 3"), new AttackCadence(0.75f, 0.40f) },
            { Animator.StringToHash("staff_TrollSummon"), new AttackCadence(0.75f, 0.50f) },
            { Animator.StringToHash("Shovel 3"), new AttackCadence(0.75f, 0.25f) },
            { Animator.StringToHash("staff_charge_attack"), new AttackCadence(0.741f, 0.25f) },
            { Animator.StringToHash("Shovel 1"), new AttackCadence(0.70f, 0.25f) },
            { Animator.StringToHash("Shovel 2"), new AttackCadence(0.70f, 0.25f) },
            { Animator.StringToHash("Scything"), new AttackCadence(0.67f, 0.25f) }
        };

        private static Attack lastTriggered, lastCancelled, unfrozenAttack;
        private static HitData activeBlockHit;
        private static Character lastStaggerTarget;
        private static int lastStaggerFrame = -1;
        private static bool wasBlocking, cancelRequested, queuePendingClear;
        private static bool suppressPrimaryChain, suppressSecondaryChain, chainSuppressedReported;
        private static bool orphanedRecovery, blockCrossfaded;
        private static bool cancellingAttack, blockHitSucceeded, blockHitUnlocked, cancelRejectionReported;
        private static float pendingChainHitstop, pendingStopHitstop, unfrozenClipLength;
        private static double chainCooldownUntil, stopCooldownUntil, suppressTrailUntil;
        private static double lastCancelTime = double.NegativeInfinity;

        private struct StartState
        {
            internal bool Tracked, WasRecovery;
        }

        private struct ParryState
        {
            internal bool Local, Saved, PrevSucceeded, CanParry, SubTick, Extended, VanillaParry, AfterCancel;
            internal float Timer;
            internal int IncomingDmg, StateI;
            internal HitData PrevHit;
        }

        private static int Bit(bool flag, int mask)
        {
            return flag ? mask : 0;
        }

        private static bool IsAfterCancel(double now)
        {
            return now >= lastCancelTime && now - lastCancelTime <= 1.0d;
        }

        private static int RoundClamped(double value, int min, int max)
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value <= min) return min;
            return value >= max ? max : (int)Math.Round(value);
        }

        internal static bool Supported(Attack attack)
        {
            if (attack == null || attack.IsDone() || attack.m_loopingAttack) return false;
            switch (attack.m_attackType)
            {
                case Attack.AttackType.Horizontal:
                case Attack.AttackType.Vertical:
                case Attack.AttackType.Area:
                    return true;
                case Attack.AttackType.Projectile:
                    return attack.m_projectileBursts <= 1;
                default:
                    return false;
            }
        }

        internal static int BlockingStateHash(int statei)
        {
            switch (statei)
            {
                case 4:
                case 6:
                    return ShieldBlockHash;
                case 1:
                case 5:
                case 14:
                case 16:
                    return OneHandBlockHash;
                case 2:
                case 13:
                case 17:
                    return TwoHandBlockHash;
                case 3:
                    return BowBlockHash;
                case 7:
                    return AtgeirBlockHash;
                case 8:
                    return BattleaxeBlockHash;
                case 10:
                    return CrossbowBlockHash;
                case 11:
                case 15:
                    return DualWieldBlockHash;
                case 12:
                    return StaffBlockHash;
                default:
                    return UnarmedBlockHash;
            }
        }

        internal static AttackCadence GetCadence(int shortNameHash)
        {
            AttackCadence cadence;
            return AttackCadences.TryGetValue(shortNameHash, out cadence) ? cadence : DefaultCadence;
        }

        internal static bool CanCancelAttack(Humanoid actor, Attack current)
        {
            if (actor == null || actor.IsDrawingBow()) return false;
            if (current != null) return Supported(current);
            if (!orphanedRecovery) return false;
            if (actor.InAttack()) return true;
            orphanedRecovery = false;
            blockCrossfaded = false;
            return false;
        }

        private static bool IsLocalActive(Character actor)
        {
            return Plugin.ResponsiveBlock && actor == Player.m_localPlayer;
        }

        private static bool IsOwnedByLocal(ZNetView view)
        {
            return !view || !view.IsValid() || view.IsOwner();
        }

        private static bool IsPositiveFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value) && value > 0f;
        }

        private static bool ValidClipDuration(float seconds)
        {
            return seconds > 0.05f && seconds <= 5f;
        }

        private static int BlockGateFlags(Humanoid actor)
        {
            return Bit(actor.InDodge(), 1) | Bit(actor.InPlaceMode(), 2) | Bit(actor.IsEncumbered(), 4) |
                Bit(actor.InMinorAction(), 8) | Bit(actor.IsStaggering(), 16) | Bit(actor.IsSwimming(), 32) |
                Bit(actor.IsDead(), 64);
        }

        private static bool CanEnterBlock(Humanoid actor)
        {
            return BlockGateFlags(actor) == 0;
        }

        private static bool IsFishing(Animator animator)
        {
            return animator && animator.GetInteger(StateIHash) == FishingRodState;
        }

        // Prevent cancelled attacks (wind-up aborts or subsequent hits of a multi-hit
        // swing) from landing after the player cancelled into a block. Capture trigger
        // eligibility before Attack.ConsumeItem can unequip and null m_currentAttack.
        [HarmonyPrefix, HarmonyPatch(typeof(Attack), "OnAttackTrigger")]
        private static bool BlockCancelledHit(Attack __instance, Humanoid ___m_character, out bool __state)
        {
            __state = false;
            if (!IsLocalActive(___m_character)) return true;
            if (ReferenceEquals(__instance, lastCancelled)) return false;
            __state = !___m_character.IsStaggering() && Supported(__instance) &&
                (currentAttackField == null || ReferenceEquals(__instance, currentAttackField.GetValue(___m_character)));
            return true;
        }

        private static Attack CurrentAttack(Character actor, Attack fallback)
        {
            return currentAttackField != null ? currentAttackField.GetValue(actor) as Attack : fallback;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Attack), "OnAttackTrigger")]
        private static void RecordTrigger(Attack __instance, Humanoid ___m_character, bool __state)
        {
            if (!__state || !IsLocalActive(___m_character) ||
                ReferenceEquals(__instance, lastCancelled) || ___m_character.IsStaggering()) return;
            var current = CurrentAttack(___m_character, __instance);
            if (ReferenceEquals(__instance, current) && Supported(__instance))
            {
                orphanedRecovery = false;
                blockCrossfaded = false;
                lastTriggered = __instance;
                return;
            }
            if (current == null && __instance.m_consumeItem && ___m_character.InAttack())
            {
                orphanedRecovery = true;
                blockCrossfaded = false;
            }
        }

        // Suppress AnimationEvent TrailOn fired by an outgoing attack clip during the
        // crossfade into Blocking so MeleeWeaponTrail never gets stuck emitting.
        [HarmonyPrefix, HarmonyPatch(typeof(CharacterAnimEvent), "TrailOn")]
        private static bool SuppressCancelledTrail(Character ___m_character)
        {
            return !Plugin.ResponsiveBlock || ___m_character != Player.m_localPlayer ||
                Time.timeAsDouble >= suppressTrailUntil;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(CharacterAnimEvent), "Chain")]
        private static void DelayChainAfterUnfreeze(Character ___m_character)
        {
            if (___m_character == Player.m_localPlayer && pendingChainHitstop > 0f &&
                unfrozenAttack != null && unfrozenAttack.CanStartChainAttack())
            {
                chainCooldownUntil = Math.Max(chainCooldownUntil, Time.timeAsDouble + pendingChainHitstop);
                pendingChainHitstop = 0f;
            }
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Attack), "Stop")]
        private static void ClearOnStop(Attack __instance)
        {
            if (!cancellingAttack)
            {
                if (ReferenceEquals(__instance, unfrozenAttack))
                    ActivateStopCooldown();
                if (ReferenceEquals(__instance, lastCancelled)) lastCancelled = null;
            }
            if (ReferenceEquals(__instance, lastTriggered)) lastTriggered = null;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Player), "OnDestroy")]
        private static void ClearOnPlayerDestroy(Player __instance)
        {
            if (__instance == Player.m_localPlayer) ResetState();
        }

        [HarmonyPrefix, HarmonyPatch(typeof(ZNet), "StopAll")]
        private static void ClearOnSessionStop() { ResetState(); }

        private static void ClearPendingHitstop()
        {
            pendingChainHitstop = 0f;
            pendingStopHitstop = 0f;
            unfrozenClipLength = 0f;
            unfrozenAttack = null;
        }

        private static void ActivateStopCooldown()
        {
            if (pendingStopHitstop > 0f)
                stopCooldownUntil = Math.Max(stopCooldownUntil, Time.timeAsDouble + pendingStopHitstop);
            ClearPendingHitstop();
        }

        private static void ResetState()
        {
            lastTriggered = null;
            lastCancelled = null;
            lastStaggerTarget = null;
            lastStaggerFrame = -1;
            unfrozenAttack = null;
            activeBlockHit = null;
            wasBlocking = false;
            cancelRequested = false;
            suppressPrimaryChain = false;
            suppressSecondaryChain = false;
            queuePendingClear = false;
            chainSuppressedReported = false;
            orphanedRecovery = false;
            blockCrossfaded = false;
            cancellingAttack = false;
            blockHitSucceeded = false;
            blockHitUnlocked = false;
            cancelRejectionReported = false;
            pendingChainHitstop = 0f;
            pendingStopHitstop = 0f;
            unfrozenClipLength = 0f;
            chainCooldownUntil = 0d;
            stopCooldownUntil = 0d;
            suppressTrailUntil = 0d;
            lastCancelTime = double.NegativeInfinity;
        }

        // Track explicit block engagement on the rising edge of m_blocking so Toggle Block
        // and holding Block during a counter-attack do not auto-cancel subsequent attacks.
        [HarmonyPostfix, HarmonyPatch(typeof(Player), "SetControls")]
        private static void TrackBlockInput(Player __instance, bool ___m_blocking)
        {
            if (__instance != Player.m_localPlayer) return;
            bool blocking = Plugin.ResponsiveBlock && ___m_blocking;
            if (!blocking)
            {
                wasBlocking = false;
                cancelRequested = false;
                suppressPrimaryChain = false;
                suppressSecondaryChain = false;
                queuePendingClear = false;
                chainSuppressedReported = false;
                blockCrossfaded = false;
                blockHitUnlocked = false;
                cancelRejectionReported = false;
                return;
            }
            if (wasBlocking) return;
            wasBlocking = true;
            cancelRequested = true;
            suppressPrimaryChain = true;
            suppressSecondaryChain = true;
            queuePendingClear = true;
            chainSuppressedReported = false;
            blockHitUnlocked = false;
            cancelRejectionReported = false;
        }

        // Clear previously buffered attacks once when blocking engages so Toggle Block
        // and post-parry counter-attack buffering keep working normally.
        [HarmonyPrefix, HarmonyPatch(typeof(Player), "PlayerAttackInput")]
        private static void ClearQueuedOnBlock(Player __instance, bool ___m_blocking,
            ref float ___m_queuedAttackTimer, ref float ___m_queuedSecondAttackTimer)
        {
            if (!Plugin.ResponsiveBlock || __instance != Player.m_localPlayer || !___m_blocking || !queuePendingClear)
                return;
            queuePendingClear = false;
            if (___m_queuedAttackTimer > 0f || ___m_queuedSecondAttackTimer > 0f)
            {
                ___m_queuedAttackTimer = 0f;
                ___m_queuedSecondAttackTimer = 0f;
                Diagnostics.Count(DiagEvent.BlockQueueCleared);
            }
        }

        // Delay starting a fresh bow/charged draw while post-cancel cadence cooldown is active
        // (matching vanilla recoil wait without dropping arrows that were already drawn).
        [HarmonyPrefix, HarmonyPatch(typeof(Player), "UpdateAttackBowDraw")]
        private static bool DelayBowDrawDuringCooldown(Player __instance, float ___m_attackDrawTime)
        {
            return !Plugin.ResponsiveBlock || __instance != Player.m_localPlayer ||
                ___m_attackDrawTime != 0f || Time.timeAsDouble >= stopCooldownUntil;
        }

        private static void ClearChannelSuppression(bool secondary)
        {
            if (secondary) suppressSecondaryChain = false;
            else suppressPrimaryChain = false;
            queuePendingClear = false;
        }

        private static bool IsCooldownActive(Humanoid actor, Attack current)
        {
            bool inAttack = actor.InAttack();
            if (unfrozenAttack != null && (!inAttack || !ReferenceEquals(current, unfrozenAttack)))
                ActivateStopCooldown();
            return Time.timeAsDouble < (inAttack ? chainCooldownUntil : stopCooldownUntil);
        }

        private static int RemainingCooldownMs(Humanoid actor)
        {
            double until = actor.InAttack() ? chainCooldownUntil : stopCooldownUntil;
            return RoundClamped((until - Time.timeAsDouble) * 1000d, 0, 60000);
        }

        private static bool IsHeldChainSuppressed(bool blocking, bool secondary, bool freshPress)
        {
            if (!blocking || freshPress) return false;
            if (!(secondary ? suppressSecondaryChain : suppressPrimaryChain)) return false;
            if (!chainSuppressedReported)
            {
                chainSuppressedReported = true;
                Diagnostics.Count(DiagEvent.BlockQueueCleared);
            }
            return true;
        }

        private static int AnimatorStateI(Animator animator)
        {
            return animator ? animator.GetInteger(StateIHash) : 0;
        }

        private static bool RejectStartDuringCooldown(Humanoid actor, Attack current, Animator animator, bool freshPress)
        {
            if (!IsCooldownActive(actor, current)) return false;
            if (freshPress)
                Diagnostics.Event(DiagEvent.BlockCancelRejected, 6, 0,
                    AnimatorStateI(animator), RemainingCooldownMs(actor));
            return true;
        }

        private static StartState BuildStartState(Attack current)
        {
            return new StartState
            {
                Tracked = true,
                WasRecovery = current != null && ReferenceEquals(current, lastTriggered) && Supported(current)
            };
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Humanoid), "StartAttack")]
        private static bool SuppressHeldChainOnBlock(Humanoid __instance, bool __1,
            bool ___m_blocking, bool ___m_attack, bool ___m_secondaryAttack, Attack ___m_currentAttack,
            Animator ___m_animator, out StartState __state)
        {
            __state = default(StartState);
            if (!IsLocalActive(__instance)) return true;
            // Never reject a bow draw release (UpdateAttackBowDraw resets draw time regardless of result;
            // starting a fresh draw during cooldown is already gated in DelayBowDrawDuringCooldown).
            if (__instance.IsDrawingBow())
            {
                orphanedRecovery = false;
                blockCrossfaded = false;
                return true;
            }
            // Record an explicit fresh press on its own primary/secondary channel before
            // cooldown checks so a buffered MMB click never un-suppresses stale held LMB.
            bool freshPress = __1 ? ___m_secondaryAttack : ___m_attack;
            if (freshPress) ClearChannelSuppression(__1);
            if (RejectStartDuringCooldown(__instance, ___m_currentAttack, ___m_animator, freshPress)) return false;
            // Suppress stale held LMB/MMB both before and after CancelIntoBlock clears
            // m_currentAttack so holding attack+block stays blocking until a fresh click.
            if (IsHeldChainSuppressed(___m_blocking, __1, freshPress)) return false;
            __state = BuildStartState(___m_currentAttack);
            return true;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Humanoid), "StartAttack")]
        private static void OnAttackStarted(Humanoid __instance, bool __result, Attack ___m_currentAttack,
            StartState __state)
        {
            if (!__state.Tracked || __instance != Player.m_localPlayer) return;
            if (__result)
            {
                cancelRequested = false;
                suppressPrimaryChain = false;
                suppressSecondaryChain = false;
                queuePendingClear = false;
                chainSuppressedReported = false;
                orphanedRecovery = false;
                blockCrossfaded = false;
                blockHitUnlocked = false;
                cancelRejectionReported = false;
                suppressTrailUntil = 0d;
                // A successful combo chain already waited out chainCooldownUntil; do not
                // penalize the subsequent swing again from the previous attack's Stop().
                stopCooldownUntil = 0d;
                return;
            }
            // If a chain attempt failed (e.g. out of stamina/eitr/ammo) after StartAttack
            // stopped and nulled m_currentAttack, preserve recovery block until !InAttack().
            if (__state.WasRecovery && ___m_currentAttack == null && __instance.InAttack())
            {
                orphanedRecovery = true;
                blockCrossfaded = false;
            }
        }

        private static bool CanCancelBlockAttempt(Humanoid actor, bool blocking, Attack current,
            Animator animator, ZNetView view)
        {
            return IsLocalActive(actor) && blocking && cancelRequested && IsOwnedByLocal(view) &&
                CanCancelAttack(actor, current) && CanEnterBlock(actor) && !IsFishing(animator);
        }

        private static int RejectCancelReason(Humanoid actor, Attack current, Animator animator, ZNetView view,
            out int subflags)
        {
            subflags = 0;
            if (actor.IsDrawingBow()) return 2;
            if (current != null && !Supported(current)) return 1;
            if (current == null && (!orphanedRecovery || !actor.InAttack())) return 0;
            if (!IsOwnedByLocal(view)) return 5;
            subflags = BlockGateFlags(actor);
            if (subflags != 0) return 3;
            return IsFishing(animator) ? 4 : 0;
        }

        private static bool TryReportRejectedCancel(Humanoid actor, Attack current, Animator animator, ZNetView view)
        {
            if (current != null && current.IsDone()) current = null;
            int subflags;
            int reason = RejectCancelReason(actor, current, animator, view, out subflags);
            if (reason == 0) return false;
            if (!cancelRejectionReported)
            {
                cancelRejectionReported = true;
                Diagnostics.Event(DiagEvent.BlockCancelRejected, reason, subflags,
                    animator.GetInteger(StateIHash), RemainingCooldownMs(actor));
            }
            return true;
        }

        private static int ApplyCancelCooldown(Animator animator, bool afterHit, double now, out bool fallbackClipLen)
        {
            fallbackClipLen = false;
            if (blockHitUnlocked) return 0;
            float delay = afterHit
                ? RemainingAttackTime(animator, out fallbackClipLen) + pendingStopHitstop
                : WindupCancelCooldown;
            if (delay > 0f) stopCooldownUntil = Math.Max(stopCooldownUntil, now + delay);
            return RoundClamped(delay * 1000d, 0, 60000);
        }

        private static void AbortActiveAttack(Animator animator, ref Attack current)
        {
            if (current == null)
            {
                Diagnostics.Count(DiagEvent.BlockRecoveryCancel);
                return;
            }
            bool counted = ReferenceEquals(current, lastCancelled);
            lastCancelled = current;
            ResetAttackTriggers(animator, current);
            try
            {
                cancellingAttack = true;
                current.Stop();
            }
            finally { cancellingAttack = false; }
            current = null;
            if (!counted) Diagnostics.Count(DiagEvent.BlockRecoveryCancel);
        }

        private static bool TryLayerAttackNorm(Animator animator, int layer, out float norm)
        {
            var cur = animator.GetCurrentAnimatorStateInfo(layer);
            if (animator.IsInTransition(layer))
            {
                var next = animator.GetNextAnimatorStateInfo(layer);
                if (next.tagHash == AttackTagHash) { norm = next.normalizedTime; return true; }
            }
            if (cur.tagHash == AttackTagHash) { norm = cur.normalizedTime; return true; }
            norm = 0f;
            return false;
        }

        private static int AttackNormTimePermille(Animator animator)
        {
            float norm;
            if (!TryLayerAttackNorm(animator, 0, out norm) && animator.layerCount > 1)
                TryLayerAttackNorm(animator, 1, out norm);
            return RoundClamped(norm * 1000d, 0, 2000);
        }

        private static void ExecuteCancel(Humanoid actor, ref Attack current, ref Attack previous, Animator animator)
        {
            int kind = current == null ? 3 : (ReferenceEquals(current, lastTriggered) ? 2 : 1);
            bool afterHit = kind != 1;
            bool hadHitstop = pendingStopHitstop > 0f;
            int normPermille = AttackNormTimePermille(animator);
            int statei = animator.GetInteger(StateIHash);
            double now = Time.timeAsDouble;
            bool fallbackClipLen;
            int cooldownMs = ApplyCancelCooldown(animator, afterHit, now, out fallbackClipLen);
            ClearPendingHitstop();
            AbortActiveAttack(animator, ref current);
            // Reset combo memory so cancelling Hit 3 (or wind-up cancelling Hit 1/2)
            // cannot replay finishers or skip earlier combo swings.
            previous = null;
            blockCrossfaded = true;
            lastCancelTime = now;
            suppressTrailUntil = now + CancelFadeSeconds + TrailSuppressMargin;
            orphanedRecovery = actor.InAttack();
            bool fallbackMovement = CrossFadeToBlock(animator, statei);
            int flags = (statei & 255) | Bit(fallbackClipLen, 256) | Bit(fallbackMovement, 512) | Bit(hadHitstop, 1024);
            Diagnostics.Event(DiagEvent.BlockCancelDetail, kind, cooldownMs, flags, normPermille);
        }

        private static void ClearFinishedOrphan(Humanoid actor)
        {
            if (!orphanedRecovery || actor.InAttack()) return;
            orphanedRecovery = false;
            blockCrossfaded = false;
        }

        private static bool CancelReady(bool blocking, Attack current, Animator animator)
        {
            if (!animator || (current == null && blockCrossfaded)) return false;
            return Plugin.ResponsiveBlock && blocking && cancelRequested;
        }

        // Player_animator attack states have no transitions to Blocking and wait for
        // full exit time before returning to Movement. Immediately abort the active
        // attack and CrossFade Layer 0 straight into the matching Blocking pose so
        // blocking, parry timing, movement and visuals engage without forced delay.
        [HarmonyPrefix, HarmonyPatch(typeof(Humanoid), "UpdateBlock")]
        private static void CancelIntoBlock(Humanoid __instance, bool ___m_blocking,
            ref Attack ___m_currentAttack, ref Attack ___m_previousAttack,
            Animator ___m_animator, ZNetView ___m_nview)
        {
            if (__instance != Player.m_localPlayer) return;
            ClearFinishedOrphan(__instance);
            if (!CancelReady(___m_blocking, ___m_currentAttack, ___m_animator)) return;
            if (TryReportRejectedCancel(__instance, ___m_currentAttack, ___m_animator, ___m_nview)) return;
            if (!CanCancelAttack(__instance, ___m_currentAttack)) return;

            ExecuteCancel(__instance, ref ___m_currentAttack, ref ___m_previousAttack, ___m_animator);
        }

        private static float RemainingAttackTime(Animator animator, out bool fallbackClipLen)
        {
            fallbackClipLen = false;
            float rem = LayerRemaining(animator, 0, ref fallbackClipLen);
            if (animator.layerCount > 1) rem = Mathf.Max(rem, LayerRemaining(animator, 1, ref fallbackClipLen));
            return rem;
        }

        private static float UnscaledClipLength(AnimatorStateInfo info, float animSpeed, ref bool fallbackClipLen)
        {
            float len = info.length;
            if (IsPositiveFinite(len))
            {
                if (IsPositiveFinite(animSpeed))
                {
                    float unscaled = len * animSpeed;
                    if (ValidClipDuration(unscaled)) return unscaled;
                }
                if (ValidClipDuration(len)) return len;
            }
            if (ValidClipDuration(unfrozenClipLength)) return unfrozenClipLength;
            fallbackClipLen = true;
            return 0.5f;
        }

        private static float LayerRemaining(Animator animator, int layer, ref bool fallbackClipLen)
        {
            var cur = animator.GetCurrentAnimatorStateInfo(layer);
            if (animator.IsInTransition(layer))
            {
                var next = animator.GetNextAnimatorStateInfo(layer);
                if (next.tagHash == AttackTagHash)
                {
                    var nc = GetCadence(next.shortNameHash);
                    float nlen = UnscaledClipLength(next, animator.speed, ref fallbackClipLen);
                    return Mathf.Clamp((nlen * Mathf.Max(0f, nc.Exit - next.normalizedTime) + nc.Transition) / nc.PostHitSpeed,
                        0f, MaxRecoveryCooldown);
                }
                if (cur.tagHash == AttackTagHash)
                {
                    var cc = GetCadence(cur.shortNameHash);
                    float left = Mathf.Clamp01(1f - animator.GetAnimatorTransitionInfo(layer).normalizedTime);
                    return Mathf.Clamp((cc.Transition * left) / cc.PostHitSpeed, 0f, MaxRecoveryCooldown);
                }
                return 0f;
            }
            if (cur.tagHash != AttackTagHash) return 0f;
            var cadence = GetCadence(cur.shortNameHash);
            float len = UnscaledClipLength(cur, animator.speed, ref fallbackClipLen);
            return Mathf.Clamp((len * Mathf.Max(0f, cadence.Exit - cur.normalizedTime) + cadence.Transition) / cadence.PostHitSpeed,
                0f, MaxRecoveryCooldown);
        }

        private static bool IsLayerAttacking(Animator animator, int layer)
        {
            var info = animator.IsInTransition(layer)
                ? animator.GetNextAnimatorStateInfo(layer)
                : animator.GetCurrentAnimatorStateInfo(layer);
            return info.tagHash == AttackTagHash;
        }

        private static bool CrossFadeToBlock(Animator animator, int statei)
        {
            int target = BlockingStateHash(statei);
            bool fallback = !animator.HasState(0, target);
            if (fallback) target = MovementHash;
            if (animator.HasState(0, target))
                animator.CrossFadeInFixedTime(target, CancelFadeSeconds, 0);
            if (animator.layerCount > 1 && IsLayerAttacking(animator, 1) && animator.HasState(1, NoneHash))
                animator.CrossFadeInFixedTime(NoneHash, CancelFadeSeconds, 1);
            return fallback;
        }

        private static void ResetAttackTriggers(Animator animator, Attack attack)
        {
            if (string.IsNullOrEmpty(attack.m_attackAnimation)) return;
            int count = attack.m_attackChainLevels > 1 ? attack.m_attackChainLevels
                : (attack.m_attackRandomAnimations >= 2 ? attack.m_attackRandomAnimations : 0);
            if (count > 0)
            {
                for (int i = 0; i < count; i++)
                    animator.ResetTrigger(attack.m_attackAnimation + i);
                return;
            }
            animator.ResetTrigger(attack.m_attackAnimation);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Humanoid), "IsBlocking")]
        private static void AllowRecoveryBlock(Humanoid __instance, ref bool __result,
            bool ___m_blocking, Attack ___m_currentAttack, Animator ___m_animator, ZNetView ___m_nview)
        {
            if (__result || !CanCancelBlockAttempt(__instance, ___m_blocking, ___m_currentAttack, ___m_animator, ___m_nview))
                return;
            __result = true;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Humanoid), "GetAttackSpeedFactorRotation")]
        private static void FullTurnOnBlock(Humanoid __instance, ref float __result,
            bool ___m_blocking, Attack ___m_currentAttack, Animator ___m_animator)
        {
            if (!IsLocalActive(__instance) || !___m_blocking || !cancelRequested || IsFishing(___m_animator)) return;
            if (CanCancelAttack(__instance, ___m_currentAttack) && __instance.IsBlocking()) __result = 1f;
        }

        private static float CaptureLayerClipLength(Animator animator, int layer, float pauseSpeed)
        {
            var info = animator.IsInTransition(layer)
                ? animator.GetNextAnimatorStateInfo(layer)
                : animator.GetCurrentAnimatorStateInfo(layer);
            if (info.tagHash != AttackTagHash || !IsPositiveFinite(info.length)) return 0f;
            float speed = info.length > 5f ? animator.speed : (pauseSpeed > 0.05f ? pauseSpeed : 1f);
            float unscaled = info.length * speed;
            return ValidClipDuration(unscaled) ? unscaled : 0f;
        }

        private static float CaptureAttackClipLength(Animator animator, float pauseSpeed)
        {
            float captured = CaptureLayerClipLength(animator, 0, pauseSpeed);
            if (captured > 0f || animator.layerCount <= 1) return captured;
            return CaptureLayerClipLength(animator, 1, pauseSpeed);
        }

        private static void DeferHitstop(Character actor, Animator animator, float pauseTimer, float pauseSpeed)
        {
            var current = currentAttackField != null ? currentAttackField.GetValue(actor) as Attack : null;
            if (current == null || current.IsDone()) return;
            float captured = CaptureAttackClipLength(animator, pauseSpeed);
            if (captured > 0f) unfrozenClipLength = captured;
            unfrozenAttack = current;
            pendingChainHitstop += pauseTimer;
            pendingStopHitstop += pauseTimer;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(CharacterAnimEvent), "UpdateFreezeFrame")]
        private static void UnfreezeOnBlock(Character ___m_character, Animator ___m_animator,
            ref float ___m_pauseTimer, float ___m_pauseSpeed)
        {
            if (!IsLocalActive(___m_character) || ___m_pauseTimer <= 0f ||
                !___m_animator || !___m_character.IsBlocking()) return;
            // Defer the skipped hitstop until the chain window / stop / cancel cooldown
            // so blocking is instant while next-swing cadence matches vanilla.
            DeferHitstop(___m_character, ___m_animator, ___m_pauseTimer, ___m_pauseSpeed);
            ___m_pauseTimer = 0f;
            ___m_animator.speed = ___m_pauseSpeed > 0.01f ? ___m_pauseSpeed : 1f;
            Diagnostics.Count(DiagEvent.BlockUnfreeze);
        }

        private static void MarkSubTickCancel(Humanoid actor)
        {
            if (!Plugin.ResponsiveBlock || !cancelRequested) return;
            var current = CurrentAttack(actor, null);
            if (current != null && Supported(current) && !ReferenceEquals(current, lastCancelled))
            {
                lastCancelled = current;
                lastCancelTime = Time.timeAsDouble;
                Diagnostics.Count(DiagEvent.BlockRecoveryCancel);
            }
        }

        private static bool IsSubTickParry(Humanoid actor, float origTimer, float window)
        {
            return (Plugin.ResponsiveBlock || window > VanillaParryWindow) &&
                origTimer == -1f && actor.IsBlocking();
        }

        private static bool IsExtendedParry(float origTimer, float window)
        {
            return window > VanillaParryWindow && origTimer >= VanillaParryWindow && origTimer < window;
        }

        private static bool CanBlockerParry(Humanoid actor)
        {
            var blocker = CurrentBlocker(actor);
            return blocker != null && blocker.m_shared != null && blocker.m_shared.m_timedBlockBonus > 1f;
        }

        private static ParryState CreateParryState(Humanoid actor, HitData hit, Animator animator,
            float origTimer, HitData prevHit, bool prevSucceeded)
        {
            float window = Plugin.ParryWindow;
            bool canParry = CanBlockerParry(actor);
            bool subTick = IsSubTickParry(actor, origTimer, window);
            bool extended = IsExtendedParry(origTimer, window);
            bool vanillaParry = origTimer >= 0f && origTimer < VanillaParryWindow;
            if (subTick) MarkSubTickCancel(actor);
            return new ParryState
            {
                Local = true,
                Saved = canParry && (subTick || extended),
                Timer = origTimer,
                PrevHit = prevHit,
                PrevSucceeded = prevSucceeded,
                CanParry = canParry,
                SubTick = subTick,
                Extended = extended,
                VanillaParry = vanillaParry,
                AfterCancel = IsAfterCancel(Time.timeAsDouble),
                IncomingDmg = hit != null ? RoundClamped(hit.GetTotalDamage(), 0, int.MaxValue) : 0,
                StateI = AnimatorStateI(animator)
            };
        }

        // Extend the timed parry window to Plugin.ParryWindow (vanilla 0.25s) and
        // allow frame-perfect sub-tick blocks (m_blockTimer == -1 before UpdateBlock ticks)
        // without altering how UpdateBlock tracks real elapsed block duration.
        [HarmonyPrefix, HarmonyPatch(typeof(Humanoid), "BlockAttack")]
        private static void WidenParryWindow(Humanoid __instance, HitData __0, Animator ___m_animator,
            ref float ___m_blockTimer, out ParryState __state)
        {
            __state = default(ParryState);
            if (__instance != Player.m_localPlayer) return;
            var prevHit = activeBlockHit;
            var prevSucceeded = blockHitSucceeded;
            activeBlockHit = __0;
            blockHitSucceeded = false;
            __state = CreateParryState(__instance, __0, ___m_animator, ___m_blockTimer, prevHit, prevSucceeded);
            if (__state.Saved) ___m_blockTimer = 0f;
        }

        // Humanoid.BlockAttack invokes HitData.BlockDamage if and only if the block
        // actually succeeded (HaveStamina(0f) && !staggered), distinguishing genuine
        // blocks/parries from guard-breaks and out-of-stamina failures.
        [HarmonyPostfix, HarmonyPatch(typeof(HitData), "BlockDamage")]
        private static void RecordBlockedDamage(HitData __instance)
        {
            if (activeBlockHit != null && ReferenceEquals(__instance, activeBlockHit))
                blockHitSucceeded = true;
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(Humanoid), "BlockAttack")]
        private static void RestoreBlockTimer(ref float ___m_blockTimer, ParryState __state)
        {
            if (__state.Saved) ___m_blockTimer = __state.Timer;
            if (__state.Local)
            {
                activeBlockHit = __state.PrevHit;
                blockHitSucceeded = __state.PrevSucceeded;
            }
        }

        private static int ClassifyBlockOutcome(bool result, bool succeeded, ParryState state)
        {
            if (!result) return 6;
            if (!succeeded) return 5;
            if (!state.CanParry) return 1;
            if (state.SubTick) return 4;
            if (state.Extended) return 3;
            return state.VanillaParry ? 2 : 1;
        }

        // Blocking or parrying a real incoming hit immediately unlocks counter-attacks
        // while swinging at air + cancelling into block keeps vanilla swing cadence.
        [HarmonyPostfix, HarmonyPatch(typeof(Humanoid), "BlockAttack")]
        private static void UnlockCounterOnBlock(Humanoid __instance, bool __result, ParryState __state)
        {
            if (!__state.Local) return;
            bool unlock = __result && blockHitSucceeded && Plugin.ResponsiveBlock;
            if (unlock)
            {
                stopCooldownUntil = 0d;
                chainCooldownUntil = 0d;
                blockHitUnlocked = true;
            }
            int outcome = ClassifyBlockOutcome(__result, blockHitSucceeded, __state);
            int timerMs = __state.SubTick ? -1 : RoundClamped(__state.Timer * 1000d, 0, 60000);
            int flags = (__state.StateI & 255) | Bit(__state.AfterCancel, 256) | Bit(unlock, 512);
            Diagnostics.Event(DiagEvent.BlockOutcome, outcome, timerMs, __state.IncomingDmg, flags);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Character), "Stagger")]
        private static void CheckWasStaggering(Character __instance, out bool __state)
        {
            __state = __instance != null && __instance.IsStaggering();
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Character), "Stagger")]
        private static void RecordStagger(Character __instance, bool __state)
        {
            if (__state || (ReferenceEquals(__instance, lastStaggerTarget) && lastStaggerFrame == Time.frameCount)) return;
            var player = Player.m_localPlayer;
            if (!player) return;
            int actor = __instance == player ? 1 : (activeBlockHit != null ? 2 : 0);
            if (actor == 0) return;
            lastStaggerTarget = __instance;
            lastStaggerFrame = Time.frameCount;
            int flags = Bit(wasBlocking || player.IsBlocking(), 1) |
                Bit(player.InAttack(), 2) | Bit(IsAfterCancel(Time.timeAsDouble), 4);
            int hpPct = RoundClamped(__instance.GetHealthPercentage() * 100d, 0, 100);
            int staminaPct = RoundClamped(player.GetStaminaPercentage() * 100d, 0, 100);
            Diagnostics.Event(DiagEvent.CombatStagger, actor, flags, hpPct, staminaPct);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Player), "OnDeath")]
        private static void RecordPlayerDeath(Player __instance, HitData ___m_lastHit, bool ___m_blocking)
        {
            if (__instance != Player.m_localPlayer) return;
            int hitType = ___m_lastHit != null ? (int)___m_lastHit.m_hitType : 0;
            int dmg = ___m_lastHit != null ? RoundClamped(___m_lastHit.GetTotalDamage(), 0, int.MaxValue) : 0;
            int flags = Bit(___m_blocking, 1) | Bit(__instance.InAttack(), 2) |
                Bit(__instance.IsStaggering(), 4) | Bit(FirstPerson.Active, 8) |
                Bit(BuildCamera.Active, 16) | Bit(__instance.IsSwimming(), 32) |
                Bit(IsAfterCancel(Time.timeAsDouble), 64);
            Diagnostics.Event(DiagEvent.PlayerDeath, hitType, dmg, flags, (int)__instance.GetCurrentBiome());
        }
    }
}
