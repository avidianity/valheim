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
        internal int Min, Max, Level;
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

            var drop = ___m_drops.Find(IsTail);
            if (drop == null) return;
            __state = new NeckDropState {
                Active = true, Drop = drop, Chance = drop.m_chance,
                Min = drop.m_amountMin, Max = drop.m_amountMax,
                Level = ___m_character ? ___m_character.GetLevel() : 1
            };
            drop.m_chance = System.Math.Max(drop.m_chance, 1f);
            drop.m_amountMin = System.Math.Max(drop.m_amountMin, 1);
            // The game's integer roll excludes the upper bound.
            drop.m_amountMax = System.Math.Max(drop.m_amountMax, 3);
        }

        private static bool IsTail(CharacterDrop.Drop drop)
        {
            return drop != null && drop.m_prefab && drop.m_prefab.name == "NeckTail";
        }

        [HarmonyPostfix, HarmonyPatch(typeof(CharacterDrop), "GenerateDropList")]
        internal static void Record(List<KeyValuePair<GameObject, int>> __result, NeckDropState __state)
        {
            if (!__state.Active) return;
            int tails = 0;
            if (__result != null)
                foreach (var item in __result)
                    if (item.Key && item.Key.name == "NeckTail") tails += item.Value;
            Diagnostics.Event(DiagEvent.NeckDropBoost, __state.Level, tails, 100, 2);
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
