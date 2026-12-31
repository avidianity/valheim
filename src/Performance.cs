using System;
using System.Collections;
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
        private static readonly Distribution ticks = new Distribution();
        private static readonly Distribution phase = new Distribution();
        private static readonly Distribution scripts = new Distribution();
        private static long tickStart, scriptsEnd, completedSave;
        private static int generation;
        private static readonly Distribution physics = new Distribution();
        private static readonly System.Reflection.FieldInfo zones = AccessTools.Field(typeof(ZoneSystem), "m_zones");
        private static ProfilerRecorder simulation;
        private static bool active, recording, dedicated;
        private static double last, nextSample, nextReport, nextSpike, lastWritten;
        private static int cursor, previousGC, worstFrame, worstTick;

        private struct Snapshot
        {
            internal double At;
            internal int Managed, Allocated, Reserved, Collections;
            internal int Characters, Instances, Objects, Zones;
            internal int Ping, Sent, Received, Peers;

            internal void Write()
            {
                Diagnostics.Event(DiagEvent.RuntimeMemory, Managed, Allocated, Reserved, Collections - previousGC);
                Diagnostics.Event(DiagEvent.RuntimeWorld, Characters, Instances, Objects, Zones);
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

        internal static void Begin()
        {
            End(false);
            if (!Plugin.PerformanceSamples || !Diagnostics.Allows(DiagEvent.FrameWindow)) return;
            dedicated = Application.isBatchMode;
            Interlocked.Increment(ref generation);
            active = true;
            previousGC = GC.CollectionCount(0);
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
            if (flush && last > 0) Report();
            Interlocked.Increment(ref generation);
            Interlocked.Exchange(ref completedSave, 0);
            try { simulation.Dispose(); }
            catch (Exception) { Diagnostics.Event(DiagEvent.SamplerFailure, 2); }
            simulation = default(ProfilerRecorder);
            recording = false;
            frames.Clear();
            ticks.Clear();
            scripts.Clear();
            phase.Clear();
            scriptsEnd = tickStart = 0;
            physics.Clear();
            Array.Clear(history, 0, history.Length);
            cursor = worstFrame = worstTick = 0;
            last = nextSpike = lastWritten = 0;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(MonoUpdaters), "FixedUpdate")]
        private static void BeforeTick(out long __state)
        {
            __state = active && last > 0 ? Stopwatch.GetTimestamp() : 0;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(MonoUpdaters), "FixedUpdate")]
        private static void AfterTick(long __state)
        {
            if (__state == 0 || !active) return;
            try
            {
                tickStart = __state;
                scriptsEnd = Stopwatch.GetTimestamp();
                scripts.Add(Micros(scriptsEnd - tickStart));
            }
            catch (Exception)
            {
                End(false);
                Diagnostics.Event(DiagEvent.SamplerFailure, 4);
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
            internal int Generation;
            internal long Start;
        }

        // The save thread must never call Unity or touch the diagnostic queues.
        [HarmonyPrefix, HarmonyPatch(typeof(ZNet), "SaveWorldThread")]
        private static void BeforeSave(out SaveClock __state)
        {
            __state = new SaveClock { Generation = Volatile.Read(ref generation), Start = Stopwatch.GetTimestamp() };
        }

        [HarmonyPostfix, HarmonyPatch(typeof(ZNet), "SaveWorldThread")]
        private static void AfterSave(SaveClock __state)
        {
            if ((__state.Generation & 1) == 0 || __state.Generation != Volatile.Read(ref generation)) return;
            int ms = Micros(Stopwatch.GetTimestamp() - __state.Start) / 1000;
            Interlocked.Exchange(ref completedSave, ((long)__state.Generation << 32) | (uint)ms);
        }

        private static void DrainSave()
        {
            long value = Interlocked.Exchange(ref completedSave, 0);
            if (value == 0 || (int)(value >> 32) != generation || !ZNet.instance || !ZNet.instance.IsServer()) return;
            int prep = (int)Math.Max(0, (ZNet.instance.SaveThreadStartTime - ZNet.instance.SaveStartTime) * 1000);
            int worker = (int)value;
            Diagnostics.Event(DiagEvent.WorldSave, prep + worker, prep, worker);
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

        private static void Observe(double now)
        {
            if (last == 0)
            {
                nextSample = now;
                nextReport = now + Window;
            }
            else if (now > last)
            {
                int us = (int)Math.Min(int.MaxValue, (now - last) * 1000000d);
                frames.Add(us);
                worstFrame = Math.Max(worstFrame, us);
                if (recording)
                {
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
            }
            last = now;
            if (Interlocked.Read(ref completedSave) != 0) DrainSave();
            bool spike = (worstFrame >= 100000 || worstTick >= 20000) && now >= nextSpike;
            bool due = now >= nextSample || now >= nextReport;
            if (spike || due)
            {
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
            worstFrame = worstTick = 0;
            if (now >= nextReport)
            {
                nextReport = now + Window;
                Report();
            }
        }

        private static Snapshot Read(double now)
        {
            var sample = new Snapshot { At = now, Zones = -1 };
            int gc = GC.CollectionCount(0);
            sample.Collections = gc;
            sample.Managed = (int)(Profiler.GetMonoUsedSizeLong() / 1024);
            sample.Allocated = (int)(Profiler.GetTotalAllocatedMemoryLong() / 1024);
            sample.Reserved = (int)(Profiler.GetTotalReservedMemoryLong() / 1024);
            sample.Characters = Character.GetAllCharacters().Count;
            sample.Instances = ZNetScene.instance.NrOfInstances();
            sample.Objects = ZDOMan.instance == null ? -1 : ZDOMan.instance.NrOfObjects();
            if (ZoneSystem.instance && zones != null)
            {
                var loaded = zones.GetValue(ZoneSystem.instance) as ICollection;
                if (loaded != null) sample.Zones = loaded.Count;
            }
            var net = ZNet.instance;
            sample.Peers = net.GetPeers().Count;
            float local, remote, sent, received;
            net.GetNetStats(out local, out remote, out sample.Ping, out sent, out received);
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
            Diagnostics.Event(DiagEvent.RuntimeSpike, worstFrame, worstTick,
                current.Managed - first.Managed, current.Instances - first.Instances);
            Diagnostics.Event(DiagEvent.SpikeContext, (int)((now - first.At) * 1000),
                current.Collections - first.Collections, current.Ping, current.Characters);
        }

        private static void Report()
        {
            frames.Report(DiagEvent.FrameWindow);
            ticks.Report(DiagEvent.FixedWindow);
            scripts.Report(DiagEvent.ScriptWindow);
            phase.Report(DiagEvent.FixedTailWindow);
            physics.Report(DiagEvent.PhysicsWindow);
            var latest = history[(cursor + history.Length - 1) % history.Length];
            if (latest.At <= lastWritten) return;
            lastWritten = latest.At;
            latest.Write();
            previousGC = latest.Collections;
        }
    }
}
