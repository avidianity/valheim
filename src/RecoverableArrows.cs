using System;
using System.Runtime.CompilerServices;
using HarmonyLib;
using UnityEngine;
using Item = ItemDrop.ItemData;

namespace ValheimQoL
{
    [HarmonyPatch]
    internal static class RecoverableArrows
    {
        internal enum Surface { None, Ground, Wood, Creature, Water, Stone }

        private struct HitState
        {
            internal bool Tracked;
            internal bool Target;
            internal Item Ammo;
            internal Surface Surface;
        }

        private const string ArrowAmmo = "$ammo_arrows";
        private const string BoltAmmo = "$ammo_bolts";
        private const float MaxWadingDepth = 1.5f;
        private static readonly ConditionalWeakTable<Attack, Item> PendingByAttack =
            new ConditionalWeakTable<Attack, Item>();
        private static readonly ConditionalWeakTable<Projectile, Item> Tracked =
            new ConditionalWeakTable<Projectile, Item>();
        [ThreadStatic] private static Item firing;

        internal static float Chance(Surface surface)
        {
            switch (surface)
            {
                case Surface.Ground: return 0.90f;
                case Surface.Wood: return 0.80f;
                case Surface.Creature: return 0.60f;
                case Surface.Water: return 0.50f;
                case Surface.Stone: return 0.25f;
                default: return 0f;
            }
        }

        private static bool EligibleAmmo(Item ammo)
        {
            return ammo != null && ammo.m_dropPrefab &&
                ammo.m_shared.m_itemType == Item.ItemType.Ammo &&
                (ammo.m_shared.m_ammoType == ArrowAmmo || ammo.m_shared.m_ammoType == BoltAmmo) &&
                ammo.m_dropPrefab.name != "ArrowFire";
        }

