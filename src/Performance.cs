using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using HarmonyLib;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Profiling;

namespace ValheimQoL
{
    // Main thread only. Never keep a world, player or socket in a sample.
    [HarmonyPatch]
    internal static class Performance
    {
        private const int Period = 5, Window = 60;
        private static readonly Snapshot[] history = new Snapshot[Window / Period];
        private static readonly Distribution frames = new Distribution();
        private static readonly Distribution updates = new Distribution();
        private static readonly Distribution lateUpdates = new Distribution();
        private static readonly Distribution ticks = new Distribution();
        private static readonly Distribution phase = new Distribution();
        private static readonly Distribution scripts = new Distribution();
        private static long tickStart, scriptsEnd;
        private const int MaxSaves = 16;
        private static readonly Queue<CompletedSave> completedSaves = new Queue<CompletedSave>(MaxSaves);
        private static int generation;
        private static readonly Distribution physics = new Distribution();
        private static System.Reflection.FieldInfo zones = AccessTools.Field(typeof(ZoneSystem), "m_zones");
        private static System.Reflection.FieldInfo generatedZones =
            AccessTools.Field(typeof(ZoneSystem), "m_generatedZones");
        private static readonly System.Reflection.PropertyInfo generatedCount =
            generatedZones != null ? generatedZones.FieldType.GetProperty("Count") : null;
        private static ProfilerRecorder simulation;
        private static bool active, recording, dedicated;
        private static double last, nextSample, nextReport, nextSpike, lastWritten;
        private static int cursor, previousGen0, previousGen1, previousGen2;
        private static int maxGeneration = GC.MaxGeneration;
        private static int worstFrame, worstTick, worstUpdate, worstLate, worstScripts;

        private struct Snapshot
        {
            internal double At;
            internal int Managed, Heap, Allocated, Reserved;
            internal int Gen0, Gen1, Gen2;
            internal int Characters, Instances, Objects, Zones, GeneratedZones;
            internal int Ping, Sent, Received, Peers, LocalQuality, RemoteQuality;

            internal void Write()
            {
                int g0 = Gen0 - previousGen0;
                int g1 = Gen1 >= 0 && previousGen1 >= 0 ? Gen1 - previousGen1 : -1;
                int g2 = Gen2 >= 0 && previousGen2 >= 0 ? Gen2 - previousGen2 : -1;
                Diagnostics.Event(DiagEvent.RuntimeMemory, Managed, Allocated, Reserved, g0);
                Diagnostics.Event(DiagEvent.RuntimeGc, g0, g1, g2, Heap);
                Diagnostics.Event(DiagEvent.RuntimeWorld, Characters, Instances, Objects, Zones);
                Diagnostics.Event(DiagEvent.RuntimeNetQuality, LocalQuality, RemoteQuality);
                Diagnostics.Event(DiagEvent.RuntimeNetwork, Ping, Sent, Received, Peers);
            }
        }

        // Quarter-millisecond buckets through 250 ms. The last bin keeps
        // actual elapsed time even for multi-second stalls.
        private sealed class Distribution
        {
            private readonly int[] counts = new int[1001];
            private readonly long[] sums = new long[1001];
            private int count, peak;
            private long total;

            internal bool HasSamples { get { return count > 0; } }

            internal void Add(int us)
            {
                if (us < 0) us = 0;
                int bin = Math.Min(1000, us / 250);
                ++counts[bin];
                sums[bin] += us;
                ++count;
                total += us;
                peak = Math.Max(peak, us);
            }

            internal void Report(DiagEvent code)
            {
                if (count == 0) return;
                int tail = (count + 99) / 100;
                int remaining = tail, rank = count / 100 + 1, p99 = 0;
                long slow = 0;
                for (int i = 1000; i >= 0 && rank > 0; --i)
                {
                    if (counts[i] == 0) continue;
                    int take = Math.Min(remaining, counts[i]);
                    slow += sums[i] * take / counts[i];
                    remaining -= take;
                    rank -= counts[i];
                    if (rank <= 0) p99 = (int)(sums[i] / counts[i]);
                }
                Diagnostics.Event(code, (int)(total / count), p99, peak, count);
                if (code == DiagEvent.FrameWindow && !dedicated && slow > 0 && total > 0)
                    Diagnostics.Event(DiagEvent.ClientFps, (int)(10000000L * count / total),
                        (int)(10000000L * tail / slow));
                Clear();
            }

            internal void Clear()
            {
                Array.Clear(counts, 0, counts.Length);
                Array.Clear(sums, 0, sums.Length);
                count = peak = 0;
                total = 0;
            }
        }

