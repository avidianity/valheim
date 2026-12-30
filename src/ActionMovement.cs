using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    [HarmonyPatch]
    internal static class ActionMovement
    {
        // Player_animator layer 1. These are state hashes, not trigger or clip names.
        private const int UpperBody = 1;
        private const int MinorAction = -844742277;
        private const int Interact = -662453572;
        private const int Eat = -1697431782;
        private const int EquipHip = -907140060;
        private const int EquipHead = -19621299;
        private const int EquipLoop = 941043792;

        private static bool Allowed(AnimatorStateInfo state)
        {
            int id = state.shortNameHash;
            return state.tagHash == MinorAction &&
                (id == Interact || id == Eat || id == EquipHip || id == EquipHead || id == EquipLoop);
        }

        private static bool EverydayAction(Animator animator)
        {
            var current = animator.GetCurrentAnimatorStateInfo(UpperBody);
            if (!animator.IsInTransition(UpperBody)) return Allowed(current);

            // Permit a blend with idle. Keep restrictions through a reload or unknown action.
            var next = animator.GetNextAnimatorStateInfo(UpperBody);
            if (current.tagHash == 0) return Allowed(next);
            return Allowed(current) && (next.tagHash == 0 || Allowed(next));
        }

        // Only suppress the walk-speed cap. InMinorAction still gates other actions.
        [HarmonyPostfix, HarmonyPatch(typeof(Player), "InMinorActionSlowdown")]
        private static void MaintainSpeed(Player __instance, Animator ___m_animator, ref bool __result)
        {
            if (!__result || !Plugin.RemoveActionSlowdown || __instance != Player.m_localPlayer ||
                !___m_animator || __instance.IsSwimming() || __instance.InAttack() ||
                __instance.IsBlocking() || __instance.IsDrawingBow()) return;

            if (!EverydayAction(___m_animator)) return;
            __result = false;
            Diagnostics.Count(DiagEvent.ActionSpeedMaintained);
        }
    }
}
