using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    internal struct NeckDropState
    {
        internal bool Active;
        internal CharacterDrop.Drop Drop;
        internal float Chance;
        internal int Min, Max, Level, ChancePct, MaxRoll;
    }

    [HarmonyPatch]
    internal static class NeckDrop
    {
        [HarmonyPrefix, HarmonyPatch(typeof(CharacterDrop), "GenerateDropList")]
        internal static void Boost(CharacterDrop __instance, List<CharacterDrop.Drop> ___m_drops,
            Character ___m_character, out NeckDropState __state)
        {
            __state = default(NeckDropState);
            if (!FeatureHandshake.NeckDropAllowed || !__instance || ___m_drops == null ||
                Utils.GetPrefabName(__instance.gameObject) != "Neck") return;

            // Boost the primary NeckTail drop entry while Record sums all NeckTail outputs.
            var drop = ___m_drops.Find(IsTail);
            if (drop == null) return;
            __state = new NeckDropState {
                Active = true, Drop = drop, Chance = drop.m_chance,
                Min = drop.m_amountMin, Max = drop.m_amountMax,
                Level = ___m_character ? ___m_character.GetLevel() : 1
            };
            ApplyBoost(drop, ScalesFloat(drop), ref __state);
        }

        private static void ApplyBoost(CharacterDrop.Drop drop, bool floatScaled, ref NeckDropState state)
        {
            // Effective drop chance is guaranteed 100% because GenerateDropList rolls once per entry.
            drop.m_chance = float.IsNaN(drop.m_chance) || drop.m_chance < 1f ? 1f : drop.m_chance;
            drop.m_amountMin = System.Math.Max(drop.m_amountMin, 1);
            // Game.ScaleDrops uses exclusive int Random.Range at 1x, but inclusive float Random.Range otherwise.
            drop.m_amountMax = System.Math.Max(drop.m_amountMax, floatScaled ? 2 : 3);
            state.ChancePct = 100;
            state.MaxRoll = floatScaled
                ? System.Math.Max(drop.m_amountMin, drop.m_amountMax)
                : System.Math.Max(drop.m_amountMin, drop.m_amountMax - 1);
        }

        private static bool ScalesFloat(CharacterDrop.Drop drop)
        {
            if (drop.m_dontScale || Game.m_resourceRate == 1f) return false;
            var item = drop.m_prefab.GetComponent<ItemDrop>();
            if (!item || item.m_itemData == null || item.m_itemData.m_shared == null) return false;
            var game = Game.instance;
            return !game || game.m_nonScaledDropTypes == null ||
                !game.m_nonScaledDropTypes.Contains(item.m_itemData.m_shared.m_itemType);
        }

        private static bool IsTail(CharacterDrop.Drop drop)
        {
            return drop != null && drop.m_prefab && drop.m_prefab.name == "NeckTail";
        }

        [HarmonyPostfix, HarmonyPatch(typeof(CharacterDrop), "GenerateDropList")]
        internal static void Record(List<KeyValuePair<GameObject, int>> __result, NeckDropState __state,
            bool __runOriginal)
        {
            if (!__state.Active || !__runOriginal) return;
            int tails = 0;
            if (__result != null)
                foreach (var item in __result)
                    if (item.Key && item.Key.name == "NeckTail") tails += item.Value;
            Diagnostics.Event(DiagEvent.NeckDropBoost, __state.Level, tails, __state.ChancePct, __state.MaxRoll);
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(CharacterDrop), "GenerateDropList")]
        internal static void Restore(NeckDropState __state)
        {
            if (!__state.Active || __state.Drop == null) return;
            __state.Drop.m_chance = __state.Chance;
            __state.Drop.m_amountMin = __state.Min;
            __state.Drop.m_amountMax = __state.Max;
        }
    }
}