        private static int Collections(int gen)
        {
            return gen <= maxGeneration ? GC.CollectionCount(gen) : -1;
        }

        private static int CountGenerated(ZoneSystem system)
        {
            if (!system || generatedZones == null || generatedCount == null) return -1;
            try
            {
                var set = generatedZones.GetValue(system);
                return set == null ? -1 : (int)generatedCount.GetValue(set, null);
            }
            catch (Exception)
            {
                // Runs inside zone spawning. Lose this counter, never the spawn.
                generatedZones = null;
                Diagnostics.Event(DiagEvent.SamplerFailure, 7);
                return -1;
            }
        }

        private static int CountLoaded(ZoneSystem system)
        {
            if (!system || zones == null) return -1;
            try
            {
                var loaded = zones.GetValue(system) as ICollection;
                return loaded == null ? -1 : loaded.Count;
            }
            catch (Exception)
            {
                zones = null;
                Diagnostics.Event(DiagEvent.SamplerFailure, 7);
                return -1;
            }
        }

        internal static void Begin()
        {
            End(false);
            if (!Plugin.PerformanceSamples || !Diagnostics.Allows(DiagEvent.FrameWindow)) return;
            dedicated = Application.isBatchMode;
            Interlocked.Increment(ref generation);
            active = true;
            previousGen0 = GC.CollectionCount(0);
            previousGen1 = Collections(1);
            previousGen2 = Collections(2);
            try
            {
                simulation = ProfilerRecorder.StartNew(ProfilerCategory.Physics, "Physics.Simulate", 1);
                recording = simulation.Valid;
            }
            catch (Exception) { Diagnostics.Event(DiagEvent.SamplerFailure, 1); }
        }

        internal static void End(bool flush)
        {
            if (!active) return;
            active = false;
            if (flush) DrainSave();
            if (flush && frames.HasSamples) Report();
            Interlocked.Increment(ref generation);
            lock (completedSaves) completedSaves.Clear();
            try { simulation.Dispose(); }
            catch (Exception) { Diagnostics.Event(DiagEvent.SamplerFailure, 2); }
            simulation = default(ProfilerRecorder);
            recording = false;
            frames.Clear();
            updates.Clear();
            lateUpdates.Clear();
            ticks.Clear();
            scripts.Clear();
            phase.Clear();
            scriptsEnd = tickStart = 0;
            physics.Clear();
            Array.Clear(history, 0, history.Length);
            cursor = worstFrame = worstTick = worstUpdate = worstLate = worstScripts = 0;
            last = nextSpike = lastWritten = 0;
        }

        private static long StartWindowClock()
        {
            return active && last > 0 ? Stopwatch.GetTimestamp() : 0;
        }

        private static void RecordWindowSample(long start, Distribution bucket, ref int worst)
        {
            if (start == 0 || !active) return;
            int us = Micros(Stopwatch.GetTimestamp() - start);
            bucket.Add(us);
            worst = Math.Max(worst, us);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(MonoUpdaters), "Update")]
        private static void BeforeUpdate(out long __state) { __state = StartWindowClock(); }

        [HarmonyPostfix, HarmonyPatch(typeof(MonoUpdaters), "Update")]
        private static void AfterUpdate(long __state) { RecordWindowSample(__state, updates, ref worstUpdate); }

        [HarmonyPrefix, HarmonyPatch(typeof(MonoUpdaters), "LateUpdate")]
        private static void BeforeLateUpdate(out long __state) { __state = StartWindowClock(); }

        [HarmonyPostfix, HarmonyPatch(typeof(MonoUpdaters), "LateUpdate")]
        private static void AfterLateUpdate(long __state) { RecordWindowSample(__state, lateUpdates, ref worstLate); }

