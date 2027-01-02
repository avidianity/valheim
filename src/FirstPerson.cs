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
        internal static bool Active { get { return active; } }
        internal static System.Action BeforeEyeRead;
        private static Camera clipped;
        private static float previousClip;
        private const float Near = 0.17f;
        private static GameObject cachedVisual;
        private static VisEquipment cachedGear;
        private static float nextRefresh;
        private static readonly System.Action<Character, bool> SetVisible =
            (System.Action<Character, bool>)System.Delegate.CreateDelegate(typeof(System.Action<Character, bool>),
                AccessTools.Method(typeof(Character), "SetVisible", new[] { typeof(bool) }));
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

        // Decide before vanilla computes near clipping, so the exit frame uses
        // the current surroundings even when switching into the build camera.
        [HarmonyPrefix, HarmonyPatch(typeof(GameCamera), "GetCameraPosition")]
        private static void ChooseView(out bool __state)
        {
            Player player = Player.m_localPlayer;
            bool available = Plugin.FirstPersonEnabled && !BuildCamera.Active &&
                Plugin.CanUseCamera(player) && player.m_eye;
            if (available && ZInput.GetKeyDown(Plugin.FirstPersonKey, false) && Plugin.CameraInputAllowed())
                selected = !selected;
            __state = available && selected;
            if (!__state && clipped) RestoreClip();
        }

        [HarmonyPostfix, HarmonyPatch(typeof(GameCamera), "GetCameraPosition"), HarmonyPriority(Priority.Low)]
        private static void SetPosition(Camera ___m_camera, float ___m_minWaterDistance, ref Vector3 pos, bool __state)
        {
            if (!__state) return;
            if (!active && BeforeEyeRead != null) BeforeEyeRead();
            Player player = Player.m_localPlayer;
            // Keep vanilla rotation, ship tilt, camera shake and third-person zoom settings.
            // Follow the animated head. The hands share the player's skinned body mesh.
            Vector3 eyeOffset = player.IsDrawingBow() ? Vector3.up * 0.2f :
                player.m_eye.up * 0.15f + player.m_eye.forward * 0.071f;
            pos = player.GetHeadPoint() + eyeOffset;
            float water = Floating.GetLiquidLevel(pos, 1f, LiquidType.All) + ___m_minWaterDistance;
            if (pos.y < water) pos.y = water;
            if (___m_camera && clipped != ___m_camera)
            {
                RestoreClip();
                clipped = ___m_camera;
                previousClip = clipped.nearClipPlane;
                clipped.nearClipPlane = Near;
            }
            view = ___m_camera;
        }

        // Keep a single projection throughout first person, including reflection passes.
        [HarmonyPrefix, HarmonyPatch(typeof(GameCamera), "UpdateNearClipping")]
        private static bool AllowVanillaClip(Camera ___m_camera)
        {
            return !clipped || clipped != ___m_camera;
        }

        private static void RestoreClip()
        {
            if (clipped) clipped.nearClipPlane = previousClip;
            clipped = null;
        }

        private static int ExitReason()
        {
            if (!Plugin.FirstPersonEnabled) return 6;
            if (BuildCamera.Active) return 1;
            Player player = Player.m_localPlayer;
            if (!Plugin.CanUseCamera(player) || !player.m_eye) return 2;
            return selected ? 3 : 0;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(GameCamera), "LateUpdate")]
        private static void FinishFrame()
        {
            if (!view || !Player.m_localPlayer || BuildCamera.Active)
            {
                if (active || clipped) Leave(ExitReason());
                return;
            }
            var player = Player.m_localPlayer;
            var visual = player.GetVisual();
            if (!visual) { Leave(4); return; }
            bool entering = !active;
            if (entering) SetVisible(player, true);
            active = true;
            long start = Diagnostics.StartTimer();
            RefreshOutfit(player, visual);
            EnforceHidden();
            Diagnostics.Elapsed(DiagEvent.CameraTiming, start);
            if (entering)
            {
                Diagnostics.Event(DiagEvent.FirstPerson, 1, 0, 0, hidden.Count);
                Plugin.Log.LogInfo("First person entered");
            }
            CameraStats.Sample(view, hidden.Count);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(GameCamera), "OnDestroy")]
        private static void Detach()
        {
            Leave(5);
            selected = false;
        }

        private static void Leave(int reason)
        {
            int hiddenCount = hidden.Count;
            RestoreClip();
            Restore();
            if (active)
            {
                Diagnostics.Event(DiagEvent.FirstPerson, 0, reason, 0, hiddenCount);
                Plugin.Log.LogInfo("First person exited");
            }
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
            // Only hide accessories on the local head socket. Never edit shared prefabs.
            if (cachedGear && cachedGear.m_helmet)
                cachedGear.m_helmet.GetComponentsInChildren<Renderer>(true, renderers);
            foreach (var renderer in renderers)
            {
                if (!renderer) continue;
                var mode = renderer.shadowCastingMode;
                if (mode == ShadowCastingMode.ShadowsOnly) continue;
                hidden.Add(new KeyValuePair<Renderer, ShadowCastingMode>(renderer, mode));
                renderer.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            }
            renderers.Clear();
            cachedVisual = visual;
            nextRefresh = Time.unscaledTime + 1f;
        }

        // VisEquipment.SetupHairRenderer can reset hair/beard shadowCastingMode
        // to Off every frame when hair shadows are disabled.
        private static void EnforceHidden()
        {
            for (int i = 0; i < hidden.Count; i++)
            {
                var r = hidden[i].Key;
                if (r && r.shadowCastingMode != ShadowCastingMode.ShadowsOnly)
                    r.shadowCastingMode = ShadowCastingMode.ShadowsOnly;
            }
        }

        // Player.FixedUpdate hides the entire LOD group within two meters,
        // including both held items. Keep the animated body and hands in the same LOD.
        [HarmonyPrefix, HarmonyPatch(typeof(Character), "SetVisible")]
        private static bool KeepHandsVisible(Character __instance, bool __0)
        {
            return __0 || !active || __instance != Player.m_localPlayer;
        }

        private static void Restore()
        {
            foreach (var pair in hidden)
                if (pair.Key) pair.Key.shadowCastingMode = pair.Value;
            hidden.Clear();
        }
    }
}
