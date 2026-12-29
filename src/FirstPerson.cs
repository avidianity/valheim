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
        private static bool active;
        private static GameObject cachedVisual;
        private static VisEquipment cachedGear;
        private static float nextRefresh;
        private static readonly List<Renderer> renderers = new List<Renderer>();
        private static readonly List<KeyValuePair<Renderer, ShadowCastingMode>> hidden =
            new List<KeyValuePair<Renderer, ShadowCastingMode>>();

        [HarmonyPrefix, HarmonyPatch(typeof(GameCamera), "LateUpdate")]
        private static void BeginFrame()
        {
            // Custom camera points, free flight and death can bypass GetCameraPosition.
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

        // Apply visibility once per outfit, before rendering. Leave projection and
        // clipping to Valheim so every render pass sees the same camera settings.
        [HarmonyPostfix, HarmonyPatch(typeof(GameCamera), "LateUpdate")]
        private static void FinishFrame()
        {
            if (!view || !Player.m_localPlayer || BuildCamera.Active)
            {
                if (active) Leave();
                return;
            }
            var player = Player.m_localPlayer;
            var visual = player.GetVisual();
            if (!visual) { Leave(); return; }
            if (!active) Plugin.Log.LogInfo("First person entered");
            active = true;
            RefreshOutfit(player, visual);
            CameraStats.Sample(view, hidden.Count);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(GameCamera), "OnDestroy")]
        private static void Detach()
        {
            Leave();
            selected = false;
        }

        private static void Leave()
        {
            Restore();
            if (active) Plugin.Log.LogInfo("First person exited");
            CameraStats.Reset();
            active = false;
            view = null;
            cachedVisual = null;
            cachedGear = null;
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
            Restore();
            cachedGear = player.GetComponent<VisEquipment>();
            visual.GetComponentsInChildren<Renderer>(true, renderers);
            foreach (var renderer in renderers)
            {
                if (!renderer || Held(cachedGear, renderer.transform)) continue;
                var mode = renderer.shadowCastingMode;
                if (mode == ShadowCastingMode.ShadowsOnly) continue;
                hidden.Add(new KeyValuePair<Renderer, ShadowCastingMode>(renderer, mode));
                renderer.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            }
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

        private static void Restore()
        {
            foreach (var pair in hidden)
                if (pair.Key) pair.Key.shadowCastingMode = pair.Value;
            hidden.Clear();
        }
    }
}
