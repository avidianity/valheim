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
        private static bool wasBlocking, cancelRequested, queuePendingClear;
        private static bool suppressPrimaryChain, suppressSecondaryChain, chainSuppressedReported;
        private static bool orphanedRecovery, blockCrossfaded;
        private static bool cancellingAttack, blockHitSucceeded, blockHitUnlocked;
        private static float pendingChainHitstop, pendingStopHitstop, unfrozenClipLength;
        private static double chainCooldownUntil, stopCooldownUntil, suppressTrailUntil;

        private struct StartState
        {
            internal bool Tracked, WasRecovery;
        }

        private struct ParryState
        {
            internal bool Local, Saved, PrevSucceeded;
            internal float Timer;
            internal HitData PrevHit;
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

        private static bool CanEnterBlock(Humanoid actor)
        {
            return !actor.InDodge() && !actor.InPlaceMode() && !actor.IsEncumbered() &&
                !actor.InMinorAction() && !actor.IsStaggering() && !actor.IsDead() && !actor.IsSwimming();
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
            pendingChainHitstop = 0f;
            pendingStopHitstop = 0f;
            unfrozenClipLength = 0f;
            chainCooldownUntil = 0d;
            stopCooldownUntil = 0d;
            suppressTrailUntil = 0d;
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

        [HarmonyPrefix, HarmonyPatch(typeof(Humanoid), "StartAttack")]
        private static bool SuppressHeldChainOnBlock(Humanoid __instance, bool __1,
            bool ___m_blocking, bool ___m_attack, bool ___m_secondaryAttack, Attack ___m_currentAttack,
            out StartState __state)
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
            if (IsCooldownActive(__instance, ___m_currentAttack)) return false;
            // Suppress stale held LMB/MMB both before and after CancelIntoBlock clears
            // m_currentAttack so holding attack+block stays blocking until a fresh click.
            if (IsHeldChainSuppressed(___m_blocking, __1, freshPress)) return false;
            __state = new StartState
            {
                Tracked = true,
                WasRecovery = ___m_currentAttack != null && ReferenceEquals(___m_currentAttack, lastTriggered) &&
                    Supported(___m_currentAttack)
            };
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

        private static void ApplyCancelCooldown(Animator animator, bool afterHit, double now)
        {
            if (blockHitUnlocked) return;
            float delay = afterHit ? RemainingAttackTime(animator) + pendingStopHitstop : WindupCancelCooldown;
            if (delay > 0f) stopCooldownUntil = Math.Max(stopCooldownUntil, now + delay);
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
            if (orphanedRecovery && !__instance.InAttack())
            {
                orphanedRecovery = false;
                blockCrossfaded = false;
            }
            if (!___m_animator || (___m_currentAttack == null && blockCrossfaded)) return;
            if (!CanCancelBlockAttempt(__instance, ___m_blocking, ___m_currentAttack, ___m_animator, ___m_nview)) return;

            bool afterHit = ___m_currentAttack != null
                ? ReferenceEquals(___m_currentAttack, lastTriggered) : orphanedRecovery;
            double now = Time.timeAsDouble;
            ApplyCancelCooldown(___m_animator, afterHit, now);
            ClearPendingHitstop();
            AbortActiveAttack(___m_animator, ref ___m_currentAttack);
            // Reset combo memory so cancelling Hit 3 (or wind-up cancelling Hit 1/2)
            // cannot replay finishers or skip earlier combo swings.
            ___m_previousAttack = null;
            blockCrossfaded = true;
            suppressTrailUntil = now + CancelFadeSeconds + TrailSuppressMargin;
            orphanedRecovery = __instance.InAttack();
            CrossFadeToBlock(___m_animator, ___m_animator.GetInteger(StateIHash));
        }

        private static float RemainingAttackTime(Animator animator)
        {
            float rem = LayerRemaining(animator, 0);
            if (animator.layerCount > 1) rem = Mathf.Max(rem, LayerRemaining(animator, 1));
            return rem;
        }

        private static float UnscaledClipLength(AnimatorStateInfo info, float animSpeed)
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
            return ValidClipDuration(unfrozenClipLength) ? unfrozenClipLength : 0.5f;
        }

        private static float LayerRemaining(Animator animator, int layer)
        {
            var cur = animator.GetCurrentAnimatorStateInfo(layer);
            if (animator.IsInTransition(layer))
            {
                var next = animator.GetNextAnimatorStateInfo(layer);
                if (next.tagHash == AttackTagHash)
                {
                    var nc = GetCadence(next.shortNameHash);
                    float nlen = UnscaledClipLength(next, animator.speed);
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
            float len = UnscaledClipLength(cur, animator.speed);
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

        private static void CrossFadeToBlock(Animator animator, int statei)
        {
            int target = BlockingStateHash(statei);
            if (!animator.HasState(0, target)) target = MovementHash;
            if (animator.HasState(0, target))
                animator.CrossFadeInFixedTime(target, CancelFadeSeconds, 0);
            if (animator.layerCount > 1 && IsLayerAttacking(animator, 1) && animator.HasState(1, NoneHash))
                animator.CrossFadeInFixedTime(NoneHash, CancelFadeSeconds, 1);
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
                Diagnostics.Count(DiagEvent.BlockRecoveryCancel);
            }
        }

        // Extend the timed parry window to Plugin.ParryWindow (vanilla 0.25s) and
        // allow frame-perfect sub-tick blocks (m_blockTimer == -1 before UpdateBlock ticks)
        // without altering how UpdateBlock tracks real elapsed block duration.
        [HarmonyPrefix, HarmonyPatch(typeof(Humanoid), "BlockAttack")]
        private static void WidenParryWindow(Humanoid __instance, HitData __0,
            ref float ___m_blockTimer, out ParryState __state)
        {
            __state = default(ParryState);
            if (__instance != Player.m_localPlayer) return;
            var prevHit = activeBlockHit;
            var prevSucceeded = blockHitSucceeded;
            activeBlockHit = __0;
            blockHitSucceeded = false;
            float window = Plugin.ParryWindow;
            bool subTick = (Plugin.ResponsiveBlock || window > VanillaParryWindow) &&
                ___m_blockTimer == -1f && __instance.IsBlocking();
            bool extended = window > VanillaParryWindow &&
                ___m_blockTimer >= VanillaParryWindow && ___m_blockTimer < window;
            if (subTick) MarkSubTickCancel(__instance);
            if (!subTick && !extended)
            {
                __state = new ParryState { Local = true, PrevHit = prevHit, PrevSucceeded = prevSucceeded };
                return;
            }
            __state = new ParryState { Local = true, Saved = true, Timer = ___m_blockTimer, PrevHit = prevHit, PrevSucceeded = prevSucceeded };
            ___m_blockTimer = 0f;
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

        // Blocking or parrying a real incoming hit immediately unlocks counter-attacks
        // while swinging at air + cancelling into block keeps vanilla swing cadence.
        [HarmonyPostfix, HarmonyPatch(typeof(Humanoid), "BlockAttack")]
        private static void UnlockCounterOnBlock(Humanoid __instance, bool __result)
        {
            if (__result && blockHitSucceeded && Plugin.ResponsiveBlock && __instance == Player.m_localPlayer)
            {
                stopCooldownUntil = 0d;
                chainCooldownUntil = 0d;
                blockHitUnlocked = true;
            }
        }
    }
}
