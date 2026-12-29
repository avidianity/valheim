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
        private static GameObject cachedVisual;
        private static VisEquipment cachedGear;
        private static float nextRefresh;
        private static readonly List<Renderer> candidates = new List<Renderer>();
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
            if (!Plugin.FirstPersonEnabled) return;
            Camera.onPreCull -= BeforeRender;
            Camera.onPostRender -= AfterRender;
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
            cachedVisual = null;
            cachedGear = null;
            candidates.Clear();
        }

        [HarmonyPostfix, HarmonyPatch(typeof(VisEquipment), "UpdateLodgroup")]
        private static void OutfitChanged(VisEquipment __instance)
        {
            if (__instance == cachedGear) cachedVisual = null;
        }

        private static void RefreshOutfit(Player player, GameObject visual)
        {
            // Include inactive LOD meshes. A slow refresh also picks up accessories
            // attached by other plugins without a vanilla equipment change.
            if (cachedVisual == visual && Time.unscaledTime < nextRefresh) return;
            cachedGear = player.GetComponent<VisEquipment>();
            visual.GetComponentsInChildren<Renderer>(true, renderers);
            candidates.Clear();
            foreach (var renderer in renderers)
                if (renderer && !Held(cachedGear, renderer.transform)) candidates.Add(renderer);
            renderers.Clear();
            cachedVisual = visual;
            nextRefresh = Time.unscaledTime + 1f;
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
            var visual = player.GetVisual();
            if (!visual) return;
            RefreshOutfit(player, visual);
            originalNear = camera.nearClipPlane;
            camera.nearClipPlane = Mathf.Min(originalNear, 0.06f);
            foreach (Renderer renderer in candidates)
            {
                if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy) continue;
                var mode = renderer.shadowCastingMode;
                if (mode == ShadowCastingMode.ShadowsOnly) continue;
                hidden.Add(new KeyValuePair<Renderer, ShadowCastingMode>(renderer, mode));
                renderer.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            }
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
