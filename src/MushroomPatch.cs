using System.Collections.Generic;
using HarmonyLib;
using System.Reflection.Emit;
using UnityEngine;

namespace ValheimQoL
{
    // Cloned only into the cultivator preview, never into a network object.
    internal sealed class MushroomPreview : MonoBehaviour
    {
        // Instantiate copies only serialized fields from the recipe to the ghost.
        [SerializeField] internal float Spacing = 0.5f;
    }

    [HarmonyPatch]
    internal sealed class MushroomPatch : MonoBehaviour
    {
        internal const int Minutes = 60;
        internal const int Cost = 3;
        private const string Uproot = "ValheimQoL_Uproot";
        private enum UprootReason { Ok, NoOwner, NotAllowed, NotCultivator, TagMismatch, MissingItem }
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
        // A remote owner accepts by destroying the crop. Charge only within this time.
        private const float DebtSeconds = 5f;
        private ZNetView view;
        private bool removed, requestedDebt;
        private float requestedAt;
        private int cropTag = Planted;
        private int refundCost = Cost;
        private float spacing = 0.5f;
        private static readonly int Planted = "avidianity.valheim.mushroom".GetStableHashCode();
        // Kept with the crop, so turning build costs back on never pays out a free one.
        private static readonly int PlantedFree = "avidianity.valheim.free".GetStableHashCode();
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

        // 0 wild, 1 mushroom, 2 berry, 3 other planted pickable.
        internal static int CropKind(ZDO data)
        {
            if (data.GetBool(Planted, false)) return 1;
            if (data.GetBool(Planting.PlantedBerry, false)) return 2;
            return data.GetBool(Planting.PlantedPickable, false) ? 3 : 0;
        }

        private static bool FreeBuild()
        {
            return ZoneSystem.instance && ZoneSystem.instance.GetGlobalKey(GlobalKeys.NoBuildCost);
        }

        internal static Pickable MarkPlantedCrop(ZNetView view, System.Func<int, bool> matches, int tag, int minutes)
        {
            if (!view || !view.IsValid()) return null;
            int prefab = view.GetZDO().GetPrefab();
            if (!matches(prefab)) return null;
            var crop = view.GetComponent<Pickable>();
            if (!view.IsOwner() || !crop)
            {
                Diagnostics.Event(DiagEvent.CropTagFailed, prefab, view.IsOwner() ? 2 : 1);
                return null;
            }
            view.GetZDO().Set(tag, true);
            if (FreeBuild()) view.GetZDO().Set(PlantedFree, true);
            if (minutes > 0) crop.m_respawnTimeMinutes = minutes;
            return crop;
        }

        internal static bool RestorePlantedCrop(Pickable crop, ZNetView view, System.Func<int, bool> matches,
            int tag, int minutes)
        {
            if (!FeatureHandshake.PlantingAllowed || !crop || !view || !view.IsValid()) return false;
            var data = view.GetZDO();
            if (!matches(data.GetPrefab()) || !data.GetBool(tag, false)) return false;
            if (minutes > 0) crop.m_respawnTimeMinutes = minutes;
            return true;
        }

        internal static void StartPlantedTimer(Pickable crop, ZNetView view)
        {
            // Vanilla destroys a picked crop that never regrows.
            if (crop.m_respawnTimeMinutes <= 0f) return;
            // A full refund plus an instant first harvest would produce free
            // crops on every replant. Start the native timer only once,
            // and sync m_pickedTime so UpdateRespawn does not overwrite it.
            SetPicked(crop, true);
            if (PickedTime != null && view && view.IsValid())
                PickedTime.SetValue(crop, view.GetZDO().GetLong(ZDOVars.s_pickedTime, 0L));
        }

