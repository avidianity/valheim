using System;
using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    // Read before vanilla runs. Picking can destroy the object and resets its timer.
    internal struct HarvestProbe
    {
        internal bool Ready;
        internal int Prefab, Minutes, Kind;
    }

    [HarmonyPatch]
    internal static class FarmingTelemetry
    {
        private const int Succeeded = 1, ModRecipe = 2, Failed = 4;
        private static readonly Func<Plant, float> GrowTime = (Func<Plant, float>)Delegate.CreateDelegate(
            typeof(Func<Plant, float>), AccessTools.Method(typeof(Plant), "GetGrowTime"));

        private static bool Owned(ZNetView view)
        {
            return view && view.IsValid() && view.IsOwner();
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(Player), "TryPlacePiece")]
        private static void AfterPlanting(Player __instance, Piece __0, Player.PlacementStatus ___m_placementStatus,
            bool __result, Exception __exception)
        {
            if (!__0) return;
            bool mod = Planting.IsModRecipe(__0.gameObject);
            if (!mod && !__0.GetComponent<Plant>()) return;
            int flags = (__result ? Succeeded : 0) | (mod ? ModRecipe : 0) | (__exception != null ? Failed : 0);
            Diagnostics.Event(DiagEvent.PlantResult, Planting.OriginalPrefabHash(__0.gameObject),
                (int)___m_placementStatus, flags, (int)__instance.GetCurrentBiome());
        }

        // Use the saved time. Vanilla does not refresh m_pickedTime after a harvest,
        // and saves 1 when the crop should be ready at once.
        private static int MinutesSincePicked(ZDO data)
        {
            long picked = data.GetLong(ZDOVars.s_pickedTime, 0L);
            if (picked <= 1L || !ZNet.instance) return 0;
            double minutes = TimeSpan.FromTicks(ZNet.instance.GetTime().Ticks - picked).TotalMinutes;
            return (int)Math.Max(0d, Math.Min(int.MaxValue, minutes));
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Pickable), "RPC_Pick")]
        private static void BeforePick(ZNetView ___m_nview, bool ___m_picked, out HarvestProbe __state)
        {
            __state = new HarvestProbe();
            if (___m_picked || !Owned(___m_nview)) return;
            var data = ___m_nview.GetZDO();
            __state.Ready = true;
            __state.Prefab = data.GetPrefab();
            __state.Minutes = MinutesSincePicked(data);
            __state.Kind = MushroomPatch.CropKind(data);
        }

        // Vanilla handles its own RPC_SetPicked broadcast before RPC_Pick returns.
        [HarmonyPostfix, HarmonyPatch(typeof(Pickable), "RPC_Pick")]
        private static void AfterPick(int __1, bool ___m_picked, HarvestProbe __state)
        {
            if (!__state.Ready || !___m_picked) return;
            Diagnostics.Event(DiagEvent.CropHarvest, __state.Prefab, __1, __state.Minutes, __state.Kind);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Pickable), "RPC_SetPicked")]
        private static void BeforeRegrow(Pickable __instance, bool __1, ZNetView ___m_nview, bool ___m_picked)
        {
            if (__1 || !___m_picked || !Owned(___m_nview)) return;
            var data = ___m_nview.GetZDO();
            Diagnostics.Event(DiagEvent.CropRegrown, data.GetPrefab(), MinutesSincePicked(data),
                (int)Mathf.Round(__instance.m_respawnTimeMinutes), MushroomPatch.CropKind(data));
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Plant), "UpdateHealth")]
        private static void BeforeHealth(Plant.Status ___m_status, out Plant.Status __state)
        {
            __state = ___m_status;
        }

        // Status is not saved, so a stunted plant reports again after its area reloads.
        [HarmonyPostfix, HarmonyPatch(typeof(Plant), "UpdateHealth")]
        private static void AfterHealth(Plant __instance, double __0, ZNetView ___m_nview, Plant.Status ___m_status,
            Plant.Status __state)
        {
            if (___m_status == __state || ___m_status == Plant.Status.Healthy || !Owned(___m_nview)) return;
            Diagnostics.Event(DiagEvent.CropStunted, ___m_nview.GetZDO().GetPrefab(), (int)___m_status,
                (int)Math.Max(0d, Math.Min(int.MaxValue, __0)), (int)Mathf.Round(GrowTime(__instance)));
        }
    }
}
