using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    [HarmonyPatch]
    internal static class BowAim
    {
        internal const float MaxAnimPitch = 80f;
        internal const float MaxAimPitch = 85f;
        internal const float MaxAimVertical = 0.9961947f; // sin(85 degrees)
        private const float VanillaAimCap = 0.70710678f; // sin(45 degrees)
        private const float BlendSpeed = 8f;
        private const float ReleaseHold = 0.35f;
        private static readonly int BowAimHash = Animator.StringToHash("bow_aim");
        private static readonly ConditionalWeakTable<CharacterAnimEvent, AimState> States =
            new ConditionalWeakTable<CharacterAnimEvent, AimState>();
        private static readonly List<AimState> Active = new List<AimState>();
        private static readonly Action PreSimCallback = BeforeClothSimulation;
        private static string clothManagerType = "MagicaCloth2.MagicaManager";
        private static FieldInfo clothPreSimField;
        private static bool clothFieldResolved, clothHookAttachedOnce;
        private static float nextClothHookCheck;
        private static WeakReference lastSteepAttack, localState;

        static BowAim()
        {
            FirstPerson.BeforeEyeRead = ResetLocalPose;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(ZNet), "StopAll")]
        private static void OnSessionStop()
        {
            Detach();
        }

        internal static void Detach()
        {
            UnbindClothHook();
            clothHookAttachedOnce = false;
            nextClothHookCheck = 0f;
            for (int i = Active.Count - 1; i >= 0; i--)
            {
                var state = Active[i];
                if (!state.Failed) ResetPose(state);
                state.Tracked = false;
                state.PreSimFrame = -1;
            }
            Active.Clear();
            localState = null;
        }

        private static void ResetLocalPose()
        {
            var state = localState != null ? localState.Target as AimState : null;
            if (state != null && !state.Failed) ResetPose(state);
        }

        private sealed class AimState
        {
            internal CharacterAnimEvent AnimEvent;
            internal Player Player;
            internal Animator Animator;
            internal Vector3 HeadLookDir;
            internal Transform Spine, Chest, UpperChest;
            internal Quaternion BaseSpine, BaseChest, BaseUpperChest;
            internal Quaternion AppliedSpine, AppliedChest, AppliedUpperChest;
            internal bool Resolved, AnimUpdated, Applied, Failed, Tracked;
            internal int PreSimFrame = -1;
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
        internal static Vector3 FacingAim(Transform facing, float vertical, float maxPitch = MaxAimPitch)
        {
            if (!facing || float.IsNaN(vertical) || float.IsInfinity(vertical)) return Vector3.forward;
            float limit = Mathf.Clamp(maxPitch, 0f, MaxAimPitch);
            float maxY = (float)Math.Sin(limit * (Math.PI / 180.0));
            float y = Mathf.Clamp(vertical, -maxY, maxY);
            float z = Mathf.Sqrt(1f - y * y);
            return facing.TransformDirection(new Vector3(0f, y, z));
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Attack), "GetProjectileSpawnPoint")]
        private static void ExpandProjectileAim(Attack __instance, Vector3 spawnPoint, ref Vector3 aimDir,
            Humanoid ___m_character)
        {
            if (!Plugin.BowAim || ___m_character != Player.m_localPlayer ||
                !__instance.m_useCharacterFacing || !__instance.m_useCharacterFacingYAim) return;
            float vertical = ___m_character.GetAimDir(spawnPoint).y;
            float maxPitch = Mathf.Max(0f, MaxAimPitch - Mathf.Abs(__instance.m_launchAngle));
            aimDir = FacingAim(___m_character.transform, vertical, maxPitch);
            if (!float.IsNaN(vertical) && !float.IsInfinity(vertical) && Mathf.Abs(vertical) > VanillaAimCap &&
                !ReferenceEquals(lastSteepAttack != null ? lastSteepAttack.Target : null, __instance))
            {
                lastSteepAttack = new WeakReference(__instance);
                Diagnostics.Count(DiagEvent.BowAimSteep);
                RecordSteepShot(vertical, maxPitch, __instance.m_launchAngle);
            }
        }

        private static bool IsClothActive()
        {
            return clothPreSimField != null && HasCallback(clothPreSimField.GetValue(null) as Action);
        }

        private static void RecordSteepShot(float vertical, float maxPitch, float launchAngle)
        {
            double rawDeg = Math.Asin(Mathf.Clamp(vertical, -1f, 1f)) * (180.0 / Math.PI);
            double limit = Mathf.Clamp(maxPitch, 0f, MaxAimPitch);
            double clampedDeg = Math.Max(-limit, Math.Min(limit, rawDeg));
            int flags = (Math.Abs(rawDeg) > limit ? 1 : 0) |
                (FirstPerson.Active ? 2 : 0) | (IsClothActive() ? 4 : 0);
            Diagnostics.Event(DiagEvent.BowShot, (int)Math.Round(rawDeg * 10d),
                (int)Math.Round(clampedDeg * 10d), (int)Math.Round(launchAngle * 10f), flags);
        }

        // Fade out vanilla LookAt IK while spine pitch is active so the two do not stack.
        [HarmonyPostfix, HarmonyPatch(typeof(CharacterAnimEvent), "UpdateLookat")]
        private static void BlendLookAt(CharacterAnimEvent __instance, Character ___m_character,
            Animator ___m_animator, float ___m_lookAtWeight, float ___m_bodyLookWeight,
            float ___m_headLookWeight, float ___m_eyeLookWeight, float ___m_lookClamp)
        {
            AimState state;
            if (Application.isBatchMode || !Plugin.BowAim || !___m_animator || !___m_character ||
                !States.TryGetValue(__instance, out state) || state.Blend <= 0f) return;
            float keep = 1f - state.Blend;
            float bodyWeight = ___m_character.IsAttached() ? 0f : ___m_bodyLookWeight;
            ___m_animator.SetLookAtWeight(___m_lookAtWeight * keep, bodyWeight,
                ___m_headLookWeight, ___m_eyeLookWeight, ___m_lookClamp);
        }

        // Player Animators run in AnimatePhysics (FixedUpdate) mode, so LateUpdate
        // can execute multiple times per animation evaluation. Track Animator steps
        // so non-physics render frames restore the base pose instead of stacking pitch.
        [HarmonyPostfix, HarmonyPatch(typeof(CharacterAnimEvent), "OnAnimatorMove")]
        private static void MarkAnimUpdated(CharacterAnimEvent __instance)
        {
            AimState state;
            if (States.TryGetValue(__instance, out state)) state.AnimUpdated = true;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(CharacterAnimEvent), "OnDisable")]
        private static void UntrackAnimEvent(CharacterAnimEvent __instance)
        {
            AimState state;
            if (!States.TryGetValue(__instance, out state)) return;
            if (!state.Failed) ResetPose(state);
            state.PreSimFrame = -1;
            if (!state.Tracked) return;
            state.Tracked = false;
            Active.Remove(state);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(CharacterAnimEvent), "CustomLateUpdate")]
        private static void PitchBowPose(CharacterAnimEvent __instance, float deltaTime,
            Character ___m_character, Animator ___m_animator, Vector3 ___m_headLookDir)
        {
            if (Application.isBatchMode || !___m_animator) return;
            AimState state;
            if (!Plugin.BowAim)
            {
                if (States.TryGetValue(__instance, out state)) ResetPose(state);
                return;
            }
            var player = ___m_character as Player;
            if (!player) return;

            state = TrackState(__instance, player, ___m_animator, ___m_headLookDir);
            if (state.Failed || state.PreSimFrame == Time.frameCount) return;
            EnsureClothHook(player == Player.m_localPlayer);
            RunPose(state, player, ___m_animator, ___m_headLookDir, deltaTime, false);
        }

        // Apply bow pitch immediately before MagicaCloth2 reads skeleton and collider
        // transforms so FixedUpdate and non-FixedUpdate frames feed one steady pose.
        private static void BeforeClothSimulation()
        {
            if (Application.isBatchMode) return;
            int frame = Time.frameCount;
            float deltaTime = Time.deltaTime;
            for (int i = Active.Count - 1; i >= 0; i--)
                StepTracked(i, frame, deltaTime);
        }

        private static void StepTracked(int index, int frame, float deltaTime)
        {
            var state = Active[index];
            if (!state.AnimEvent || !state.Player || !state.Animator || state.Failed)
            {
                state.Tracked = false;
                state.PreSimFrame = -1;
                Active.RemoveAt(index);
                return;
            }
            state.PreSimFrame = frame;
            if (!Plugin.BowAim)
            {
                ResetPose(state);
                return;
            }
            RunPose(state, state.Player, state.Animator, state.HeadLookDir, deltaTime, true);
        }

        private static AimState TrackState(CharacterAnimEvent animEvent, Player player, Animator animator,
            Vector3 headLookDir)
        {
            var state = States.GetOrCreateValue(animEvent);
            state.AnimEvent = animEvent;
            state.Player = player;
            state.Animator = animator;
            state.HeadLookDir = headLookDir;
            if (!state.Tracked && !state.Failed)
            {
                state.Tracked = true;
                Active.Add(state);
            }
            return state;
        }

        private static int BoneMask(AimState state)
        {
            return (state.Spine ? 1 : 0) | (state.Chest ? 2 : 0) | (state.UpperChest ? 4 : 0);
        }

        private static void RunPose(AimState state, Player player, Animator animator, Vector3 headLookDir,
            float deltaTime, bool preSim)
        {
            try { UpdatePose(state, player, animator, headLookDir, deltaTime); }
            catch (Exception error)
            {
                state.Failed = true;
                int pitch10 = (int)Math.Round(state.Pitch * 10f);
                ResetPose(state);
                Diagnostics.Event(DiagEvent.BowAimFailure, preSim ? 1 : 2,
                    player == Player.m_localPlayer ? 1 : 0, BoneMask(state), pitch10);
                Plugin.Log.LogError(error);
            }
        }

        private static FieldInfo ResolveClothField(bool isLocal)
        {
            if (clothFieldResolved) return clothPreSimField;
            clothFieldResolved = true;
            var manager = AccessTools.TypeByName(clothManagerType);
            var field = manager != null ? AccessTools.Field(manager, "OnPreSimulation") : null;
            if (field != null && field.IsStatic && field.FieldType == typeof(Action))
                clothPreSimField = field;
            else
                Diagnostics.Event(DiagEvent.BowClothHook, 3, Active.Count, isLocal ? 1 : 0, 0);
            return clothPreSimField;
        }

        private static void EnsureClothHook(bool isLocal)
        {
            float now = Time.unscaledTime;
            if (now < nextClothHookCheck) return;
            nextClothHookCheck = now + 1f;
            var field = ResolveClothField(isLocal);
            if (field == null) return;
            var current = field.GetValue(null) as Action;
            if (HasCallback(current)) return;
            field.SetValue(null, Delegate.Combine(current, PreSimCallback));
            Diagnostics.Event(DiagEvent.BowClothHook, clothHookAttachedOnce ? 2 : 1,
                Active.Count, isLocal ? 1 : 0, 0);
            clothHookAttachedOnce = true;
        }

        private static void UnbindClothHook()
        {
            var field = clothPreSimField;
            if (field == null) return;
            var current = field.GetValue(null) as Action;
            if (current != null) field.SetValue(null, Delegate.Remove(current, PreSimCallback));
        }

        private static bool HasCallback(Action current)
        {
            if (ReferenceEquals(current, PreSimCallback)) return true;
            if (current == null) return false;
            var list = current.GetInvocationList();
            for (int i = 0; i < list.Length; i++)
                if (ReferenceEquals(list[i], PreSimCallback)) return true;
            return false;
        }

        private static bool TrackLocalPose(AimState state, Player player)
        {
            if (player != Player.m_localPlayer) return false;
            if (localState == null || !ReferenceEquals(localState.Target, state))
                localState = new WeakReference(state);
            if (!FirstPerson.Active) return false;
            ResetPose(state);
            return true;
        }

        private static bool IsHardStopped(Player player)
        {
            return player.IsDead() || player.IsAttached() || player.IsTeleporting();
        }

        private static bool IsPoseBlocked(Player player)
        {
            return player.IsSwimming() || player.IsBlocking() || player.InDodge() ||
                player.IsStaggering() || player.InEmote();
        }

        private static bool HasAnyBone(AimState state)
        {
            return state.Spine || state.Chest || state.UpperChest;
        }

        private static bool AdvanceBlend(AimState state, bool drawing, bool blocked, float dt)
        {
            if (drawing) state.Hold = ReleaseHold;
            else if (blocked) state.Hold = 0f;
            else if (state.Hold > 0f) state.Hold = Mathf.Max(0f, state.Hold - dt);

            float target = (drawing || state.Hold > 0f) ? 1f : 0f;
            state.Blend = MoveTowards(state.Blend, target, dt * BlendSpeed);
            return state.Blend > 0f;
        }

        private static void ApplyAimFrame(AimState state, Player player, Vector3 headLookDir)
        {
            var look = player == Player.m_localPlayer ? player.GetLookDir() : headLookDir;
            state.Pitch = PitchDegrees(look);
            float angle = state.Pitch * state.Blend;
            if (Mathf.Abs(angle) < 0.05f) return;

            long start = Diagnostics.StartTimer();
            CaptureBase(state);
            ApplyPitch(state, player.transform.right, angle);
            CaptureApplied(state);
            state.Applied = true;
            Diagnostics.Elapsed(DiagEvent.BowAimTiming, start);
        }

        private static void UpdatePose(AimState state, Player player, Animator animator, Vector3 headLookDir,
            float deltaTime)
        {
            SyncBase(state);
            if (TrackLocalPose(state, player)) return;

            if (IsHardStopped(player))
            {
                state.Hold = 0f;
                state.Blend = 0f;
                return;
            }

            bool blocked = IsPoseBlocked(player);
            bool drawing = !blocked && animator.GetBool(BowAimHash);
            if (!drawing && state.Hold <= 0f && state.Blend <= 0f) return;

            ResolveBones(state, animator, player == Player.m_localPlayer);
            if (!HasAnyBone(state))
            {
                state.Hold = 0f;
                state.Blend = 0f;
                return;
            }

            if (AdvanceBlend(state, drawing, blocked, Mathf.Clamp(deltaTime, 0f, 0.1f)))
                ApplyAimFrame(state, player, headLookDir);
        }

        private static void SyncBase(AimState state)
        {
            if (state.Applied && (!state.AnimUpdated || MatchesApplied(state)))
            {
                if (state.AnimUpdated) Diagnostics.Count(DiagEvent.BowAimAnomaly);
                RestoreBase(state);
                Diagnostics.Count(DiagEvent.BowAimRestored);
            }
            state.Applied = false;
            state.AnimUpdated = false;
        }

        private static void ResetPose(AimState state)
        {
            SyncBase(state);
            state.Blend = 0f;
            state.Hold = 0f;
            state.Pitch = 0f;
        }

        private static void CaptureBase(AimState state)
        {
            if (state.Spine) state.BaseSpine = state.Spine.localRotation;
            if (state.Chest) state.BaseChest = state.Chest.localRotation;
            if (state.UpperChest) state.BaseUpperChest = state.UpperChest.localRotation;
        }

        private static void CaptureApplied(AimState state)
        {
            if (state.Spine) state.AppliedSpine = state.Spine.localRotation;
            if (state.Chest) state.AppliedChest = state.Chest.localRotation;
            if (state.UpperChest) state.AppliedUpperChest = state.UpperChest.localRotation;
        }

        private static bool MatchesApplied(AimState state)
        {
            bool any = false;
            if (state.Spine) { any = true; if (Quaternion.Angle(state.Spine.localRotation, state.AppliedSpine) >= 0.005f) return false; }
            if (state.Chest) { any = true; if (Quaternion.Angle(state.Chest.localRotation, state.AppliedChest) >= 0.005f) return false; }
            if (state.UpperChest) { any = true; if (Quaternion.Angle(state.UpperChest.localRotation, state.AppliedUpperChest) >= 0.005f) return false; }
            return any;
        }

        private static void RestoreBase(AimState state)
        {
            if (state.Spine) state.Spine.localRotation = state.BaseSpine;
            if (state.Chest) state.Chest.localRotation = state.BaseChest;
            if (state.UpperChest) state.UpperChest.localRotation = state.BaseUpperChest;
        }

        private static float MoveTowards(float current, float target, float maxDelta)
        {
            if (Mathf.Abs(target - current) <= maxDelta) return target;
            return current + (target > current ? maxDelta : -maxDelta);
        }

        private static void ResolveBones(AimState state, Animator animator, bool isLocal)
        {
            if (state.Resolved) return;
            state.Resolved = true;
            state.Spine = animator.GetBoneTransform(HumanBodyBones.Spine);
            state.Chest = animator.GetBoneTransform(HumanBodyBones.Chest);
            state.UpperChest = animator.GetBoneTransform(HumanBodyBones.UpperChest);
            if (!HasAnyBone(state))
                Diagnostics.Event(DiagEvent.BowClothHook, 4, Active.Count, isLocal ? 1 : 0, 0);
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
            Rotate(state.Spine ? state.Spine : (state.Chest ? state.Chest : state.UpperChest), axis, angle);
        }

        private static void Rotate(Transform bone, Vector3 axis, float degrees)
        {
            if (bone) bone.rotation = Quaternion.AngleAxis(degrees, axis) * bone.rotation;
        }
    }
}
