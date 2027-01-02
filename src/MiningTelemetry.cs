using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    // Read before vanilla runs. Destroying an object detaches its ZDO.
    internal struct HitProbe
    {
        internal bool Live, TooHard, Collapse, LocalAttacker;
        internal int Prefab, Tier, MinTier, HealthKey;
    }

    // Counts each resource hit once, on the peer that owns the object.
    [HarmonyPatch]
    internal static class MiningTelemetry
    {
        private const int Rock = 0, Tree = 1, Other = 2, TooHard = 3;
        private const int NoArea = -1;
        // MineRock stores each area under a text key. Hash the keys once.
        private static readonly int[] AreaKeys = BuildAreaKeys(256);
        // MineRock5 keeps health in a private list of a private type.
        private static System.Reflection.FieldInfo veinAreas =
            AccessTools.Field(typeof(MineRock5), "m_hitAreas");
        private static readonly System.Reflection.FieldInfo VeinHealth =
            AccessTools.Field(AccessTools.Inner(typeof(MineRock5), "HitArea"), "m_health");
        private static Player carrier;
        private static bool encumbered;

        private static int[] BuildAreaKeys(int count)
        {
            var keys = new int[count];
            for (int i = 0; i < count; i++) keys[i] = ("Health" + i).GetStableHashCode();
            return keys;
        }

        // A missing health value means undamaged.
        private static bool HasHealth(ZNetView view, int key)
        {
            return view.IsValid() && view.GetZDO().GetFloat(key, 1f) > 0f;
        }

        // Vanilla ignores hits on missing or already broken areas.
        private static bool IntactArea(MineRock5 vein, int index)
        {
            if (veinAreas == null || VeinHealth == null) return false;
            try
            {
                var areas = veinAreas.GetValue(vein) as System.Collections.IList;
                if (areas == null || index < 0 || index >= areas.Count) return false;
                return areas[index] != null && (float)VeinHealth.GetValue(areas[index]) > 0f;
            }
            catch (System.Exception)
            {
                veinAreas = null;
                return false;
            }
        }

        private static bool FromLocalPlayer(HitData hit)
        {
            return Player.m_localPlayer && hit.m_attacker == Player.m_localPlayer.GetZDOID();
        }

        // Vanilla lets tier zero trees ignore world level, but not rocks or destructibles.
        private static HitProbe Begin(ZNetView view, HitData hit, int minTier, bool tierZero, int healthKey)
        {
            var probe = new HitProbe();
            if (!Diagnostics.Allows(DiagEvent.ToolTooWeak) || hit == null) return probe;
            if (!view || !view.IsOwner() || !HasHealth(view, healthKey)) return probe;
            probe.Live = true;
            probe.TooHard = !hit.CheckToolTier(minTier, tierZero);
            probe.Collapse = hit.m_hitType == HitData.HitType.Structural;
            probe.LocalAttacker = FromLocalPlayer(hit);
            probe.Prefab = view.GetZDO().GetPrefab();
            probe.Tier = hit.m_toolTier;
            probe.MinTier = minTier;
            probe.HealthKey = healthKey;
            return probe;
        }

        private static void Finish(HitProbe probe, int kind, int area, bool destroyed)
        {
            if (!probe.Live) return;
            if (probe.TooHard)
            {
                Diagnostics.Tally(DiagEvent.ResourceHit, TooHard);
                Diagnostics.Event(DiagEvent.ToolTooWeak, probe.Prefab, probe.Tier, probe.MinTier,
                    probe.LocalAttacker ? 1 : 0);
                return;
            }
            // Unsupported rock areas break through a fake hit. Nobody swung a tool.
            if (!probe.Collapse) Diagnostics.Tally(DiagEvent.ResourceHit, kind);
            if (destroyed)
                Diagnostics.Event(DiagEvent.ResourceDestroyed, probe.Prefab, probe.Tier, probe.MinTier, area);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(MineRock), "RPC_Hit")]
        private static void BeforeRock(MineRock __instance, ZNetView ___m_nview, Collider[] ___m_hitAreas,
            HitData __1, int __2, out HitProbe __state)
        {
            bool known = __2 >= 0 && __2 < AreaKeys.Length &&
                ___m_hitAreas != null && __2 < ___m_hitAreas.Length && ___m_hitAreas[__2];
            __state = Begin(___m_nview, known ? __1 : null, __instance.m_minToolTier, false, known ? AreaKeys[__2] : 0);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(MineRock), "RPC_Hit")]
        private static void AfterRock(ZNetView ___m_nview, int __2, HitProbe __state)
        {
            Finish(__state, Rock, __2, __state.Live && !HasHealth(___m_nview, __state.HealthKey));
        }

        [HarmonyPrefix, HarmonyPatch(typeof(MineRock5), "DamageArea")]
        private static void BeforeVein(MineRock5 __instance, ZNetView ___m_nview, HitData __1, int __0,
            out HitProbe __state)
        {
            __state = new HitProbe();
            if (!Diagnostics.Allows(DiagEvent.ToolTooWeak) || !IntactArea(__instance, __0)) return;
            __state = Begin(___m_nview, __1, __instance.m_minToolTier, false, 0);
        }

        // True only when this hit broke the area.
        [HarmonyPostfix, HarmonyPatch(typeof(MineRock5), "DamageArea")]
        private static void AfterVein(MineRock5 __instance, int __0, bool __result, HitProbe __state)
        {
            if (__state.Live && !__result && !IntactArea(__instance, __0)) return;
            Finish(__state, Rock, __0, __result);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(TreeBase), "RPC_Damage")]
        private static void BeforeTree(TreeBase __instance, ZNetView ___m_nview, HitData __1, out HitProbe __state)
        {
            __state = Begin(___m_nview, __1, __instance.m_minToolTier, true, ZDOVars.s_health);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(TreeBase), "RPC_Damage")]
        private static void AfterTree(ZNetView ___m_nview, HitProbe __state)
        {
            FinishWhole(___m_nview, Tree, __state);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(TreeLog), "RPC_Damage")]
        private static void BeforeLog(TreeLog __instance, ZNetView ___m_nview, HitData __1, out HitProbe __state)
        {
            __state = Begin(___m_nview, __1, __instance.m_minToolTier, true, ZDOVars.s_health);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(TreeLog), "RPC_Damage")]
        private static void AfterLog(ZNetView ___m_nview, HitProbe __state)
        {
            FinishWhole(___m_nview, Tree, __state);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Destructible), "RPC_Damage")]
        private static void BeforeObject(Destructible __instance, ZNetView ___m_nview, HitData __1,
            out HitProbe __state)
        {
            __state = Begin(___m_nview, __1, __instance.m_minToolTier, false, ZDOVars.s_health);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Destructible), "RPC_Damage")]
        private static void AfterObject(ZNetView ___m_nview, HitProbe __state)
        {
            FinishWhole(___m_nview, Other, __state);
        }

        private static void FinishWhole(ZNetView view, int kind, HitProbe probe)
        {
            Finish(probe, kind, NoArea, probe.Live && !HasHealth(view, probe.HealthKey));
        }

        private static bool IsLocal(Humanoid character)
        {
            return Player.m_localPlayer && ReferenceEquals(character, Player.m_localPlayer);
        }

        private static int ItemHash(ItemDrop.ItemData item)
        {
            return (item.m_dropPrefab ? item.m_dropPrefab.name : item.m_shared.m_name).GetStableHashCode();
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Attack), "DoMeleeAttack")]
        private static void BeforeSwing(Humanoid ___m_character, ItemDrop.ItemData ___m_weapon, out bool __state)
        {
            __state = ___m_weapon != null && ___m_weapon.m_durability > 0f && IsLocal(___m_character);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Attack), "DoMeleeAttack")]
        private static void AfterSwing(ItemDrop.ItemData ___m_weapon, bool __state)
        {
            if (!__state || ___m_weapon.m_durability > 0f) return;
            Diagnostics.Event(DiagEvent.ToolBroken, ItemHash(___m_weapon), ___m_weapon.m_quality,
                (int)___m_weapon.GetMaxDurability(), (int)___m_weapon.m_shared.m_skillType);
        }

        // Vanilla never gives a player an item whose variant has no icon.
        private static bool HasIcon(ItemDrop.ItemData item)
        {
            var icons = item.m_shared.m_icons;
            return icons != null && icons.Length > 0 && item.m_variant < icons.Length;
        }

        // Pickup also returns false while teleporting, before the pickup delay, for
        // broken items, items already taken and known quest items. Keep only "no room".
        private static bool Refused(Humanoid character, ItemDrop drop, bool delay)
        {
            var item = drop.m_itemData;
            return character.IsTeleporting() || !HasIcon(item) || !drop.CanPickup(delay) ||
                character.GetInventory().ContainsItem(item) ||
                (item.m_shared.m_questItem && character.HaveUniqueKey(item.m_shared.m_name));
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Humanoid), "Pickup")]
        private static void AfterPickup(Humanoid __instance, GameObject __0, bool __2, bool __result)
        {
            if (__result || !IsLocal(__instance) || !__0) return;
            var drop = __0.GetComponent<ItemDrop>();
            if (!drop || Refused(__instance, drop, __2)) return;
            var bag = __instance.GetInventory();
            if (bag.CanAddItem(drop.m_itemData, -1)) return;
            Diagnostics.Event(DiagEvent.PickupBlocked, ItemHash(drop.m_itemData), drop.m_itemData.m_stack,
                bag.GetEmptySlots(), WeightPercent(bag.GetTotalWeight(), Player.m_localPlayer.GetMaxCarryWeight()));
        }

        private static int WeightPercent(float weight, float limit)
        {
            return limit > 0f ? (int)Mathf.Clamp(Mathf.Round(100f * weight / limit), 0f, 999f) : 999;
        }

        // Called several times per frame. Compare first, then read the inventory.
        [HarmonyPostfix, HarmonyPatch(typeof(Player), "IsEncumbered")]
        private static void AfterEncumbered(Player __instance, bool __result)
        {
            if (!ReferenceEquals(__instance, Player.m_localPlayer)) return;
            if (!ReferenceEquals(carrier, __instance))
            {
                carrier = __instance;
                encumbered = false;
            }
            if (encumbered == __result) return;
            encumbered = __result;
            var bag = __instance.GetInventory();
            Diagnostics.Event(DiagEvent.EncumberedChanged, __result ? 1 : 0, (int)Mathf.Round(bag.GetTotalWeight()),
                (int)Mathf.Round(__instance.GetMaxCarryWeight()), bag.GetEmptySlots());
        }

        [HarmonyPostfix, HarmonyPatch(typeof(ZNet), "StopAll")]
        private static void ResetSession()
        {
            carrier = null;
            encumbered = false;
        }
    }
}
