using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    [Flags]
    internal enum SleepKind
    {
        None = 0, Plant = 1, Beehive = 2, Fermenter = 4, Pickable = 8, Smelter = 16, ResourceRoot = 32,
        SapCollector = 64, Vine = 128, Growup = 256, EggGrow = 512, Procreation = 1024, Tameable = 2048
    }

    // An unloaded object has only its saved data. Its limits come from the prefab.
    internal sealed class SleepPrefab
    {
        internal SleepKind Kinds;
        internal int MaxLevel, MaxFuel;
        internal float RespawnMinutes;
        internal bool StartsPicked;
    }

    // Vanilla keeps these members private. tests\check.ps1 verifies each one.
    internal static class SleepBind
    {
        internal static Action<T> Tick<T>(string name)
        {
            return (Action<T>)Delegate.CreateDelegate(typeof(Action<T>), AccessTools.Method(typeof(T), name));
        }

        internal static Func<T, TResult> Read<T, TResult>(string name)
        {
            return (Func<T, TResult>)Delegate.CreateDelegate(typeof(Func<T, TResult>),
                AccessTools.Method(typeof(T), name));
        }
    }

    // Classifies every prefab once per world.
    internal static class SleepIndex
    {
        private static readonly Dictionary<int, SleepPrefab> Prefabs = new Dictionary<int, SleepPrefab>();

        internal static void Clear() { Prefabs.Clear(); }

        internal static void Build(Dictionary<int, GameObject> named)
        {
            Prefabs.Clear();
            foreach (var entry in named)
            {
                var info = new SleepPrefab();
                info.Kinds = Tag<Plant>(entry.Value, SleepKind.Plant) | Tag<Fermenter>(entry.Value, SleepKind.Fermenter) |
                    Tag<ResourceRoot>(entry.Value, SleepKind.ResourceRoot) | Tag<Vine>(entry.Value, SleepKind.Vine) |
                    Tag<Growup>(entry.Value, SleepKind.Growup) | Tag<EggGrow>(entry.Value, SleepKind.EggGrow) |
                    Tag<Procreation>(entry.Value, SleepKind.Procreation) | Tag<Tameable>(entry.Value, SleepKind.Tameable);
                ReadStores(entry.Value, info);
                ReadPickable(entry.Value, info);
                if (info.Kinds != SleepKind.None) Prefabs[entry.Key] = info;
            }
        }

        internal static SleepPrefab Find(ZDO data)
        {
            SleepPrefab info;
            Prefabs.TryGetValue(data.GetPrefab(), out info);
            return info;
        }

        private static SleepKind Tag<T>(GameObject prefab, SleepKind kind) where T : Component
        {
            return prefab.GetComponent<T>() ? kind : SleepKind.None;
        }

        private static void ReadStores(GameObject prefab, SleepPrefab info)
        {
            var hive = prefab.GetComponent<Beehive>();
            if (hive) { info.Kinds |= SleepKind.Beehive; info.MaxLevel = hive.m_maxHoney; }
            var sap = prefab.GetComponent<SapCollector>();
            if (sap) { info.Kinds |= SleepKind.SapCollector; info.MaxLevel = sap.m_maxLevel; }
            // Vanilla lets a smelter sit below the object that owns the saved data.
            var smelter = prefab.GetComponentInChildren<Smelter>(true);
            if (smelter) { info.Kinds |= SleepKind.Smelter; info.MaxFuel = smelter.m_maxFuel; }
        }

        private static void ReadPickable(GameObject prefab, SleepPrefab info)
        {
            var pickable = prefab.GetComponent<Pickable>();
            if (!pickable) return;
            info.Kinds |= SleepKind.Pickable;
            info.RespawnMinutes = pickable.m_respawnTimeMinutes;
            info.StartsPicked = pickable.m_defaultPicked;
        }
    }

    // Moves saved start times back. Shared by loaded and unloaded objects.
    internal static class SleepTimers
    {
        internal static readonly int LastSleepKey = "avidianity.valheim.lastSleep".GetStableHashCode();
        internal static readonly int ShelteredKey = "avidianity.valheim.fermenterSheltered".GetStableHashCode();
        internal delegate bool Timer(ZDO data, SleepPrefab info, SleepSpan span);

        private static readonly Dictionary<SleepKind, Timer> Timers = new Dictionary<SleepKind, Timer> {
            { SleepKind.Plant, Plant }, { SleepKind.Beehive, Collector }, { SleepKind.Fermenter, Fermenter },
            { SleepKind.Pickable, Pickable }, { SleepKind.Smelter, Smelter }, { SleepKind.ResourceRoot, ResourceRoot },
            { SleepKind.SapCollector, Collector }, { SleepKind.Vine, Vine }, { SleepKind.Growup, Growup },
            { SleepKind.EggGrow, EggGrow }, { SleepKind.Procreation, Procreation }
        };

        // A prefab can have several timers. Vines also carry a pickable.
        internal static bool Advance(ZDO data, SleepPrefab info, SleepSpan span)
        {
            bool changed = false;
            foreach (var timer in Timers)
                if ((info.Kinds & timer.Key) != 0) changed |= timer.Value(data, info, span);
            return changed;
        }

        // Vanilla reads 0 as "not started". The floor keeps a running timer running.
        private static bool Rewind(ZDO data, int key, long delta, long floor = 1L)
        {
            long time = data.GetLong(key, 0L);
            if (delta <= 0L || time < floor) return false;
            long next = Math.Max(floor, time - delta);
            if (next == time) return false;
            data.Set(key, next);
            return true;
        }

        private static bool RewindAge(ZDO data, int key, SleepSpan span, long floor = 1L)
        {
            long time = data.GetLong(key, 0L);
            if (time < floor) return false;
            long delta = (long)(span.BonusFor(TimeSpan.FromTicks(time).TotalSeconds) * TimeSpan.TicksPerSecond);
            return Rewind(data, key, delta, floor);
        }

        internal static bool Plant(ZDO data, SleepPrefab info, SleepSpan span)
        {
            return RewindAge(data, ZDOVars.s_plantTime, span);
        }

        // Beehives and sap collectors wait while they are full.
        internal static bool Collector(ZDO data, SleepPrefab info, SleepSpan span)
        {
            return data.GetInt(ZDOVars.s_level, 0) < info.MaxLevel && Rewind(data, ZDOVars.s_lastTime, span.ExtraTicks);
        }

        // Tapping resets s_startTime as an int and leaves the old long behind.
        internal static bool Fermenter(ZDO data, SleepPrefab info, SleepSpan span)
        {
            return data.GetBool(ShelteredKey, true) && data.GetInt(ZDOVars.s_content, 0) != 0 &&
                RewindAge(data, ZDOVars.s_startTime, span);
        }

        internal static bool Pickable(ZDO data, SleepPrefab info, SleepSpan span)
        {
            int crop = MushroomPatch.CropKind(data);
            // Planted mushrooms and berries regrow on the mod's timer, not the prefab's.
            bool regrows = info.RespawnMinutes > 0f || crop == 1 || crop == 2;
            bool planted = crop != 0 || (info.Kinds & SleepKind.Vine) != 0;
            if (!regrows || (!planted && !span.Wild) || !data.GetBool(ZDOVars.s_picked, info.StartsPicked)) return false;
            // Vanilla reads 1 as "ready now", so a running timer stops at 2.
            return RewindAge(data, ZDOVars.s_pickedTime, span, 2L);
        }

        internal static bool Smelter(ZDO data, SleepPrefab info, SleepSpan span)
        {
            bool fueled = info.MaxFuel <= 0 || data.GetFloat(ZDOVars.s_fuel, 0f) > 0f;
            return fueled && data.GetInt(ZDOVars.s_queued, 0) > 0 && Rewind(data, ZDOVars.s_startTime, span.ExtraTicks);
        }

        internal static bool ResourceRoot(ZDO data, SleepPrefab info, SleepSpan span)
        {
            return Rewind(data, ZDOVars.s_lastTime, span.ExtraTicks);
        }

        // Vanilla measures from the later of the two times.
        internal static bool Vine(ZDO data, SleepPrefab info, SleepSpan span)
        {
            return RewindAge(data, ZDOVars.s_plantTime, span) | RewindAge(data, ZDOVars.s_growStart, span);
        }

        internal static bool Growup(ZDO data, SleepPrefab info, SleepSpan span)
        {
            return RewindAge(data, ZDOVars.s_spawnTime, span);
        }

        // Eggs save seconds as a float. 0 means cold.
        internal static bool EggGrow(ZDO data, SleepPrefab info, SleepSpan span)
        {
            float time = data.GetFloat(ZDOVars.s_growStart, 0f);
            double bonus = span.BonusFor(time);
            if (bonus <= 0.0 || time <= 0f) return false;
            float next = Math.Max(1f, time - (float)bonus);
            if (next >= time) return false;
            data.Set(ZDOVars.s_growStart, next);
            return true;
        }

        internal static bool Procreation(ZDO data, SleepPrefab info, SleepSpan span)
        {
            return RewindAge(data, ZDOVars.s_pregnant, span);
        }
    }

    // Advances saved objects that no peer is actively simulating. Runs only on the server.
    internal static class SleepUnloaded
    {
        private static readonly System.Reflection.FieldInfo Objects = AccessTools.Field(typeof(ZDOMan), "m_objectsByID");

        internal static int Run(SleepSpan span)
        {
            int count = 0;
            if (span.ExtraTicks <= 0L) return count;
            bool logged = false;
            foreach (var data in ((Dictionary<ZDOID, ZDO>)Objects.GetValue(ZDOMan.instance)).Values)
                if (TryAdvance(data, span, ref logged)) ++count;
            return count;
        }

        private static bool TryAdvance(ZDO data, SleepSpan span, ref bool logged)
        {
            try
            {
                if (data.GetLong(SleepTimers.LastSleepKey, 0L) >= span.Token) return false;
                var info = SleepIndex.Find(data);
                if (info == null || IsLoaded(data) || !SleepTimers.Advance(data, info, span)) return false;
                data.Set(SleepTimers.LastSleepKey, span.Token);
                SleepLoaded.SyncUnowned(data, info);
                return true;
            }
            catch (Exception error)
            {
                if (!logged) { logged = true; Plugin.Log.LogError(error); }
                return false;
            }
        }

        // Outer loaded sectors (beyond 96 m) have no owner, and disconnected or stale
        // owners will not receive SleepAdvance. Only active reachable owners run SleepLoaded.
        private static bool IsLoaded(ZDO data)
        {
            if (!data.HasOwner()) return false;
            if (data.IsOwner() && ZNetScene.instance.HaveInstance(data)) return true;
            var peer = ZNet.instance.GetPeer(data.GetOwner());
            return SleepProgress.CanReceive(peer) && ZNetScene.InActiveArea(data.GetPosition(), peer.GetRefPos());
        }
    }
}
