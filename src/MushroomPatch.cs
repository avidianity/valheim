using System.Collections.Generic;
using HarmonyLib;
using System.Reflection.Emit;
using UnityEngine;

namespace ValheimQoL
{
    // Cloned only into the cultivator preview, never into a network object.
    internal sealed class MushroomPreview : MonoBehaviour { }

    [HarmonyPatch]
    internal sealed class MushroomPatch : MonoBehaviour
    {
        internal const int Minutes = 60;
        internal const int Cost = 3;
        private const string Uproot = "ValheimQoL_Uproot";
        private static readonly int Cultivator = "Cultivator".GetStableHashCode();
        private static readonly System.Action<Pickable, bool> SetPicked =
            (System.Action<Pickable, bool>)System.Delegate.CreateDelegate(typeof(System.Action<Pickable, bool>),
                AccessTools.Method(typeof(Pickable), "SetPicked", new[] { typeof(bool) }));
        private static readonly System.Reflection.FieldInfo PickedTime =
            AccessTools.Field(typeof(Pickable), "m_pickedTime");
        private static readonly System.Reflection.FieldInfo RemoveDebt =
            AccessTools.Field(typeof(Player), "m_buildRemoveDebt");
        private static readonly System.Func<Humanoid, ItemDrop.ItemData> RightItem =
            (System.Func<Humanoid, ItemDrop.ItemData>)System.Delegate.CreateDelegate(typeof(System.Func<Humanoid, ItemDrop.ItemData>),
                AccessTools.Method(typeof(Humanoid), "GetRightItem"));
        private ZNetView view;
        private bool removed;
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

        internal static Pickable MarkPlantedCrop(ZNetView view, System.Func<int, bool> matches, int tag, int minutes)
        {
            if (!view || !view.IsValid() || !view.IsOwner() || !matches(view.GetZDO().GetPrefab())) return null;
            var crop = view.GetComponent<Pickable>();
            if (!crop) return null;
            view.GetZDO().Set(tag, true);
            crop.m_respawnTimeMinutes = minutes;
            return crop;
        }

        internal static bool RestorePlantedCrop(Pickable crop, ZNetView view, System.Func<int, bool> matches,
            int tag, int minutes)
        {
            if (!FeatureHandshake.PlantingAllowed || !crop || !view || !view.IsValid()) return false;
            var data = view.GetZDO();
            if (!matches(data.GetPrefab()) || !data.GetBool(tag, false)) return false;
            crop.m_respawnTimeMinutes = minutes;
            return true;
        }

