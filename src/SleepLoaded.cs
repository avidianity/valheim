using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    // Advances the objects this peer owns, then runs their vanilla update once.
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
        private static readonly MethodInfo FermenterStatus = AccessTools.Method(typeof(Fermenter), "GetStatus");
        private static readonly Func<Beehive, bool> HiveBiome = SleepBind.Read<Beehive, bool>("CheckBiome");
        private static readonly Func<Beehive, bool> HiveSpace = SleepBind.Read<Beehive, bool>("HaveFreeSpace");
        private static readonly Func<EggGrow, bool> EggWarm = SleepBind.Read<EggGrow, bool>("CanGrow");
        private static readonly Action<Pickable> RespawnPickable = SleepBind.Tick<Pickable>("UpdateRespawn");
        private static readonly Action<Smelter> UpdateSmelter = SleepBind.Tick<Smelter>("UpdateSmelter");

        private static readonly Dictionary<SleepKind, Step> Steps = new Dictionary<SleepKind, Step> {
            { SleepKind.Plant, For<Plant>(SleepTimers.Plant, Always, RefreshPlant) },
            { SleepKind.Beehive, For<Beehive>(SleepTimers.Collector, CanMakeHoney, SleepBind.Tick<Beehive>("UpdateBees")) },
            { SleepKind.Fermenter, For<Fermenter>(SleepTimers.Fermenter, IsFermenting, SleepBind.Tick<Fermenter>("SlowUpdate")) },
            { SleepKind.Pickable, For<Pickable>(SleepTimers.Pickable, IsRegrowing, RefreshPickable) },
            { SleepKind.Smelter, AdvanceSmelter },
            { SleepKind.ResourceRoot, For<ResourceRoot>(SleepTimers.ResourceRoot, Always, SleepBind.Tick<ResourceRoot>("UpdateTick")) },
            { SleepKind.SapCollector, For<SapCollector>(SleepTimers.Collector, Always, SleepBind.Tick<SapCollector>("UpdateTick")) },
            { SleepKind.Vine, For<Vine>(SleepTimers.Vine, Always, RefreshVine) },
            { SleepKind.Growup, For<Growup>(SleepTimers.Growup, HasStarted, SleepBind.Tick<Growup>("GrowUpdate")) },
            { SleepKind.EggGrow, For<EggGrow>(SleepTimers.EggGrow, IsWarm, SleepBind.Tick<EggGrow>("GrowUpdate")) },
            { SleepKind.Procreation | SleepKind.Tameable, SleepAnimals.Advance }
        };

        internal static int Run(SleepSpan span)
        {
            int count = 0;
            foreach (var view in Snapshot())
                if (Advance(view, span)) ++count;
            return count;
        }

        // Growing and hatching replace objects, so never walk the live table.
        private static List<ZNetView> Snapshot()
        {
            var views = new List<ZNetView>();
            foreach (var entry in (Dictionary<ZDO, ZNetView>)Instances.GetValue(ZNetScene.instance))
            {
                var info = SleepIndex.Find(entry.Key);
                if (info == null) continue;
                // Roots refill before the collectors that drain them.
                bool first = (info.Kinds & SleepKind.ResourceRoot) != 0;
                views.Insert(first ? 0 : views.Count, entry.Value);
            }
            return views;
        }

        private static bool Advance(ZNetView view, SleepSpan span)
        {
            bool changed = false;
            foreach (var step in Steps)
            {
                // Check again each time because a step can replace the object.
                if (!view || !view.IsValid() || !view.IsOwner()) break;
                var info = SleepIndex.Find(view.GetZDO());
                if ((info.Kinds & step.Key) != 0) changed |= step.Value(view, info, span);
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

        private static bool IsFermenting(Fermenter barrel)
        {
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
    }
}
