using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    // Cloned only into the cultivator preview, never into a network object.
    internal sealed class MushroomPreview : MonoBehaviour { }

    [HarmonyPatch]
    internal sealed class MushroomPatch : MonoBehaviour
    {
        internal const int Minutes = 60;
        private static readonly int Planted = "avidianity.valheim.mushroom".GetStableHashCode();
        private static readonly int Red = "Pickable_Mushroom".GetStableHashCode();
        private static readonly int Yellow = "Pickable_Mushroom_yellow".GetStableHashCode();
        private static readonly int Blue = "Pickable_Mushroom_blue".GetStableHashCode();
        private static readonly HashSet<MushroomPatch> Loaded = new HashSet<MushroomPatch>();
        private static Material gold;
        private Vector3 center;

        internal static bool IsMushroom(int hash)
        {
            return hash == Red || hash == Yellow || hash == Blue;
        }

        // Only the placing player can stamp the newly created vanilla pickable.
        internal static void Mark(ZNetView view)
        {
            if (!view || !view.IsValid() || !view.IsOwner() || !IsMushroom(view.GetZDO().GetPrefab())) return;
            view.GetZDO().Set(Planted, true);
            Restore(view.GetComponent<Pickable>(), view);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Pickable), "Awake")]
        private static void Restore(Pickable __instance, ZNetView ___m_nview)
        {
            if (!Plugin.PlantingEnabled || !__instance || !___m_nview || !___m_nview.IsValid()) return;
            var data = ___m_nview.GetZDO();
            if (!IsMushroom(data.GetPrefab()) || !data.GetBool(Planted, false)) return;
            __instance.m_respawnTimeMinutes = Minutes;
            if (Application.isBatchMode || __instance.GetComponent<MushroomPatch>()) return;

            var patch = __instance.gameObject.AddComponent<MushroomPatch>();
            patch.center = __instance.transform.position;
            Loaded.Add(patch);
            patch.DrawRing();
        }

        // Keep the line outside the mushroom model that Pickable hides on harvest.
        private void DrawRing()
        {
            if (!gold)
            {
                var shader = Shader.Find("Sprites/Default");
                if (!shader) return;
                gold = new Material(shader);
            }
            var ring = new GameObject("Mushroom patch");
            ring.transform.SetParent(transform, false);
            var line = ring.AddComponent<LineRenderer>();
            line.sharedMaterial = gold;
            line.useWorldSpace = line.loop = true;
            line.startColor = line.endColor = new Color32(241, 190, 92, 225);
            line.startWidth = line.endWidth = 0.035f;
            line.positionCount = 16;
            for (int i = 0; i < line.positionCount; i++)
            {
                double angle = 2 * System.Math.PI * i / line.positionCount;
                var point = center;
                point.x += 0.22f * (float)System.Math.Cos(angle);
                point.z += 0.22f * (float)System.Math.Sin(angle);
                float height;
                if (ZoneSystem.instance && ZoneSystem.instance.GetGroundHeight(point, out height))
                    point.y = height;
                point.y += 0.075f;
                line.SetPosition(i, point);
            }
        }

        private void OnDestroy()
        {
            Loaded.Remove(this);
            if (Loaded.Count == 0 && gold) Object.Destroy(gold);
        }

        // TryPlacePiece refreshes this status immediately before checking permission.
        [HarmonyPostfix, HarmonyPatch(typeof(Player), "UpdatePlacementGhost")]
        private static void CheckSpacing(GameObject ___m_placementGhost, ref Player.PlacementStatus ___m_placementStatus)
        {
            if (Loaded.Count == 0 || ___m_placementStatus != Player.PlacementStatus.Valid ||
                !___m_placementGhost || !___m_placementGhost.GetComponent<MushroomPreview>()) return;
            var target = ___m_placementGhost.transform.position;
            foreach (var patch in Loaded)
            {
                float x = patch.center.x - target.x, z = patch.center.z - target.z;
                if (x*x + z*z >= 0.25f || System.Math.Abs(patch.center.y - target.y) > 1f) continue;
                ___m_placementStatus = Player.PlacementStatus.MoreSpace;
                ___m_placementGhost.GetComponent<Piece>().SetInvalidPlacementHeightlight(true);
                return;
            }
        }
    }
}
