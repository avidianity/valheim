using System;
using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    [HarmonyPatch]
    internal static class MeleeAim
    {
        private static readonly RaycastHit[] hits = new RaycastHit[24];

        internal static bool Supported(Attack.AttackType type, Skills.SkillType skill, bool mining, bool harvest)
        {
            if (mining || harvest || (type != Attack.AttackType.Horizontal && type != Attack.AttackType.Vertical))
                return false;
            switch (skill)
            {
                case Skills.SkillType.Swords:
                case Skills.SkillType.Knives:
                case Skills.SkillType.Clubs:
                case Skills.SkillType.Polearms:
                case Skills.SkillType.Spears:
                case Skills.SkillType.Axes:
                case Skills.SkillType.Unarmed:
                    return true;
                default: return false;
            }
        }

        private const float MaxVertical = 0.9659258f; // sin(75 degrees)

        // Preserve the swing's horizontal bearing and unit length in both directions.
        internal static Vector3 Tilt(Vector3 original, float vertical)
        {
            float horizontal = original.x * original.x + original.z * original.z;
            if (!(horizontal > 0.0001f) || float.IsNaN(vertical) || float.IsInfinity(vertical)) return original;
            float y = Math.Max(-MaxVertical, Math.Min(MaxVertical, vertical));
            float scale = (float)Math.Sqrt((1f - y * y) / horizontal);
            return new Vector3(original.x * scale, y, original.z * scale);
        }

        // RaycastNonAlloc returns unordered hits. Only a valid point in
        // front of the swing can replace the current nearest candidate.
        internal static void Consider(Vector3 delta, Vector3 forward, float reach, float distance,
            ref float nearest, ref float pitch)
        {
            if (!(distance >= 0f && distance < nearest)) return;
            float distanceSquared = delta.sqrMagnitude;
            if (!(distanceSquared > 0.04f && distanceSquared <= reach * reach && Vector3.Dot(delta, forward) > 0f)) return;
            nearest = distance;
            pitch = delta.y / (float)Math.Sqrt(distanceSquared);
        }

        // A third-person camera can look down at a target above the weapon.
        // Measure the pitch from Valheim's actual swing origin in that case.
        private static float Pitch(Player player, Vector3 start, float reach, int mask)
        {
            var camera = Utils.GetMainCamera();
            if (!camera) return Fallback(player, 3);
            var view = camera.transform;
            var facing = player.transform;
            float limit = Vector3.Distance(view.position, start) + reach;
            int count = Physics.RaycastNonAlloc(view.position, view.forward, hits, limit, mask, QueryTriggerInteraction.Ignore);
            if (count == hits.Length) return Fallback(player, 2);
            float pitch = player.GetLookDir().y;
            var forward = facing.forward;
            float nearest = float.PositiveInfinity;
            for (int i = 0; i < count; ++i)
            {
                var hit = hits[i];
                if (hit.distance >= nearest) continue;
                var collider = hit.collider;
                if (!collider || collider.transform.IsChildOf(facing)) continue;
                Consider(hit.point - start, forward, reach, hit.distance, ref nearest, ref pitch);
            }
            return pitch;
        }

        private static float Fallback(Player player, int reason)
        {
            Diagnostics.Count(DiagEvent.MeleeFallback);
            Diagnostics.Tally(DiagEvent.MeleeAimSummary, reason);
            return player.GetLookDir().y;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Attack), "GetMeleeAttackDir")]
        private static void Aim(Attack __instance, Transform __0, ref Vector3 __1, Humanoid ___m_character,
            ItemDrop.ItemData ___m_weapon, int ___m_attackMaskTerrain)
        {
            if (!Plugin.VerticalMelee || !__0 || ___m_weapon == null || ___m_character != Player.m_localPlayer) return;
            var player = Player.m_localPlayer;
            if (!Plugin.CanUseCamera(player) || BuildCamera.Active) return;
            if (__instance.m_attackAngle >= 360f || !Supported(__instance.m_attackType, ___m_weapon.m_shared.m_skillType,
                __instance.m_pickaxeSpecial, __instance.m_harvest)) return;
            long timer = Diagnostics.StartTimer();
            Diagnostics.Tally(DiagEvent.MeleeAimSummary, 0);
            var start = __0.position + Vector3.up * __instance.m_attackHeight +
                player.transform.right * __instance.m_attackOffset;
            float before = __1.y;
            float pitch = Pitch(player, start, __instance.m_attackRange, ___m_attackMaskTerrain);
            if (Math.Abs(pitch) > MaxVertical) Diagnostics.Tally(DiagEvent.MeleeAimSummary, 1);
            __1 = Tilt(__1, pitch);
            RecordTilt(__1.y - before);
            Diagnostics.Elapsed(DiagEvent.MeleeTiming, timer);
        }

        private static void RecordTilt(float delta)
        {
            if (delta > 0.001f) Diagnostics.Count(DiagEvent.MeleeRaised);
            if (delta < -0.001f) Diagnostics.Count(DiagEvent.MeleeLowered);
        }
    }
}
