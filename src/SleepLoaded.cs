using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    // Advances the objects this peer owns, then runs their vanilla update once.
    [HarmonyPatch]
    internal static class SleepLoaded
    {
        private delegate bool Step(ZNetView view, SleepPrefab info, SleepSpan span);

        // Vanilla Fermenter.Status is private. 1 is Fermenting.
        private const int Fermenting = 1;
        // Vanilla keeps at most one hour per smelter update.
        private const double SmelterSeconds = 3000.0;
        private static readonly FieldInfo Instances = AccessTools.Field(typeof(ZNetScene), "m_instances");
        private static readonly FieldInfo PlantUpdate = AccessTools.Field(typeof(Plant), "m_updateTime");
        private static readonly FieldInfo Exposed = AccessTools.Field(typeof(Fermenter), "m_exposed");
        private static readonly FieldInfo HasRoof = AccessTools.Field(typeof(Fermenter), "m_hasRoof");
        private static readonly FieldInfo PickedTime = AccessTools.Field(typeof(Pickable), "m_pickedTime");
        private static readonly FieldInfo VinePlanted = AccessTools.Field(typeof(Vine), "m_plantTime");
        private static readonly FieldInfo SapRoot = AccessTools.Field(typeof(SapCollector), "m_root");
        private static readonly FieldInfo RootView = AccessTools.Field(typeof(ResourceRoot), "m_nview");
        private static readonly MethodInfo FermenterStatus = AccessTools.Method(typeof(Fermenter), "GetStatus");
        private static readonly Action<Fermenter, float, bool> RefreshCover =
            (Action<Fermenter, float, bool>)Delegate.CreateDelegate(
                typeof(Action<Fermenter, float, bool>), AccessTools.Method(typeof(Fermenter), "UpdateCover"));
        private static readonly Func<Beehive, bool> HiveBiome = SleepBind.Read<Beehive, bool>("CheckBiome");
        private static readonly Func<Beehive, bool> HiveSpace = SleepBind.Read<Beehive, bool>("HaveFreeSpace");
        private static readonly Func<SapCollector, int> SapLevel = SleepBind.Read<SapCollector, int>("GetLevel");
        private static readonly Func<EggGrow, bool> EggWarm = SleepBind.Read<EggGrow, bool>("CanGrow");
        private static readonly Action<Pickable> RespawnPickable = SleepBind.Tick<Pickable>("UpdateRespawn");
        private static readonly Action<Smelter> UpdateSmelter = SleepBind.Tick<Smelter>("UpdateSmelter");
        private static readonly Action<SapCollector> UpdateSap = SleepBind.Tick<SapCollector>("UpdateTick");
        private static readonly Dictionary<ResourceRoot, int> RemoteDrained = new Dictionary<ResourceRoot, int>();

        private static readonly Dictionary<SleepKind, Step> Steps = new Dictionary<SleepKind, Step> {
            { SleepKind.Plant, For<Plant>(SleepTimers.Plant, Always, RefreshPlant) },
            { SleepKind.Beehive, For<Beehive>(SleepTimers.Collector, CanMakeHoney, SleepBind.Tick<Beehive>("UpdateBees")) },
            { SleepKind.Fermenter, For<Fermenter>(SleepTimers.Fermenter, IsFermenting, SleepBind.Tick<Fermenter>("SlowUpdate")) },
            { SleepKind.Pickable, For<Pickable>(SleepTimers.Pickable, IsRegrowing, RefreshPickable) },
            { SleepKind.Smelter, AdvanceSmelter },
            { SleepKind.ResourceRoot, For<ResourceRoot>(SleepTimers.ResourceRoot, Always, SleepBind.Tick<ResourceRoot>("UpdateTick")) },
            { SleepKind.SapCollector, AdvanceSap },
            { SleepKind.Vine, For<Vine>(SleepTimers.Vine, IsGrowingVine, RefreshVine) },
            { SleepKind.Growup, For<Growup>(SleepTimers.Growup, HasStarted, SleepBind.Tick<Growup>("GrowUpdate")) },
            { SleepKind.EggGrow, For<EggGrow>(SleepTimers.EggGrow, IsWarm, SleepBind.Tick<EggGrow>("GrowUpdate")) },
            { SleepKind.Procreation | SleepKind.Tameable, SleepAnimals.Advance }
        };

        // Persist validated cover status so unloaded exposed fermenters never finish during sleep.
        [HarmonyPostfix, HarmonyPatch(typeof(Fermenter), "UpdateCover")]
        private static void RecordCover(ZNetView ___m_nview, bool ___m_exposed, bool ___m_hasRoof)
        {
            if (!FeatureHandshake.SleepProgressAllowed || !Owned(___m_nview)) return;
            var data = ___m_nview.GetZDO();
            bool sheltered = !___m_exposed && ___m_hasRoof;
            if (data.GetBool(SleepTimers.ShelteredKey, true) != sheltered)
                data.Set(SleepTimers.ShelteredKey, sheltered);
        }

        // Refresh cached timestamps when an outer-sector instance gains ownership after a server rewind.
        [HarmonyPrefix, HarmonyPatch(typeof(Pickable), "UpdateRespawn")]
        private static void SyncPickableCache(ZNetView ___m_nview, ref long ___m_pickedTime)
        {
            if (!FeatureHandshake.SleepProgressAllowed || !Owned(___m_nview)) return;
            long saved = ___m_nview.GetZDO().GetLong(ZDOVars.s_pickedTime, 0L);
            if (saved > 0L && (___m_pickedTime == 0L || saved < ___m_pickedTime)) ___m_pickedTime = saved;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Vine), "UpdateGrow")]
        private static void SyncVineCache(ZNetView ___m_nview, ref long ___m_plantTime)
        {
            if (!FeatureHandshake.SleepProgressAllowed || !Owned(___m_nview)) return;
            long saved = ___m_nview.GetZDO().GetLong(ZDOVars.s_plantTime, 0L);
            if (saved > 0L && (___m_plantTime == 0L || saved < ___m_plantTime)) ___m_plantTime = saved;
        }

        internal static int Run(SleepSpan span)
        {
            int count = 0;
            bool logged = false;
            RemoteDrained.Clear();
            SleepAnimals.BeginPass();
            try
            {
                foreach (var view in Snapshot(ref logged))
                    if (TryAdvance(view, span, ref logged)) ++count;
            }
            finally
            {
                SleepAnimals.EndPass();
                RemoteDrained.Clear();
            }
            return count;
        }

        // Unowned loaded objects rewound by SleepUnloaded still hold cached timestamps on
        // Pickable and Vine until ownership returns. Sync them while the instance exists.
        internal static void SyncUnowned(ZDO data, SleepPrefab info)
        {
            var view = ZNetScene.instance.FindInstance(data);
            if (!view) return;
            if ((info.Kinds & SleepKind.Pickable) != 0)
            {
                var crop = view.GetComponent<Pickable>();
                if (crop) PickedTime.SetValue(crop, data.GetLong(ZDOVars.s_pickedTime, 0L));
            }
            if ((info.Kinds & SleepKind.Vine) != 0)
            {
                var vine = view.GetComponent<Vine>();
                if (vine) VinePlanted.SetValue(vine, data.GetLong(ZDOVars.s_plantTime, 0L));
            }
        }

        // Growing and hatching replace objects, so never walk the live table.
        private static List<ZNetView> Snapshot(ref bool logged)
        {
            var views = new List<ZNetView>();
            foreach (var entry in (Dictionary<ZDO, ZNetView>)Instances.GetValue(ZNetScene.instance))
                TryCollect(entry.Key, entry.Value, views, ref logged);
            return views;
        }

        private static void TryCollect(ZDO data, ZNetView view, List<ZNetView> views, ref bool logged)
        {
            try
            {
                var info = SleepIndex.Find(data);
                if (info == null) return;
                // Roots refill before the collectors that drain them.
                bool first = (info.Kinds & SleepKind.ResourceRoot) != 0;
                views.Insert(first ? 0 : views.Count, view);
            }
            catch (Exception error)
            {
                if (!logged) { logged = true; Plugin.Log.LogError(error); }
            }
        }

        private static bool TryAdvance(ZNetView view, SleepSpan span, ref bool logged)
        {
            try { return Advance(view, span); }
            catch (Exception error)
            {
                if (!logged) { logged = true; Plugin.Log.LogError(error); }
                return false;
            }
        }

        private static bool Owned(ZNetView view) { return view && view.IsValid() && view.IsOwner(); }

        private static bool Advance(ZNetView view, SleepSpan span)
        {
            if (!Owned(view) || view.GetZDO().GetLong(SleepTimers.LastSleepKey, 0L) >= span.Token) return false;
            bool changed = false;
            try
            {
                foreach (var step in Steps)
                {
                    // Check again each time because a step can replace the object.
                    if (!Owned(view)) break;
                    var info = SleepIndex.Find(view.GetZDO());
                    if ((info.Kinds & step.Key) != 0) changed |= step.Value(view, info, span);
                }
            }
            finally
            {
                if (changed && view && view.IsValid()) view.GetZDO().Set(SleepTimers.LastSleepKey, span.Token);
            }
            return changed;
        }

        private static Step For<T>(SleepTimers.Timer timer, Func<T, bool> ready, Action<T> update) where T : Component
        {
            return (view, info, span) =>
            {
                var part = view.GetComponent<T>();
                if (!ready(part) || !timer(view.GetZDO(), info, span)) return false;
                update(part);
                return true;
            };
        }

        private static bool Always(Component part) { return true; }

        // Vanilla finds its parts in Start, which has not run in an object's first frame.
        private static bool HasStarted(MonoBehaviour part) { return part.IsInvoking("GrowUpdate"); }

        private static bool IsWarm(EggGrow egg) { return HasStarted(egg) && EggWarm(egg); }

        private static bool CanMakeHoney(Beehive hive) { return HiveBiome(hive) && HiveSpace(hive); }

        private static bool IsGrowingVine(Vine vine) { return !vine.IsDoneGrowing; }

        private static bool IsFermenting(Fermenter barrel)
        {
            RefreshCover(barrel, 0f, true);
            return (int)FermenterStatus.Invoke(barrel, null) == Fermenting &&
                !(bool)Exposed.GetValue(barrel) && (bool)HasRoof.GetValue(barrel);
        }

        private static bool IsRegrowing(Pickable crop) { return crop.m_respawnTimeMinutes > 0f && crop.GetPicked(); }

        // Vanilla skips a plant whose m_updateTime is already in the past. It then
        // checks space, biome and sky before it lets the plant grow.
        private static void RefreshPlant(Plant plant)
        {
            PlantUpdate.SetValue(plant, Time.time);
            plant.SUpdate(Time.time, default(Vector2s));
        }

        private static void RefreshPickable(Pickable crop)
        {
            PickedTime.SetValue(crop, crop.GetComponent<ZNetView>().GetZDO().GetLong(ZDOVars.s_pickedTime, 0L));
            RespawnPickable(crop);
        }

        private static void RefreshVine(Vine vine)
        {
            VinePlanted.SetValue(vine, vine.GetComponent<ZNetView>().GetZDO().GetLong(ZDOVars.s_plantTime, 0L));
        }

        private static bool AdvanceSmelter(ZNetView view, SleepPrefab info, SleepSpan span)
        {
            bool changed = false;
            var smelter = view.GetComponentInChildren<Smelter>(true);
            for (double left = span.ExtraSec; left > 0.0; left -= SmelterSeconds)
            {
                span.ExtraSec = Math.Min(left, SmelterSeconds);
                if (!SleepTimers.Smelter(view.GetZDO(), info, span)) break;
                UpdateSmelter(smelter);
                changed = true;
            }
            return changed;
        }

        // SapCollector.UpdateTick is patched by SleepRemainder.CapSap to enforce strict
        // collector capacity and drainable root units on every tick, loaded or delayed.
        private static bool AdvanceSap(ZNetView view, SleepPrefab info, SleepSpan span)
        {
            if (span.ExtraSec <= 0.0) return false;
            var collector = view.GetComponent<SapCollector>();
            int before = SapLevel(collector);
            var root = ResolveRoot(collector);
            if (!root) return false;
            TrackRemoteDrain(root, SapLevel(collector) - before);
            if (DrainableUnits(root) <= 0 || !SleepTimers.Collector(view.GetZDO(), info, span)) return false;
            before = SapLevel(collector);
            UpdateSap(collector);
            TrackRemoteDrain(root, SapLevel(collector) - before);
            return true;
        }

        private static ResourceRoot ResolveRoot(SapCollector collector)
        {
            var root = (ResourceRoot)SapRoot.GetValue(collector);
            if (!root) { UpdateSap(collector); root = (ResourceRoot)SapRoot.GetValue(collector); }
            return root;
        }

        // ResourceRoot.CanDrain requires strict level > amount.
        internal static int DrainableUnits(ResourceRoot root)
        {
            int pending;
            RemoteDrained.TryGetValue(root, out pending);
            float available = root.GetLevel() - pending;
            return available > 1f ? (int)Math.Ceiling(available) - 1 : 0;
        }

        private static void TrackRemoteDrain(ResourceRoot root, int gained)
        {
            if (gained <= 0) return;
            var view = (ZNetView)RootView.GetValue(root);
            if (view && view.IsOwner()) return;
            int pending;
            RemoteDrained.TryGetValue(root, out pending);
            RemoteDrained[root] = pending + gained;
        }
    }
}
