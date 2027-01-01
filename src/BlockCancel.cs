using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    [HarmonyPatch]
    internal static class BlockCancel
    {
        private static Attack lastTriggered;

        internal static bool Supported(Attack attack)
        {
            if (attack == null || attack.IsDone()) return false;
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

        internal static bool CanCancelRecovery(Humanoid actor, Attack current)
        {
            return actor != null && current != null && ReferenceEquals(current, lastTriggered) &&
                !actor.IsDrawingBow() && Supported(current);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Attack), "OnAttackTrigger")]
        private static void RecordTrigger(Attack __instance, Humanoid ___m_character)
        {
            if (!Plugin.ResponsiveBlock || ___m_character != Player.m_localPlayer) return;
            if (___m_character.IsStaggering() || !Supported(__instance)) return;
            lastTriggered = __instance;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Attack), "Stop")]
        private static void ClearOnStop(Attack __instance)
        {
            if (ReferenceEquals(__instance, lastTriggered)) lastTriggered = null;
        }

        // Clear previously buffered attacks when blocking, while still allowing
        // a fresh attack click to counter-attack out of a block or parry.
        [HarmonyPrefix, HarmonyPatch(typeof(Player), "PlayerAttackInput")]
        private static void ClearQueuedOnBlock(Player __instance, bool ___m_blocking,
            ref float ___m_queuedAttackTimer, ref float ___m_queuedSecondAttackTimer)
        {
            if (!Plugin.ResponsiveBlock || __instance != Player.m_localPlayer || !___m_blocking) return;
            ___m_queuedAttackTimer = 0f;
            ___m_queuedSecondAttackTimer = 0f;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Humanoid), "StartAttack")]
        private static bool SuppressHeldChainOnBlock(Humanoid __instance, bool ___m_blocking,
            bool ___m_attack, bool ___m_secondaryAttack)
        {
            if (!Plugin.ResponsiveBlock || __instance != Player.m_localPlayer || !___m_blocking) return true;
            // Allow an explicit fresh attack press; only block stale hold-chaining while recovery-blocking.
            return ___m_attack || ___m_secondaryAttack || !__instance.InAttack();
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Humanoid), "IsBlocking")]
        private static void AllowRecoveryBlock(Humanoid __instance, ref bool __result,
            bool ___m_blocking, Attack ___m_currentAttack, ZNetView ___m_nview)
        {
            if (__result || !Plugin.ResponsiveBlock || __instance != Player.m_localPlayer || !___m_blocking) return;
            if (___m_nview && ___m_nview.IsValid() && !___m_nview.IsOwner()) return;
            if (!CanCancelRecovery(__instance, ___m_currentAttack)) return;
            if (__instance.InDodge() || __instance.InPlaceMode() || __instance.IsEncumbered() ||
                __instance.InMinorAction() || __instance.IsStaggering()) return;
            __result = true;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Humanoid), "GetAttackSpeedFactorRotation")]
        private static void FullTurnOnBlock(Humanoid __instance, ref float __result,
            bool ___m_blocking, Attack ___m_currentAttack)
        {
            if (!Plugin.ResponsiveBlock || __instance != Player.m_localPlayer || !___m_blocking) return;
            if (CanCancelRecovery(__instance, ___m_currentAttack)) __result = 1f;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(CharacterAnimEvent), "UpdateFreezeFrame")]
        private static void UnfreezeOnBlock(Character ___m_character, Animator ___m_animator,
            ref float ___m_pauseTimer, float ___m_pauseSpeed)
        {
            if (!Plugin.ResponsiveBlock || ___m_character != Player.m_localPlayer ||
                ___m_pauseTimer <= 0f || !___m_animator || !___m_character.IsBlocking()) return;
            ___m_pauseTimer = 0f;
            ___m_animator.speed = ___m_pauseSpeed > 0.01f ? ___m_pauseSpeed : 1f;
        }
    }
}
