using System;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    [HarmonyPatch]
    internal static class BowAim
    {
        internal const float MaxAnimPitch = 80f;
        internal const float MaxAimVertical = 0.9961947f; // sin(85 degrees)
        private const float BlendSpeed = 8f;
        private const float ReleaseHold = 0.35f;
        private static readonly int BowAimHash = Animator.StringToHash("bow_aim");
        private static readonly ConditionalWeakTable<CharacterAnimEvent, AimState> States =
            new ConditionalWeakTable<CharacterAnimEvent, AimState>();

        private sealed class AimState
        {
            internal Transform Spine, Chest, UpperChest;
            internal bool Resolved;
            internal float Blend, Hold, Pitch;
        }

        internal static float PitchDegrees(Vector3 lookDir)
        {
            float sq = lookDir.sqrMagnitude;
            if (!(sq > 0.0001f) || float.IsNaN(sq) || float.IsInfinity(sq)) return 0f;
            float y = Mathf.Clamp(lookDir.y / Mathf.Sqrt(sq), -1f, 1f);
            float degrees = -(float)(Math.Asin(y) * (180.0 / Math.PI));
            return Mathf.Clamp(degrees, -MaxAnimPitch, MaxAnimPitch);
        }

        // Preserve full vertical pitch on projectiles that lock to character yaw.
        // Vanilla builds (0, aimDir.y, 1) which caps elevation at 45 degrees.
        internal static Vector3 FacingAim(Transform facing, float vertical)
        {
            if (!facing || float.IsNaN(vertical) || float.IsInfinity(vertical)) return Vector3.forward;
            float y = Mathf.Clamp(vertical, -MaxAimVertical, MaxAimVertical);
            float z = Mathf.Sqrt(1f - y * y);
            return facing.TransformDirection(new Vector3(0f, y, z));
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Attack), "GetProjectileSpawnPoint")]
        private static void ExpandProjectileAim(Attack __instance, Vector3 spawnPoint, ref Vector3 aimDir,
            Humanoid ___m_character)
        {
            if (!Plugin.BowAim || ___m_character != Player.m_localPlayer ||
                !__instance.m_useCharacterFacing || !__instance.m_useCharacterFacingYAim) return;
            aimDir = FacingAim(___m_character.transform, ___m_character.GetAimDir(spawnPoint).y);
        }

        // Fade out vanilla LookAt IK while spine pitch is active so the two do not stack.
        [HarmonyPostfix, HarmonyPatch(typeof(CharacterAnimEvent), "UpdateLookat")]
        private static void BlendLookAt(CharacterAnimEvent __instance, Character ___m_character,
            Animator ___m_animator, float ___m_lookAtWeight, float ___m_bodyLookWeight,
            float ___m_headLookWeight, float ___m_eyeLookWeight, float ___m_lookClamp)
        {
            AimState state;
            if (!Plugin.BowAim || !___m_animator || !___m_character ||
                !States.TryGetValue(__instance, out state) || state.Blend <= 0f) return;
            float keep = 1f - state.Blend;
            float bodyWeight = ___m_character.IsAttached() ? 0f : ___m_bodyLookWeight;
            ___m_animator.SetLookAtWeight(___m_lookAtWeight * keep, bodyWeight * keep,
                ___m_headLookWeight, ___m_eyeLookWeight, ___m_lookClamp);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(CharacterAnimEvent), "CustomLateUpdate")]
        private static void PitchBowPose(CharacterAnimEvent __instance, float deltaTime,
            Character ___m_character, Animator ___m_animator, Vector3 ___m_headLookDir)
        {
            if (!Plugin.BowAim || !___m_animator) return;
            var player = ___m_character as Player;
            if (!player) return;

            var state = States.GetOrCreateValue(__instance);
            float dt = Mathf.Clamp(deltaTime, 0f, 0.1f);
            bool blocked = player.IsDead() || player.IsSwimming() || player.IsAttached() || player.IsBlocking();
            bool drawing = !blocked && (player.IsDrawingBow() || ___m_animator.GetBool(BowAimHash));
            if (drawing) state.Hold = ReleaseHold;
            else if (blocked) state.Hold = 0f;
            else if (state.Hold > 0f) state.Hold = Mathf.Max(0f, state.Hold - dt);

            float target = (drawing || state.Hold > 0f) ? 1f : 0f;
            state.Blend = MoveTowards(state.Blend, target, dt * BlendSpeed);
            if (state.Blend <= 0f) return;

            var look = player == Player.m_localPlayer ? player.GetLookDir() : ___m_headLookDir;
            state.Pitch = PitchDegrees(look);
            float angle = state.Pitch * state.Blend;
            if (Mathf.Abs(angle) < 0.01f) return;

            ResolveBones(state, ___m_animator);
            ApplyPitch(state, player.transform.right, angle);
        }

        private static float MoveTowards(float current, float target, float maxDelta)
        {
            if (Mathf.Abs(target - current) <= maxDelta) return target;
            return current + (target > current ? maxDelta : -maxDelta);
        }

        private static void ResolveBones(AimState state, Animator animator)
        {
            if (state.Resolved) return;
            state.Resolved = true;
            state.Spine = animator.GetBoneTransform(HumanBodyBones.Spine);
            state.Chest = animator.GetBoneTransform(HumanBodyBones.Chest);
            state.UpperChest = animator.GetBoneTransform(HumanBodyBones.UpperChest);
        }

        private static void ApplyPitch(AimState state, Vector3 axis, float angle)
        {
            if (state.Spine && state.Chest && state.UpperChest)
            {
                Rotate(state.Spine, axis, angle * 0.35f);
                Rotate(state.Chest, axis, angle * 0.35f);
                Rotate(state.UpperChest, axis, angle * 0.30f);
                return;
            }
            if (state.Spine && state.Chest)
            {
                Rotate(state.Spine, axis, angle * 0.45f);
                Rotate(state.Chest, axis, angle * 0.55f);
                return;
            }
            Rotate(state.Spine ? state.Spine : state.Chest, axis, angle);
        }

        private static void Rotate(Transform bone, Vector3 axis, float degrees)
        {
            if (bone) bone.rotation = Quaternion.AngleAxis(degrees, axis) * bone.rotation;
        }
    }
}
