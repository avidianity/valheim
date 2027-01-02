using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    [HarmonyPatch]
    internal static class MassHarvest
    {
        private const float MaxVertical = 3f;
        private const float DebounceSeconds = 0.25f;
        private const float PendingSeconds = 1.5f;
        private const int MaxHarvest = 64;
        private const int PruneBase = 512;

        private static readonly FieldInfo ViewField = AccessTools.Field(typeof(Pickable), "m_nview");
        private static readonly FieldInfo FloatingField = AccessTools.Field(typeof(Pickable), "m_floating");

        private static readonly HashSet<Pickable> Tracked = new HashSet<Pickable>();
        private static readonly Dictionary<Pickable, float> PendingPicks = new Dictionary<Pickable, float>();
        private static readonly List<Pickable> StalePending = new List<Pickable>();
        private static readonly Predicate<Pickable> IsDead = DeadPickable;
        private static readonly List<Candidate> Candidates = new List<Candidate>(MaxHarvest);
        private static readonly IComparer<Candidate> ByDistance = new DistanceComparer();

        private static int pruneAt = PruneBase;
        private static int consumedFrame = -1;
        private static float nextHarvestAt;
        private static KeyCode cachedHintKey = KeyCode.None;
        private static string cachedHint;

        private struct Candidate
        {
            internal Pickable Pickable;
            internal float DistSq;
        }

        private struct ScanQuery
        {
            internal Player Player;
            internal Vector3 Origin;
            internal float RangeSq;
            internal bool SameType;
            internal string TargetItem;
        }

        private sealed class DistanceComparer : IComparer<Candidate>
        {
            public int Compare(Candidate a, Candidate b) { return a.DistSq.CompareTo(b.DistSq); }
        }

        private static bool DeadPickable(Pickable pickable) { return !pickable; }

        private static void PruneDead()
        {
            Tracked.RemoveWhere(IsDead);
            pruneAt = Math.Max(PruneBase, Tracked.Count * 2);
        }

        private static void PrunePending()
        {
            if (PendingPicks.Count == 0) return;
            float now = Time.unscaledTime;
            StalePending.Clear();
            foreach (var entry in PendingPicks)
                if (!entry.Key || now >= entry.Value) StalePending.Add(entry.Key);
            for (int i = 0; i < StalePending.Count; i++) PendingPicks.Remove(StalePending[i]);
            StalePending.Clear();
        }

        private static void ResetState()
        {
            Tracked.Clear();
            PendingPicks.Clear();
            StalePending.Clear();
            Candidates.Clear();
            pruneAt = PruneBase;
            nextHarvestAt = 0f;
            consumedFrame = -1;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Pickable), "Awake")]
        private static void Track(Pickable __instance, ZNetView ___m_nview)
        {
            if (!__instance || !___m_nview || !___m_nview.IsValid()) return;
            if (Tracked.Count >= pruneAt) PruneDead();
            Tracked.Add(__instance);
        }

        // Clear the short in-flight pick guard as soon as the pick/regrow RPC lands.
        [HarmonyPostfix, HarmonyPatch(typeof(Pickable), "SetPicked")]
        private static void ClearPending(Pickable __instance)
        {
            PendingPicks.Remove(__instance);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(ZNetScene), "Shutdown")]
        private static void ShutdownWorld(ZNetScene __instance) { ClearWorld(__instance); }

        [HarmonyPrefix, HarmonyPatch(typeof(ZNetScene), "OnDestroy")]
        private static void ClearWorld(ZNetScene __instance)
        {
            if (__instance && ZNetScene.instance && !ReferenceEquals(ZNetScene.instance, __instance)) return;
            ResetState();
        }

        private static string CachedHint()
        {
            if (cachedHintKey != Plugin.DepositKey)
            {
                cachedHintKey = Plugin.DepositKey;
                cachedHint = "\n[<color=yellow><b>" + cachedHintKey + "</b></color>] Harvest nearby";
            }
            return cachedHint;
        }

        private static bool Harvestable(Pickable pickable)
        {
            if (!pickable || !pickable.m_itemPrefab || pickable.m_aggravateRange > 0f) return false;
            return pickable.m_pickRaiseSkill == Skills.SkillType.Farming || pickable.m_harvestable ||
                string.Equals(pickable.m_itemPrefab.name, "Vineberry", StringComparison.Ordinal);
        }

        private static bool IsPending(Pickable pickable)
        {
            float until;
            if (!PendingPicks.TryGetValue(pickable, out until)) return false;
            if (Time.unscaledTime < until) return true;
            PendingPicks.Remove(pickable);
            return false;
        }

        private static bool CanPrompt(Pickable pickable, ZNetView view, bool picked, int enabled)
        {
            return Harvestable(pickable) && !picked && enabled != 0 && !IsPending(pickable) &&
                view && view.IsValid() && view.HasOwner();
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Pickable), "GetHoverText")]
        private static void HoverHint(Pickable __instance, ZNetView ___m_nview, bool ___m_picked,
            int ___m_enabled, ref string __result)
        {
            if (!Plugin.MassHarvest || Plugin.DepositKey == KeyCode.None || string.IsNullOrEmpty(__result)) return;
            if (!CanPrompt(__instance, ___m_nview, ___m_picked, ___m_enabled)) return;
            __result += CachedHint();
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Player), "StartGuardianPower")]
        private static bool SuppressGuardianPower(Player __instance)
        {
            return __instance != Player.m_localPlayer || consumedFrame != Time.frameCount;
        }

        private static bool UiBlocked(Player player)
        {
            return InventoryGui.IsVisible() || BuildCamera.Active || !Plugin.CameraInputAllowed() || player.IsDead();
        }

        private static ZNetView ReadyView(Pickable pickable)
        {
            if (!Harvestable(pickable) || pickable.GetPicked() || pickable.GetEnabled == 0 || IsPending(pickable))
                return null;
            var view = (ZNetView)ViewField.GetValue(pickable);
            return view && view.IsValid() && view.HasOwner() ? view : null;
        }

        private static bool InTar(Pickable pickable)
        {
            if (!pickable.m_tarPreventsPicking) return false;
            var floating = (Floating)FloatingField.GetValue(pickable);
            if (!floating) floating = pickable.GetComponent<Floating>();
            return floating && floating.IsInTar();
        }

        private static bool TriggerPressed(Player player)
        {
            return Plugin.MassHarvest && Plugin.DepositKey != KeyCode.None &&
                player == Player.m_localPlayer && ZInput.GetKeyDown(Plugin.DepositKey, false);
        }

        private static bool AllowedTarget(Player player, Pickable target)
        {
            if (InTar(target))
            {
                player.Message(MessageHud.MessageType.TopLeft, "Too deep in tar");
                return false;
            }
            if (!BuildChests.WardAccess(player, target.transform.position))
            {
                player.Message(MessageHud.MessageType.TopLeft, "No access");
                return false;
            }
            return true;
        }

        private static bool BusyTarget(Player player, Pickable target)
        {
            return IsPending(target) || player.InAttack() || player.InDodge();
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Player), "UpdateHover")]
        private static void Hover(Player __instance)
        {
            if (!TriggerPressed(__instance) || UiBlocked(__instance)) return;
            // Consume rapid double-taps inside debounce before target lookup (covers destroyed crops).
            if (Time.unscaledTime < nextHarvestAt) { consumedFrame = Time.frameCount; return; }
            var hover = __instance.GetHoverObject();
            var target = hover ? hover.GetComponentInParent<Pickable>() : null;
            if (!Harvestable(target)) return;
            if (BusyTarget(__instance, target)) { consumedFrame = Time.frameCount; return; }
            var targetView = ReadyView(target);
            if (!targetView) return;
            // Consume F on any advertised harvestable target so Forsaken Power never fires instead.
            consumedFrame = Time.frameCount;
            if (!AllowedTarget(__instance, target)) return;
            Harvest(__instance, target, targetView);
        }

        private static int CollectCandidates(Player player, Pickable target, float range)
        {
            Candidates.Clear();
            Candidates.Add(new Candidate { Pickable = target, DistSq = 0f });
            bool sameType = Plugin.MassHarvestSameTypeOnly;
            var query = new ScanQuery
            {
                Player = player,
                Origin = target.transform.position,
                RangeSq = range * range,
                SameType = sameType,
                TargetItem = sameType ? target.m_itemPrefab.name : null
            };
            bool hasDead = false;
            int skipped = 0;
            foreach (var candidate in Tracked)
            {
                if (!candidate) { hasDead = true; continue; }
                if (ReferenceEquals(candidate, target)) continue;
                EvaluateCandidate(candidate, ref query, ref skipped);
            }
            if (hasDead) PruneDead();
            if (Candidates.Count > 2) Candidates.Sort(1, Candidates.Count - 1, ByDistance);
            return skipped;
        }

        private static void EvaluateCandidate(Pickable candidate, ref ScanQuery query, ref int skipped)
        {
            Vector3 pos = candidate.transform.position;
            float dx = pos.x - query.Origin.x;
            float dz = pos.z - query.Origin.z;
            float dy = pos.y - query.Origin.y;
            float horizSq = dx * dx + dz * dz;
            if (horizSq > query.RangeSq || Math.Abs(dy) > MaxVertical) return;
            if (!ReadyView(candidate)) return;
            if (query.SameType && !string.Equals(candidate.m_itemPrefab.name, query.TargetItem, StringComparison.Ordinal))
                return;
            if (InTar(candidate) || !BuildChests.WardAccess(query.Player, pos))
            {
                skipped++;
                return;
            }
            Candidates.Add(new Candidate { Pickable = candidate, DistSq = horizSq + dy * dy });
        }

        private static bool TryPick(Pickable candidate, Player player)
        {
            if (!ReadyView(candidate)) return false;
            PendingPicks[candidate] = Time.unscaledTime + PendingSeconds;
            try
            {
                candidate.Interact(player, false, false);
                return true;
            }
            catch (Exception error)
            {
                PendingPicks.Remove(candidate);
                Plugin.Log.LogError(error);
                return false;
            }
        }

        private static void Harvest(Player player, Pickable target, ZNetView targetView)
        {
            PrunePending();
            int prefabHash = targetView.GetZDO().GetPrefab();
            float range = Plugin.MassHarvestRange;
            int skipped = CollectCandidates(player, target, range);
            int limit = Math.Min(Candidates.Count, MaxHarvest);
            int harvested = 0;
            for (int i = 0; i < limit; i++)
                if (TryPick(Candidates[i].Pickable, player)) harvested++;
            Candidates.Clear();
            nextHarvestAt = Time.unscaledTime + DebounceSeconds;
            if (harvested > 1)
                player.Message(MessageHud.MessageType.TopLeft, "Harvested " + harvested + " plants");
            Diagnostics.Event(DiagEvent.MassHarvest, prefabHash, harvested,
                (int)Math.Round(range * 10f), skipped);
        }
    }
}
