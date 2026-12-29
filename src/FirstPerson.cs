using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;
using UnityEngine.Rendering;

namespace ValheimQoL
{
    [HarmonyPatch]
    internal static class FirstPerson
    {
        private static bool selected;
        private static Camera view;
        private static float originalNear;
        private static readonly List<Renderer> renderers = new List<Renderer>();
        private static readonly List<KeyValuePair<Renderer, ShadowCastingMode>> hidden =
            new List<KeyValuePair<Renderer, ShadowCastingMode>>();

        [HarmonyPrefix, HarmonyPatch(typeof(GameCamera), "LateUpdate")]
        private static void BeginFrame()
        {
            // Custom camera points, free flight and death can bypass GetCameraPosition.
            Restore();
            view = null;
            if (!Plugin.FirstPersonEnabled) selected = false;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(GameCamera), "GetCameraPosition"), HarmonyPriority(Priority.Low)]
        private static void SetPosition(Camera ___m_camera, ref Vector3 pos)
        {
            Player player = Player.m_localPlayer;
            if (!Plugin.FirstPersonEnabled || BuildCamera.Active ||
                !Plugin.CanUseCamera(player) || !player.m_eye) return;

            if (ZInput.GetKeyDown(Plugin.FirstPersonKey, false) && Plugin.CameraInputAllowed())
                selected = !selected;
            if (!selected) return;

            // Keep vanilla rotation, ship tilt, camera shake and third-person zoom settings.
            pos = player.GetEyePoint();
            view = ___m_camera;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(GameCamera), "Awake")]
        private static void Attach()
        {
            Camera.onPreCull += BeforeRender;
            Camera.onPostRender += AfterRender;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(GameCamera), "OnDestroy")]
        private static void Detach()
        {
            Camera.onPreCull -= BeforeRender;
            Camera.onPostRender -= AfterRender;
            Restore();
            view = null;
            selected = false;
        }

        private static bool Held(VisEquipment gear, Transform item)
        {
            if (!gear) return false;
            return (gear.m_leftHand && item.IsChildOf(gear.m_leftHand)) ||
                (gear.m_rightHand && item.IsChildOf(gear.m_rightHand));
        }

        private static void BeforeRender(Camera camera)
        {
            Player player = Player.m_localPlayer;
            if (camera != view || !player || BuildCamera.Active) return;
            Restore();
            originalNear = camera.nearClipPlane;
            camera.nearClipPlane = Mathf.Min(originalNear, 0.06f);

            // Sample the current outfit each render so swaps and LOD changes need no hooks.
            VisEquipment gear = player.GetComponent<VisEquipment>();
            var visual = player.GetVisual();
            if (!visual) return;
            visual.GetComponentsInChildren<Renderer>(false, renderers);
            foreach (Renderer renderer in renderers)
            {
                if (!renderer || !renderer.enabled) continue;
                if (Held(gear, renderer.transform)) continue;
                hidden.Add(new KeyValuePair<Renderer, ShadowCastingMode>(renderer, renderer.shadowCastingMode));
                renderer.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            }
            renderers.Clear();
        }

        private static void AfterRender(Camera camera)
        {
            if (camera == view) Restore();
        }

        private static void Restore()
        {
            if (view && originalNear > 0f) view.nearClipPlane = originalNear;
            originalNear = 0f;
            foreach (var pair in hidden)
                if (pair.Key) pair.Key.shadowCastingMode = pair.Value;
            hidden.Clear();
        }
    }
}
