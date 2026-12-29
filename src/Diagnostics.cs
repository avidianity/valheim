using System;
using System.Diagnostics;
using System.IO;
using BepInEx;
using BepInEx.Configuration;

namespace ValheimQoL
{
    // Main thread only. No Unity calls or file work in event producers.
    internal static class Diagnostics
    {
        private enum Detail { Off, Error, Warning, Info, Debug }
        private static Detail level;
        internal static bool Enabled { get { return level != Detail.Off; } }
        internal static bool Central { get; private set; }
        internal static int UploadSeconds { get; private set; }
        internal static int Features { get; private set; }
        private static int local, interval;
        private static float next;
        private static DiagnosticStore store;

        private struct Metric
        {
            internal int Count, Peak, Slow;
            internal long Total;
        }
        private const int Size = (int)DiagEvent.DiagnosticsDropped + 1;
        private static readonly Metric[] metrics = new Metric[Size];
        private static readonly int[] bursts = new int[Size];
        private static long window;
        private static int skipped;
        private static long reportedLoss;

        private static int Setting(ConfigFile config, string name, int value, int min, int max)
        {
            return config.Bind("Diagnostics", name, value, new ConfigDescription(name,
                new AcceptableValueRange<int>(min, max))).Value;
        }

        internal static void Start(ConfigFile config)
        {
            try
            {
                level = config.Bind("Diagnostics", "Level", Detail.Info, "Structured log detail on this machine.").Value;
                Central = config.Bind("Diagnostics", "Centralized", true,
                    "Allow numeric mod diagnostics between compatible clients and host. Disable for local only.").Value;
                UploadSeconds = Setting(config, "UploadSeconds", 30, 2, 300);
                interval = Setting(config, "SummarySeconds", 60, 10, 600);
                int days = Setting(config, "RetentionDays", 14, 1, 365);
                int mb = Setting(config, "MaxStorageMB", 100, 1, 2048);
                if (!Enabled) return;
                Features = FeatureFlags();
                local = UnityEngine.Application.isBatchMode ? 0 : -1;
                store = new DiagnosticStore(Path.Combine(Paths.BepInExRootPath, "logs", "ValheimQoL"), days, mb);
            }
            catch (Exception)
            {
                level = Detail.Off;
                Plugin.Log.LogWarning("Structured diagnostics unavailable.");
            }
        }

        private static int FeatureFlags()
        {
            return (Plugin.EnabledSlots ? 1 : 0) | (Plugin.PlantingEnabled ? 2 : 0) |
                (Plugin.SharedMap ? 4 : 0) | (Plugin.ChestBuilding ? 8 : 0) |
                (Plugin.FirstPersonEnabled ? 16 : 0) | (Plugin.BuildToggleAllowed ? 32 : 0) |
                (Plugin.ChestCrafting ? 64 : 0);
        }

        internal static bool Allows(DiagEvent code)
        {
            return Enabled && (int)code > 0 && (int)code < Size && DiagRecord.Severity(code) <= (int)level;
        }

        internal static void Remote(int peer, DiagRecord record)
        {
            if (Central && peer > 0 && Allows(record.Code)) store.Write(peer, record);
        }

        internal static void Event(DiagEvent code, int a = 0, int b = 0, int c = 0, int d = 0)
        {
            if (!Allows(code)) return;
            long now = Stopwatch.GetTimestamp();
            if (now >= window)
            {
                Array.Clear(bursts, 0, Size);
                window = now + Stopwatch.Frequency;
            }
            if (bursts[(int)code] >= 8) { ++skipped; return; }
            ++bursts[(int)code];
            Emit(new DiagRecord(code, a, b, c, d, 1));
        }

        private static void Emit(DiagRecord record)
        {
            try
            {
                store.Write(local, record);
                if (Central) DiagnosticWire.Enqueue(record);
            }
            catch (Exception) { ++skipped; }
        }

        internal static void Count(DiagEvent code, int amount = 1)
        {
            if (!Allows(code) || amount <= 0) return;
            int i = (int)code;
            metrics[i].Count = (int)Math.Min(int.MaxValue, (long)metrics[i].Count + amount);
        }

        internal static long StartTimer()
        {
            return level >= Detail.Info ? Stopwatch.GetTimestamp() : 0;
        }

        internal static void Elapsed(DiagEvent code, long start)
        {
            if (start == 0 || !Allows(code)) return;
            int us = (int)Math.Min(int.MaxValue, (Stopwatch.GetTimestamp() - start) * 1000000.0 / Stopwatch.Frequency);
            int i = (int)code;
            if (metrics[i].Count == int.MaxValue) return;
            ++metrics[i].Count;
            metrics[i].Total += us;
            metrics[i].Peak = Math.Max(metrics[i].Peak, us);
            if (us > 5000) ++metrics[i].Slow;
        }

        internal static void ResetMetrics()
        {
            Array.Clear(metrics, 0, Size);
            Array.Clear(bursts, 0, Size);
            next = 0;
            skipped = 0;
        }

        internal static void FlushMetrics()
        {
            if (!Enabled) return;
            for (int i = 1; i < Size; ++i)
            {
                var m = metrics[i];
                if (m.Count == 0) continue;
                metrics[i] = new Metric();
                Emit(new DiagRecord((DiagEvent)i, (int)(m.Total / m.Count), m.Peak, m.Slow, 0, m.Count));
            }
            int lost = skipped;
            skipped = 0;
            if (lost > 0) Event(DiagEvent.DiagnosticsDropped, lost);
        }

        internal static void Tick(float now)
        {
            if (!Enabled) return;
            if (next == 0) next = now + interval;
            if (now >= next)
            {
                next = now + interval;
                FlushMetrics();
                long losses = store.Dropped;
                if (losses > reportedLoss)
                {
                    reportedLoss = losses;
                    Plugin.Log.LogWarning("Structured diagnostics lost records. Check log folder access and disk space. Total " + losses);
                }
                if (Allows(DiagEvent.SessionHealth))
                    Event(DiagEvent.SessionHealth, (int)(GC.GetTotalMemory(false) / 1048576), GC.CollectionCount(0));
            }
            DiagnosticWire.Tick(now);
        }

        internal static void Stop()
        {
            if (!Enabled) return;
            DiagnosticWire.Shutdown();
            FlushMetrics();
            Event(DiagEvent.Shutdown);
            level = Detail.Off;
            store.Dispose();
            store = null;
        }
    }
}