        private static Item Sanitize(Item ammo)
        {
            var copy = ammo.Clone();
            copy.m_equipped = false;
            copy.m_stack = 1;
            copy.m_gridPos = Vector2i.zero;
            return copy;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Attack), "UseAmmo")]
        private static void RecordAmmo(Attack __instance, Item __0, Humanoid ___m_character, bool __result)
        {
            if (!__result || Application.isBatchMode || !FeatureHandshake.RecoverableArrowsAllowed) return;
            var local = Player.m_localPlayer;
            if (!local || ___m_character != local || !EligibleAmmo(__0)) return;
            PendingByAttack.Remove(__instance);
            PendingByAttack.Add(__instance, Sanitize(__0));
        }

        private struct BurstState
        {
            internal bool Entered;
            internal Item Previous;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Attack), "FireProjectileBurst")]
        private static void BeginBurst(Attack __instance, out BurstState __state)
        {
            __state = new BurstState { Entered = true, Previous = firing };
            firing = null;
            Item ammo;
            if (!PendingByAttack.TryGetValue(__instance, out ammo)) return;
            PendingByAttack.Remove(__instance);
            firing = ammo;
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(Attack), "FireProjectileBurst")]
        private static void EndBurst(BurstState __state)
        {
            if (__state.Entered) firing = __state.Previous;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Projectile), "Setup")]
        private static void TrackPrimary(Projectile __instance)
        {
            if (firing == null || !__instance || __instance.m_respawnItemOnHit ||
                __instance.m_spawnItem != null ||
                (__instance.m_type & (ProjectileType.Arrow | ProjectileType.Bolt)) == 0) return;
            var ammo = firing;
            firing = null;
            Tracked.Remove(__instance);
            Tracked.Add(__instance, ammo);
        }

        private static bool CanTrackHit(Projectile projectile, ZNetView view, Character owner, bool didHit, out Item ammo)
        {
            ammo = null;
            if (Application.isBatchMode || !FeatureHandshake.RecoverableArrowsAllowed || didHit ||
                !view || !view.IsValid() || !view.IsOwner()) return false;
            var local = Player.m_localPlayer;
            return local && owner == local && Tracked.TryGetValue(projectile, out ammo);
        }

        private static int IsBolt(Item ammo)
        {
            return ammo.m_shared.m_ammoType == BoltAmmo ? 1 : 0;
        }

        private static int SurfaceBucket(Surface surface)
        {
            if (surface == Surface.Creature) return 1;
            return surface == Surface.Water ? 2 : 0;
        }

        // Classify the hit before IDestructible.Damage can synchronously
        // deactivate a felled TreeBase or shattered MineRock.
        [HarmonyPrefix, HarmonyPatch(typeof(Projectile), "OnHit")]
        private static void BeforeHit(Projectile __instance, Collider __0, Vector3 __1, bool __2,
            ZNetView ___m_nview, Character ___m_owner, bool ___m_didHit, out HitState __state)
        {
            __state = default(HitState);
            Item ammo;
            if (!CanTrackHit(__instance, ___m_nview, ___m_owner, ___m_didHit, out ammo)) return;
            try
            {
                bool target = __0 && __0.GetComponent<IHitProjectile>() != null;
                var surface = target ? Surface.None : Classify(__0, __1, __2);
                __state = new HitState { Tracked = true, Target = target, Ammo = ammo, Surface = surface };
            }
            catch (Exception error)
            {
                Diagnostics.Event(DiagEvent.ArrowRecoveryFailure, 1, (int)Surface.None, IsBolt(ammo), 0);
                Plugin.Log.LogError(error);
            }
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Projectile), "OnHit")]
        private static void AfterHit(Projectile __instance, Vector3 __1, Vector3 __3,
            ZNetView ___m_nview, Vector3 ___m_vel, bool ___m_didHit, HitState __state)
        {
            if (!__state.Tracked) return;
            if (!___m_didHit)
            {
                if (__state.Target) Tracked.Remove(__instance);
                return;
            }
            Tracked.Remove(__instance);
            try { Recover(__instance, __state, __1, __3, ___m_vel, ___m_nview, UnityEngine.Random.value); }
            catch (Exception error)
            {
                Diagnostics.Event(DiagEvent.ArrowRecoveryFailure, 2, (int)__state.Surface, IsBolt(__state.Ammo), 0);
                Plugin.Log.LogError(error);
            }
        }

        private static Surface Classify(Collider collider, Vector3 hitPoint, bool water)
        {
            if (!collider && !water) return Surface.None;
            bool inWater;
            if (IsLethalLiquid(hitPoint, water, out inWater)) return Surface.None;
            var hit = collider ? Projectile.FindHitObject(collider) : null;
            if (hit && hit.GetComponent<Character>()) return Surface.Creature;
            return inWater ? Surface.Water : ClassifySolid(hit, hitPoint);
        }

        private static Surface ClassifySolid(GameObject hit, Vector3 hitPoint)
        {
            if (!hit) return Surface.Stone;
            if (hit.GetComponent<Heightmap>()) return IsExteriorLava(hitPoint) ? Surface.None : Surface.Ground;
            return ClassifyStructure(hit);
        }

        private static bool IsLethalLiquid(Vector3 hitPoint, bool water, out bool inShallowWater)
        {
            inShallowWater = false;
            if (Floating.GetLiquidLevel(hitPoint, 1f, LiquidType.Tar) > hitPoint.y) return true;
            float waterLevel = Floating.GetLiquidLevel(hitPoint, 1f, LiquidType.Water);
            if (!water && waterLevel <= hitPoint.y) return false;
            if (IsShallowWater(hitPoint, waterLevel)) { inShallowWater = true; return false; }
            return true;
        }

        private static bool IsShallowWater(Vector3 hitPoint, float waterLevel)
        {
            if (Character.InInterior(hitPoint)) return waterLevel - hitPoint.y <= MaxWadingDepth;
            float groundHeight;
            return ZoneSystem.instance && ZoneSystem.instance.GetGroundHeight(hitPoint, out groundHeight) &&
                waterLevel - groundHeight <= MaxWadingDepth;
        }

        private static bool IsExteriorLava(Vector3 hitPoint)
        {
            return !Character.InInterior(hitPoint) && ZoneSystem.instance &&
                ZoneSystem.instance.IsLava(hitPoint, false);
        }

        private static Surface ClassifyStructure(GameObject hit)
        {
            if (hit.GetComponent<TreeBase>() || hit.GetComponent<TreeLog>()) return Surface.Wood;
            var destructible = hit.GetComponent<Destructible>();
            if (destructible && destructible.m_destructibleType == DestructibleType.Tree) return Surface.Wood;
            var piece = hit.GetComponent<WearNTear>();
            if (piece && IsWood(piece.m_materialType)) return Surface.Wood;
            return Surface.Stone;
        }

        private static bool IsWood(WearNTear.MaterialType material)
        {
            return material == WearNTear.MaterialType.Wood ||
                material == WearNTear.MaterialType.HardWood ||
                material == WearNTear.MaterialType.Timberwood;
        }

        private static Vector3 SpawnPosition(Vector3 hitPoint, Vector3 normal, Vector3 velocity)
        {
            Vector3 offset = normal.sqrMagnitude > 1e-4f && Vector3.Dot(normal, velocity) <= 0f
                ? normal.normalized
                : velocity.sqrMagnitude > 1e-4f ? -velocity.normalized : Vector3.up;
            Vector3 pos = hitPoint + offset * 0.15f;
            float height;
            if (!Character.InInterior(pos) && ZoneSystem.instance &&
                ZoneSystem.instance.GetGroundHeight(pos, out height) && height > pos.y)
                pos.y = height + 0.1f;
            return pos;
        }

        private static bool CanDrop(Item ammo)
        {
            return ZNetScene.instance && ZDOMan.instance != null && ZNet.instance && ObjectDB.instance &&
                ammo != null && ammo.m_dropPrefab && ammo.m_dropPrefab.GetComponent<ItemDrop>();
        }

        private static void Recover(Projectile projectile, HitState state, Vector3 hitPoint, Vector3 normal,
            Vector3 velocity, ZNetView view, float roll)
        {
            float chance = Chance(state.Surface);
            if (chance <= 0f || roll >= chance)
            {
                Diagnostics.Count(DiagEvent.ArrowBroken);
                Diagnostics.Tally(DiagEvent.ArrowSurfaceSummary, 3);
                return;
            }
            if (!CanDrop(state.Ammo))
            {
                Diagnostics.Event(DiagEvent.ArrowRecoveryFailure, 3, (int)state.Surface, IsBolt(state.Ammo), 0);
                return;
            }
            var pos = SpawnPosition(hitPoint, normal, velocity);
            var rot = Quaternion.Euler(0f, UnityEngine.Random.Range(0f, 360f), 0f);
            if (!ItemDrop.DropItem(state.Ammo, 1, pos, rot))
            {
                Diagnostics.Event(DiagEvent.ArrowRecoveryFailure, 4, (int)state.Surface, IsBolt(state.Ammo), 0);
                return;
            }
            if (view && view.IsValid()) ZNetScene.instance.Destroy(projectile.gameObject);
            Diagnostics.Count(DiagEvent.ArrowRecovered);
            Diagnostics.Tally(DiagEvent.ArrowSurfaceSummary, SurfaceBucket(state.Surface));
        }
    }
}