        // Only the placing player can stamp the newly created vanilla pickable.
        internal static void Mark(ZNetView view)
        {
            var crop = MarkPlantedCrop(view, IsMushroom, Planted, Minutes);
            if (!crop) return;
            // A full refund plus an instant first harvest would produce free
            // mushrooms on every replant. Start the native timer only once,
            // and sync m_pickedTime so UpdateRespawn does not overwrite it.
            SetPicked(crop, true);
            if (PickedTime != null) PickedTime.SetValue(crop, view.GetZDO().GetLong(ZDOVars.s_pickedTime, 0L));
            Restore(crop, view);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Pickable), "Awake")]
        private static void Restore(Pickable __instance, ZNetView ___m_nview)
        {
            if (!RestorePlantedCrop(__instance, ___m_nview, IsMushroom, Planted, Minutes)) return;
            if (__instance.GetComponent<MushroomPatch>()) return;

            var patch = __instance.gameObject.AddComponent<MushroomPatch>();
            patch.center = __instance.transform.position;
            patch.view = ___m_nview;
            patch.view.Register(Uproot, patch.Request);
            if (Application.isBatchMode) return;
            Loaded.Add(patch);
            patch.DrawRing();
        }

        // Intercept the one timestamp written on Remove release, after vanilla
        // menu, copy-piece and input checks. Leave every other click untouched.
        [HarmonyTranspiler, HarmonyPatch(typeof(Player), "UpdatePlacement")]
        private static IEnumerable<CodeInstruction> RemoveInput(IEnumerable<CodeInstruction> instructions)
        {
            if (!Plugin.PlantingEnabled) return instructions;
            var pressed = AccessTools.Field(typeof(Player), "m_removePressedTime");
            var output = new List<CodeInstruction>();
            bool hooked = false;
            foreach (var op in instructions)
            {
                if (!hooked && op.StoresField(pressed))
                {
                    hooked = true;
                    output.Add(new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(op));
                    output.Add(new CodeInstruction(OpCodes.Ldarg_0));
                    output.Add(new CodeInstruction(OpCodes.Ldfld, AccessTools.Field(typeof(Player), "m_placeRayMask")));
                    output.Add(new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(MushroomPatch), "RemoveClick")));
                }
                output.Add(op);
            }
            if (!hooked) throw new System.InvalidOperationException("Player.UpdatePlacement remove anchor changed");
            return output;
        }

        private static MushroomPatch FindPatch(RaycastHit hit)
        {
            var target = hit.collider.GetComponentInParent<MushroomPatch>();
            if (target || !hit.collider.GetComponent<Heightmap>()) return target;
            // A picked mushroom has no visible model. Aim at the terrain instead.
            float best = 0.25f * 0.25f;
            foreach (var patch in Loaded)
            {
                if (!patch) continue;
                float x = patch.center.x - hit.point.x, z = patch.center.z - hit.point.z;
                float distance = x * x + z * z;
                if (distance > best || System.Math.Abs(patch.center.y - hit.point.y) > 0.5f) continue;
                target = patch;
                best = distance;
            }
            return target;
        }

        private static bool HasCultivator(Player player)
        {
            var tool = player ? RightItem(player) : null;
            return tool != null && tool.m_dropPrefab && tool.m_dropPrefab.name == "Cultivator";
        }

        private static void AddRemoveDebt(Player player)
        {
            if (RemoveDebt == null) return;
            int debt = (int)RemoveDebt.GetValue(player);
            if (debt < 20) RemoveDebt.SetValue(player, debt + 1);
        }

        private static void TryUproot(MushroomPatch target, Player player)
        {
            if (target.view.IsOwner())
            {
                if (target.Remove(player)) AddRemoveDebt(player);
            }
            else if (target.view.HasOwner() && target.Allowed(player))
            {
                target.view.InvokeRPC(Uproot);
                AddRemoveDebt(player);
            }
            else Diagnostics.Count(DiagEvent.UprootDenied);
        }

        private static float RemoveClick(float time, Player player, int mask)
        {
            if (Loaded.Count == 0 || player != Player.m_localPlayer || !HasCultivator(player) ||
                !GameCamera.instance || !FeatureHandshake.PlantingAllowed) return time;
            var camera = GameCamera.instance.transform;
            RaycastHit hit;
            if (!Physics.Raycast(camera.position, camera.forward, out hit, 50f, mask)) return time;

            var target = FindPatch(hit);
            if (!target || !target.view || !target.view.IsValid()) return time;
            TryUproot(target, player);
            return -9999f;
        }

        private bool Allowed(Player player)
        {
            return FeatureHandshake.PlantingAllowed && player && !player.IsDead() && !player.IsTeleporting() &&
                player.GetPlayerID() != 0 &&
                Vector3.Distance(player.transform.position, center) <= player.m_maxPlaceDistance &&
                !Location.IsInsideNoBuildLocation(center) && BuildChests.WardAccess(player, center);
        }

        private void Request(long sender)
        {
            if (!view || !view.IsValid() || !view.IsOwner() || removed || sender == 0) return;
            var player = BuildChests.Requester(sender);
            var avatar = player ? player.GetComponent<ZNetView>() : null;
            if (avatar && avatar.IsValid() && avatar.GetZDO().GetInt(ZDOVars.s_rightItem, 0) == Cultivator)
                Remove(player);
            else Diagnostics.Count(DiagEvent.UprootDenied);
        }

        private bool CanRemove(Player player, out ZDO data)
        {
            data = view.GetZDO();
            if (data.GetBool(Planted, false) && IsMushroom(data.GetPrefab()) && Allowed(player)) return true;
            Diagnostics.Count(DiagEvent.UprootDenied);
            return false;
        }

        private bool Remove(Player player)
        {
            if (removed || !view || !view.IsValid() || !view.IsOwner()) return false;
            ZDO data;
            if (!CanRemove(player, out data)) return false;
            var prefab = GetComponent<Pickable>().m_itemPrefab;
            var item = prefab ? prefab.GetComponent<ItemDrop>() : null;
            if (!item || !ZNetScene.instance) return false;
            // Only the current owner issues a single world drop, even for
            // simultaneous requests. Invalidate the tag before spawning it.
            removed = true;
            data.Set(Planted, false);
            DropRefund(item, prefab, data);
            ZNetScene.instance.Destroy(gameObject);
            Diagnostics.Count(DiagEvent.PatchUprooted);
            return true;
        }

        private void DropRefund(ItemDrop item, GameObject prefab, ZDO data)
        {
            if (ZoneSystem.instance && ZoneSystem.instance.GetGlobalKey(GlobalKeys.NoBuildCost)) return;
            var refund = item.m_itemData.Clone();
            refund.m_dropPrefab = prefab;
            refund.m_worldLevel = (byte)Game.m_worldLevel;
            if (data.GetInt(ZDOVars.s_cheated, 0) == 2) refund.m_cheated = true;
            var drop = center;
            float height;
            if (ZoneSystem.instance && ZoneSystem.instance.GetGroundHeight(drop, out height) && height > drop.y)
                drop.y = height;
            ItemDrop.DropItem(refund, Cost, drop + Vector3.up * 0.35f, Quaternion.identity);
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

        private static void ReleaseGold()
        {
            if (!gold) return;
            Object.Destroy(gold);
            gold = null;
        }

        private void OnDestroy()
        {
            Loaded.Remove(this);
            if (Loaded.Count == 0) ReleaseGold();
        }

        [HarmonyPrefix, HarmonyPatch(typeof(ZNetScene), "OnDestroy")]
        private static void ClearWorld(ZNetScene __instance)
        {
            if (ZNetScene.instance && !ReferenceEquals(ZNetScene.instance, __instance)) return;
            Loaded.Clear();
            ReleaseGold();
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
                if (!patch) continue;
                float x = patch.center.x - target.x, z = patch.center.z - target.z;
                if (x*x + z*z >= 0.25f || System.Math.Abs(patch.center.y - target.y) > 1f) continue;
                ___m_placementStatus = Player.PlacementStatus.MoreSpace;
                ___m_placementGhost.GetComponent<Piece>().SetInvalidPlacementHeightlight(true);
                return;
            }
        }
    }
}