        internal static void Attach(Pickable crop, ZNetView view, int cropTag, int cost, float radius, bool ring)
        {
            if (crop.GetComponent<MushroomPatch>()) return;
            var patch = crop.gameObject.AddComponent<MushroomPatch>();
            patch.cropTag = cropTag;
            patch.refundCost = cost;
            patch.spacing = radius;
            patch.center = crop.transform.position;
            patch.view = view;
            patch.view.Register(Uproot, patch.Request);
            if (Application.isBatchMode) return;
            Loaded.Add(patch);
            if (ring) patch.DrawRing();
        }

        // Only the placing player can stamp the newly created vanilla pickable.
        internal static void Mark(ZNetView view)
        {
            var crop = MarkPlantedCrop(view, IsMushroom, Planted, Minutes);
            if (!crop) return;
            StartPlantedTimer(crop, view);
            Attach(crop, view, Planted, Cost, 0.5f, true);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Pickable), "Awake")]
        private static void Restore(Pickable __instance, ZNetView ___m_nview)
        {
            if (RestorePlantedCrop(__instance, ___m_nview, IsMushroom, Planted, Minutes))
            {
                Attach(__instance, ___m_nview, Planted, Cost, 0.5f, true);
                return;
            }
            if (RestorePlantedCrop(__instance, ___m_nview, Planting.IsOtherPickable, Planting.PlantedPickable, 0))
                Attach(__instance, ___m_nview, Planting.PlantedPickable, Planting.PickableCost, 0.5f, false);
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

        // Call before the object is destroyed, while it still has a ZDO.
        private void Report(UprootReason reason, bool remote, int refunded = 0)
        {
            Diagnostics.Event(DiagEvent.UprootResult, view.GetZDO().GetPrefab(), (int)reason, remote ? 1 : 0, refunded);
        }

        private void Deny(UprootReason reason, bool remote)
        {
            Diagnostics.Count(DiagEvent.UprootDenied);
            Report(reason, remote);
        }

        private static bool IsRemote(Player player)
        {
            return !ReferenceEquals(player, Player.m_localPlayer);
        }

        private static void TryUproot(MushroomPatch target, Player player)
        {
            if (target.view.IsOwner())
            {
                // Ownership may arrive after a request. Charge only once.
                target.requestedDebt = false;
                if (target.Remove(player)) AddRemoveDebt(player);
            }
            else if (!target.view.HasOwner()) target.Deny(UprootReason.NoOwner, false);
            else if (!target.Allowed(player)) target.Deny(UprootReason.NotAllowed, false);
            else target.RequestUproot();
        }

        private void RequestUproot()
        {
            requestedDebt = true;
            requestedAt = Time.time;
            view.InvokeRPC(Uproot);
        }

        // The crop vanishing soon after a request means the owner accepted it.
        private void ChargeRequest()
        {
            if (!requestedDebt) return;
            requestedDebt = false;
            var player = Player.m_localPlayer;
            if (Time.time - requestedAt > DebtSeconds || !player || !ZNetScene.instance || !ZNetScene.instance.enabled)
                return;
            if (Vector3.Distance(player.transform.position, center) <= player.m_maxPlaceDistance + 5f)
                AddRemoveDebt(player);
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
            if (!view || !view.IsValid() || removed || sender == 0) return;
            if (!view.IsOwner())
            {
                // Ownership moved while the request was in transit.
                Report(UprootReason.NoOwner, true);
                return;
            }
            var player = BuildChests.Requester(sender);
            var avatar = player ? player.GetComponent<ZNetView>() : null;
            if (avatar && avatar.IsValid() && avatar.GetZDO().GetInt(ZDOVars.s_rightItem, 0) == Cultivator)
                Remove(player);
            else Deny(UprootReason.NotCultivator, true);
        }

        private bool MatchesTag(int prefab)
        {
            if (cropTag == Planted) return IsMushroom(prefab);
            if (cropTag == Planting.PlantedBerry) return Planting.IsBerry(prefab);
            return cropTag == Planting.PlantedPickable && Planting.IsOtherPickable(prefab);
        }

        private bool CanRemove(Player player, out ZDO data)
        {
            data = view.GetZDO();
            bool tagged = data.GetBool(cropTag, false) && MatchesTag(data.GetPrefab());
            if (tagged && Allowed(player)) return true;
            Deny(tagged ? UprootReason.NotAllowed : UprootReason.TagMismatch, IsRemote(player));
            return false;
        }

        private bool Remove(Player player)
        {
            if (removed || !view || !view.IsValid() || !view.IsOwner()) return false;
            ZDO data;
            if (!CanRemove(player, out data)) return false;
            var prefab = GetComponent<Pickable>().m_itemPrefab;
            var item = prefab ? prefab.GetComponent<ItemDrop>() : null;
            if (!item || !ZNetScene.instance)
            {
                Report(UprootReason.MissingItem, IsRemote(player));
                return false;
            }
            // Only the current owner issues a single world drop, even for
            // simultaneous requests. Invalidate the tag before spawning it.
            removed = true;
            data.Set(cropTag, false);
            Report(UprootReason.Ok, IsRemote(player), DropRefund(item, prefab, data));
            ZNetScene.instance.Destroy(gameObject);
            Diagnostics.Count(DiagEvent.PatchUprooted);
            return true;
        }

        private int DropRefund(ItemDrop item, GameObject prefab, ZDO data)
        {
            if (data.GetBool(PlantedFree, false) || FreeBuild()) return 0;
            var refund = item.m_itemData.Clone();
            refund.m_dropPrefab = prefab;
            refund.m_worldLevel = (byte)Game.m_worldLevel;
            if (data.GetInt(ZDOVars.s_cheated, 0) == 2) refund.m_cheated = true;
            var drop = center;
            float height;
            if (ZoneSystem.instance && ZoneSystem.instance.GetGroundHeight(drop, out height) && height > drop.y)
                drop.y = height;
            ItemDrop.DropItem(refund, refundCost, drop + Vector3.up * 0.35f, Quaternion.identity);
            return refundCost;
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
            ChargeRequest();
            Loaded.Remove(this);
            if (Loaded.Count == 0) ReleaseGold();
        }

        [HarmonyPrefix, HarmonyPatch(typeof(ZNetScene), "Shutdown")]
        private static void ShutdownWorld(ZNetScene __instance) { ClearWorld(__instance); }

        [HarmonyPrefix, HarmonyPatch(typeof(ZNetScene), "OnDestroy")]
        private static void ClearWorld(ZNetScene __instance)
        {
            if (ZNetScene.instance && !ReferenceEquals(ZNetScene.instance, __instance)) return;
            // Leaving the world destroys every crop. That is not an uproot.
            foreach (var patch in Loaded) if (patch) patch.requestedDebt = false;
            Loaded.Clear();
            ReleaseGold();
        }

        // TryPlacePiece refreshes this status immediately before checking permission.
        [HarmonyPostfix, HarmonyPatch(typeof(Player), "UpdatePlacementGhost")]
        private static void CheckSpacing(GameObject ___m_placementGhost, ref Player.PlacementStatus ___m_placementStatus)
        {
            var preview = ___m_placementGhost ? ___m_placementGhost.GetComponent<MushroomPreview>() : null;
            if (Loaded.Count == 0 || ___m_placementStatus != Player.PlacementStatus.Valid || !preview) return;
            var target = ___m_placementGhost.transform.position;
            foreach (var patch in Loaded)
            {
                if (!patch) continue;
                float min = System.Math.Max(preview.Spacing, patch.spacing);
                float x = patch.center.x - target.x, z = patch.center.z - target.z;
                if (x * x + z * z >= min * min || System.Math.Abs(patch.center.y - target.y) > 1f) continue;
                ___m_placementStatus = Player.PlacementStatus.MoreSpace;
                ___m_placementGhost.GetComponent<Piece>().SetInvalidPlacementHeightlight(true);
                return;
            }
        }
    }
}