        private struct ZoneSpawnClock
        {
            internal long Start;
            internal int Generated;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(ZoneSystem), "SpawnZone")]
        private static void BeforeZoneSpawn(ZoneSystem __instance, out ZoneSpawnClock __state)
        {
            if (!active) { __state = default(ZoneSpawnClock); return; }
            __state = new ZoneSpawnClock
            {
                Start = Diagnostics.StartTimer(),
                Generated = CountGenerated(__instance)
            };
        }

        [HarmonyPostfix, HarmonyPatch(typeof(ZoneSystem), "SpawnZone")]
        private static void AfterZoneSpawn(ZoneSystem __instance, ZoneSpawnClock __state, bool __result)
        {
            if (__state.Start == 0 || !__result) return;
            int after = CountGenerated(__instance);
            if (__state.Generated < 0 || after > __state.Generated)
                Diagnostics.Elapsed(DiagEvent.ZoneSpawnTiming, __state.Start);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(MonoUpdaters), "FixedUpdate")]
        private static void BeforeTick(out long __state) { __state = StartWindowClock(); }

        [HarmonyPostfix, HarmonyPatch(typeof(MonoUpdaters), "FixedUpdate")]
        private static void AfterTick(long __state)
        {
            if (__state == 0 || !active) return;
            try
            {
                tickStart = __state;
                scriptsEnd = Stopwatch.GetTimestamp();
                int us = Micros(scriptsEnd - tickStart);
                scripts.Add(us);
                worstScripts = Math.Max(worstScripts, us);
            }
            catch (Exception)
            {
                End(false);
                Diagnostics.Event(DiagEvent.SamplerFailure, 6);
            }
        }

        private static int Micros(long duration)
        {
            if (duration <= 0) return 0;
            return (int)Math.Min(int.MaxValue, duration * 1000000d / Stopwatch.Frequency);
        }

        // WaitForFixedUpdate resumes after Unity physics. This interval includes
        // other callbacks, so keep it separate from the optional native marker.
        internal static IEnumerator AfterPhysics()
        {
            var wait = new WaitForFixedUpdate();
            while (true)
            {
                yield return wait;
                if (!active || tickStart == 0) continue;
                try
                {
                    long now = Stopwatch.GetTimestamp();
                    int us = Micros(now - tickStart);
                    phase.Add(Micros(now - scriptsEnd));
                    ticks.Add(us);
                    worstTick = Math.Max(worstTick, us);
                    tickStart = 0;
                }
                catch (Exception)
                {
                    End(false);
                    Diagnostics.Event(DiagEvent.SamplerFailure, 5);
                }
            }
        }

        private struct SaveClock
        {
            internal int Generation, PrepMs;
            internal long Start;
        }

        private struct CompletedSave { internal int Generation, PrepMs, WorkerMs; }

        // The save thread must never call Unity or touch the diagnostic queues.
        [HarmonyPrefix, HarmonyPatch(typeof(ZNet), "SaveWorldThread")]
        private static void BeforeSave(ZNet __instance, out SaveClock __state)
        {
            // The next save overwrites both times, so read them with the save they describe.
            __state = new SaveClock
            {
                Generation = Volatile.Read(ref generation),
                PrepMs = (int)Math.Max(0, (__instance.SaveThreadStartTime - __instance.SaveStartTime) * 1000),
                Start = Stopwatch.GetTimestamp()
            };
        }

        [HarmonyPostfix, HarmonyPatch(typeof(ZNet), "SaveWorldThread")]
        private static void AfterSave(SaveClock __state)
        {
            if ((__state.Generation & 1) == 0 || __state.Generation != Volatile.Read(ref generation)) return;
            int ms = Micros(Stopwatch.GetTimestamp() - __state.Start) / 1000;
            lock (completedSaves)
            {
                if (completedSaves.Count == MaxSaves) completedSaves.Dequeue();
                completedSaves.Enqueue(new CompletedSave
                    { Generation = __state.Generation, PrepMs = __state.PrepMs, WorkerMs = ms });
            }
        }

        private static void DrainSave()
        {
            CompletedSave[] saves;
            lock (completedSaves)
            {
                if (completedSaves.Count == 0) return;
                saves = completedSaves.ToArray();
                completedSaves.Clear();
            }
            foreach (var save in saves) ReportSave(save);
        }

        private static void ReportSave(CompletedSave save)
        {
            if (save.Generation != generation || !ZNet.instance || !ZNet.instance.IsServer()) return;
            Diagnostics.Event(DiagEvent.WorldSave, save.PrepMs + save.WorkerMs, save.PrepMs, save.WorkerMs);
        }

        internal static void LateUpdate()
        {
            if (!active || !ZNet.instance || !ZNetScene.instance) return;
            try { Observe(Time.realtimeSinceStartupAsDouble); }
            catch (Exception)
            {
                End(false);
                Diagnostics.Event(DiagEvent.SamplerFailure, 3);
            }
        }

        private static void RecordPhysicsSample()
        {
            if (!recording) return;
            try
            {
                long ns = simulation.LastValue;
                if (ns > 0) physics.Add((int)Math.Min(int.MaxValue, ns / 1000));
            }
            catch (Exception)
            {
                recording = false;
                Diagnostics.Event(DiagEvent.SamplerFailure, 4);
            }
        }

        private static void RecordFrameInterval(double now)
        {
            if (last == 0)
            {
                nextSample = now;
                nextReport = now + Window;
                return;
            }
            if (now <= last) return;
            int us = (int)Math.Min(int.MaxValue, (now - last) * 1000000d);
            frames.Add(us);
            worstFrame = Math.Max(worstFrame, us);
            RecordPhysicsSample();
        }

        private static void SampleWindow(double now)
        {
            bool spike = (worstFrame >= 100000 || worstTick >= 20000) && now >= nextSpike;
            bool due = now >= nextSample || now >= nextReport;
            if (!spike && !due) return;
            var sample = Read(now);
            if (spike)
            {
                nextSpike = now + 15;
                CaptureSpike(sample);
            }
            if (due)
            {
                nextSample = now + Period;
                history[cursor] = sample;
                cursor = (cursor + 1) % history.Length;
            }
        }

        private static void Observe(double now)
        {
            RecordFrameInterval(now);
            last = now;
            DrainSave();
            SampleWindow(now);
            worstFrame = worstTick = worstUpdate = worstLate = worstScripts = 0;
            if (now >= nextReport)
            {
                nextReport = now + Window;
                Report();
            }
        }

        private static int QualityScale(float quality)
        {
            if (float.IsNaN(quality) || float.IsInfinity(quality) || quality < 0f) return -1;
            return (int)Math.Round(Mathf.Clamp(quality, 0f, 1f) * 1000f);
        }

        private static Snapshot Read(double now)
        {
            var sample = new Snapshot { At = now };
            sample.Gen0 = GC.CollectionCount(0);
            sample.Gen1 = Collections(1);
            sample.Gen2 = Collections(2);
            sample.Managed = (int)(Profiler.GetMonoUsedSizeLong() / 1024);
            sample.Heap = (int)(Profiler.GetMonoHeapSizeLong() / 1024);
            sample.Allocated = (int)(Profiler.GetTotalAllocatedMemoryLong() / 1024);
            sample.Reserved = (int)(Profiler.GetTotalReservedMemoryLong() / 1024);
            sample.Characters = Character.GetAllCharacters().Count;
            sample.Instances = ZNetScene.instance.NrOfInstances();
            sample.Objects = ZDOMan.instance == null ? -1 : ZDOMan.instance.NrOfObjects();
            sample.Zones = CountLoaded(ZoneSystem.instance);
            sample.GeneratedZones = CountGenerated(ZoneSystem.instance);
            var net = ZNet.instance;
            sample.Peers = net.GetPeers().Count;
            float local, remote, sent, received;
            net.GetNetStats(out local, out remote, out sample.Ping, out sent, out received);
            if (sample.Peers == 0 || (local <= 0f && remote <= 0f))
            {
                sample.LocalQuality = -1;
                sample.RemoteQuality = -1;
            }
            else
            {
                sample.LocalQuality = QualityScale(local);
                sample.RemoteQuality = QualityScale(remote);
            }
            sample.Sent = (int)sent;
            sample.Received = (int)received;
            return sample;
        }

        private static void CaptureSpike(Snapshot current)
        {
            double now = current.At;
            var first = current;
            foreach (var s in history)
                if (s.At > 0 && s.At >= now - Window && s.At < first.At) first = s;
            int loadedDelta = current.Zones >= 0 && first.Zones >= 0 ? current.Zones - first.Zones : 0;
            int generatedDelta = current.GeneratedZones >= 0 && first.GeneratedZones >= 0
                ? current.GeneratedZones - first.GeneratedZones : 0;
            int zoneDelta = generatedDelta > 0 ? Math.Max(loadedDelta, generatedDelta) : loadedDelta;
            Diagnostics.Event(DiagEvent.RuntimeSpike, worstFrame, worstTick,
                current.Managed - first.Managed, current.Instances - first.Instances);
            Diagnostics.Event(DiagEvent.SpikeContext, (int)((now - first.At) * 1000),
                current.Gen0 - first.Gen0, current.Ping, current.Characters);
            Diagnostics.Event(DiagEvent.SpikePhase, worstUpdate, worstLate, worstScripts, zoneDelta);
        }

        private static void Report()
        {
            frames.Report(DiagEvent.FrameWindow);
            updates.Report(DiagEvent.UpdateWindow);
            lateUpdates.Report(DiagEvent.LateUpdateWindow);
            ticks.Report(DiagEvent.FixedWindow);
            scripts.Report(DiagEvent.ScriptWindow);
            phase.Report(DiagEvent.FixedTailWindow);
            physics.Report(DiagEvent.PhysicsWindow);
            var latest = history[(cursor + history.Length - 1) % history.Length];
            if (latest.At <= lastWritten) return;
            lastWritten = latest.At;
            latest.Write();
            previousGen0 = latest.Gen0;
            previousGen1 = latest.Gen1;
            previousGen2 = latest.Gen2;
        }
    }
}
