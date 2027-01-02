using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    [HarmonyPatch]
    internal static class BuildCamera
    {
        private static Player owner;
        private static Vector3 position;
        private static Vector3 movement;
        private static float peakDist;

        internal static bool Active
        {
            get { return owner && owner == Player.m_localPlayer; }
        }

        private static void Release(int reason)
        {
            if (!ReferenceEquals(owner, null))
                Diagnostics.Event(DiagEvent.BuildCamera, 0, 1, reason, (int)System.Math.Round(peakDist * 100f));
            owner = null;
            movement = Vector3.zero;
            peakDist = 0f;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(GameCamera), "OnDestroy")]
        private static void OnCameraDestroy()
        {
            Release(5);
        }

        private static int ExitReason(Player player)
        {
            if (!Plugin.BuildToggleAllowed || !Plugin.CanUseCamera(player)) return 3;
            if (!player.InPlaceMode()) return 1;
            if (player.IsAttached()) return 2;
            return 0;
        }

        // Decide before the game computes its normal view so other camera
        // modes can resume on the very frame that we release the camera.
        [HarmonyPrefix]
        [HarmonyPatch(typeof(GameCamera), "UpdateCamera")]
        private static void Toggle(out bool __state)
        {
            __state = false;
            Player player = Player.m_localPlayer;
            int reason = ExitReason(player);
            if (reason != 0)
            {
                Release(reason);
                return;
            }

            if (owner != player) Release(4);
            if (!ShortcutPressed()) return;

            __state = !Active;
            SetActive(player, __state);
        }

        private static bool ShortcutPressed()
        {
            // Vanilla reserves B for free building in debug mode.
            if (Plugin.BuildKey == KeyCode.B && Player.m_debugMode) return false;
            return ZInput.GetKeyDown(Plugin.BuildKey, false) && Plugin.CameraInputAllowed();
        }

        private static void SetActive(Player player, bool enable)
        {
            int peakCm = enable ? 0 : (int)System.Math.Round(peakDist * 100f);
            Diagnostics.Event(DiagEvent.BuildCamera, enable ? 1 : 0, 0, 0, peakCm);
            owner = enable ? player : null;
            peakDist = 0f;
            if (enable)
            {
                movement = Vector3.zero;
                player.m_autoRun = false;
            }
            Plugin.Log.LogInfo("Build camera " + (enable ? "entered" : "exited"));
            player.Message(MessageHud.MessageType.TopLeft, Active ? "Build camera on" : "Build camera off");
        }

        // Keep action and look input intact. The game has already mapped
        // keyboard and stick movement into local coordinates here.
        [HarmonyPrefix]
        [HarmonyPatch(typeof(Player), "SetControls")]
        private static void RouteMovement(Player __instance, ref Vector3 movedir,
            ref bool jump, ref bool crouch, ref bool run, ref bool autoRun, ref bool dodge)
        {
            if (!Active || __instance != owner) return;
            movement = movedir;
            movedir = Vector3.zero;
            jump = crouch = run = autoRun = dodge = false;
            __instance.m_autoRun = false;
        }

        private static void StepPosition(Transform view, float dt)
        {
            dt = Mathf.Clamp(dt, 0f, 0.1f);
            Vector3 direction = movement;
            if (ZInput.GetButton("Jump") || ZInput.GetButton("JoyJump")) direction.y += 1f;
            if (ZInput.GetButton("Crouch") || ZInput.GetButton("JoyCrouch")) direction.y -= 1f;
            float speed = ZInput.GetButton("Run") || ZInput.GetButton("JoyRun") ? 10f : 4f;
            Quaternion heading = Quaternion.Euler(0f, view.eulerAngles.y, 0f);
            position += heading * Vector3.ClampMagnitude(direction, 1f) * (speed * dt);
        }

        private static void UpdateNearClip(GameCamera camera, Camera lens)
        {
            bool tight = Physics.CheckSphere(position, camera.m_nearClipPlaneMax, camera.m_blockCameraMask) ||
                position.y < Floating.GetLiquidLevel(position, 1f, LiquidType.All) + camera.m_nearClipPlaneMax;
            lens.nearClipPlane = tight ? camera.m_nearClipPlaneMin : camera.m_nearClipPlaneMax;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(GameCamera), "UpdateCamera")]
        private static void Move(GameCamera __instance, Camera ___m_camera, float dt, bool __state)
        {
            if (!Active) return;
            Transform view = __instance.transform;
            // Start from the normal third-person view even when leaving first person.
            if (__state) position = view.position;
            if (Plugin.CameraInputAllowed()) StepPosition(view, dt);

            // PieceRayTest uses the camera for aiming and the avatar for reach.
            Vector3 center = owner.transform.position;
            Vector3 offset = Vector3.ClampMagnitude(position - center, Plugin.BuildRadius);
            position = center + offset;
            peakDist = Mathf.Max(peakDist, offset.magnitude);
            view.position = position;
            if (___m_camera) UpdateNearClip(__instance, ___m_camera);
        }
    }
}
