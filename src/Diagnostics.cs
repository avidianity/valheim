using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using BepInEx;
using BepInEx.Configuration;

namespace ValheimQoL
{
    // Main thread only, except CaptureUnityLog. No Unity calls or file work in event producers.
    internal static class Diagnostics
    {
        private enum Detail { Off, Error, Warning, Info, Debug }
        private static Detail level;
        internal static bool Enabled { get { return level != Detail.Off; } }
        internal static bool Central { get; private set; }
        internal static int UploadSeconds { get; private set; }
        internal static int Features { get; private set; }
        private static int local, interval;
        private static double next;
        private static DiagnosticStore store;
        // Left behind when the writer stalls at exit, after its log is already closed.
        private const string DrainMarker = "drain-timeout.flag";
        private static string root;

        private struct Metric
        {
            internal int Count, Peak, Slow;
            internal long Total;
        }
        private static readonly int Size = Enum.GetValues(typeof(DiagEvent)).Length;
        private static readonly Metric[] metrics = new Metric[Size];
        private const int DirectLimit = 8; // Per event code and second.
        private static readonly int[] bursts = new int[Size];
        private static readonly int[] tallies = new int[Size * 4];
        private static long window;
        private static int skipped;
        private static long reportedLoss, reportedSummaryFailures, reportedEvictions;

        // Unity can log from any thread. Keep only hashes, never the text.
        private sealed class RuntimeFault { internal int Kind, Message, Frame, Repeat; }
        private const int MaxRuntimeFaults = 64;
        private static readonly List<RuntimeFault> runtimeFaults = new List<RuntimeFault>(MaxRuntimeFaults);
        private static int runtimeDropped;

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
                int mb = Setting(config, "MaxStorageMB", 256, 1, 4096);
                if (!Enabled) return;
                Features = FeatureFlags();
                local = UnityEngine.Application.isBatchMode ? 0 : -1;
                root = Path.Combine(Paths.BepInExRootPath, "logs", "ValheimQoL");
                store = new DiagnosticStore(root, days, mb);
                reportedLoss = reportedSummaryFailures = reportedEvictions = 0;
                UnityEngine.Application.logMessageReceivedThreaded += CaptureUnityLog;
                TryFile(ReportLastDrain);
            }
            catch (Exception)
            {
                level = Detail.Off;
                Plugin.Log.LogWarning("Structured diagnostics unavailable.");
            }
        }

        private static void TryFile(Action work)
        {
            try { work(); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static void MarkDrainTimeout()
        {
            Directory.CreateDirectory(root);
            File.WriteAllText(Path.Combine(root, DrainMarker), "");
        }

        private static void ReportLastDrain()
        {
            var marker = Path.Combine(root, DrainMarker);
            if (!File.Exists(marker)) return;
            File.Delete(marker);
            Event(DiagEvent.WriterDrainTimeout);
        }

        private static int FeatureFlags()
        {
            bool[] enabled =
            {
                Plugin.EnabledSlots, Plugin.PlantingEnabled, Plugin.SharedMap, Plugin.ChestBuilding,
                Plugin.FirstPersonEnabled, Plugin.BuildToggleAllowed, Plugin.ChestCrafting, Plugin.VerticalMelee,
                Plugin.DepositKey != UnityEngine.KeyCode.None, Plugin.CartHandling, Plugin.BoatHandling,
                Plugin.RemoveActionSlowdown, Plugin.ChestPlanting, Plugin.RecoverableArrows,
                Plugin.BowAim, Plugin.ResponsiveBlock, Plugin.InventoryDeposit,
                Plugin.MassHarvest, Plugin.NeckDropBoost, Plugin.SleepProgress
            };
            int mask = 0;
            for (int i = 0; i < enabled.Length; i++)
                if (enabled[i]) mask |= 1 << i;
            return mask;
        }

        internal static int ConfigFlags()
        {
            return (int)level | (Central ? 16 : 0) | (Plugin.PerformanceSamples ? 32 : 0) |
                (Plugin.CameraDiagnostics ? 64 : 0);
        }

        internal static DiagRecord ConfigSnapshotRecord()
        {
            return new DiagRecord(DiagEvent.ConfigSnapshot, (int)Math.Round(Plugin.ParryWindow * 100f),
                (int)Math.Round(Plugin.BuildRadius * 10f), UploadSeconds, ConfigFlags(), 1);
        }

        internal static bool Allows(DiagEvent code)
        {
            return Enabled && (int)code > 0 && (int)code < Size && DiagRecord.Severity(code) <= (int)level;
        }

        internal static bool Remote(int peer, DiagRecord record)
        {
            if (!Central || peer <= 0 || !Allows(record.Code)) return false;
            if (store.Write(peer, record)) return true;
            ++skipped;
            return false;
        }

        // A tree fall or a respawning field changes many objects at once.
        private static int DirectLimitFor(DiagEvent code)
        {
            switch (code)
            {
                case DiagEvent.ResourceDestroyed:
                case DiagEvent.CropRegrown:
                case DiagEvent.CropStunted:
                    return 24;
                default:
                    return DirectLimit;
            }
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
            if (bursts[(int)code] >= DirectLimitFor(code)) { ++skipped; return; }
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

        // Count up to four outcomes of one event. The flush puts them in A to D.
        internal static void Tally(DiagEvent code, int bucket, int amount = 1)
        {
            if (!Allows(code) || (uint)bucket > 3u || amount <= 0) return;
            int i = (int)code * 4 + bucket;
            tallies[i] = (int)Math.Min(int.MaxValue, (long)tallies[i] + amount);
        }

        internal static long StartTimer()
        {
            return level >= Detail.Info ? Stopwatch.GetTimestamp() : 0;
        }

        internal static void Elapsed(DiagEvent code, long start)
        {
            if (start == 0 || !Allows(code)) return;
            long delta = Stopwatch.GetTimestamp() - start;
            if (delta < 0) delta = 0;
            int us = (int)Math.Min(int.MaxValue, delta * 1000000.0 / Stopwatch.Frequency);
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
            Array.Clear(tallies, 0, tallies.Length);
            next = 0;
            skipped = 0;
        }

        internal static void FlushMetrics()
        {
            if (!Enabled) return;
            // A new server must not receive errors from before the connection.
            DrainRuntimeFaults();
            for (int i = 1; i < Size; ++i)
            {
                FlushMetric(i);
                FlushTally(i);
            }
            int lost = skipped;
            skipped = 0;
            if (lost > 0) Event(DiagEvent.DiagnosticsDropped, lost);
        }

        private static void FlushMetric(int i)
        {
            var m = metrics[i];
            if (m.Count == 0) return;
            metrics[i] = new Metric();
            Emit(new DiagRecord((DiagEvent)i, (int)(m.Total / m.Count), m.Peak, m.Slow, 0, m.Count));
        }

        private static void FlushTally(int code)
        {
            int i = code * 4;
            int a = tallies[i], b = tallies[i + 1], c = tallies[i + 2], d = tallies[i + 3];
            long total = (long)a + b + c + d;
            if (total == 0) return;
            Array.Clear(tallies, i, 4);
            Emit(new DiagRecord((DiagEvent)code, a, b, c, d, (int)Math.Min(int.MaxValue, total)));
        }

        private static int FaultKind(UnityEngine.LogType type)
        {
            switch (type)
            {
                case UnityEngine.LogType.Error: return 1;
                case UnityEngine.LogType.Assert: return 2;
                case UnityEngine.LogType.Exception: return 3;
                default: return 0;
            }
        }

        // FNV-1a. Matches the standard byte hash for ASCII text.
        private static int StableHash(string text)
        {
            uint hash = 2166136261u;
            foreach (char c in text) hash = unchecked((hash ^ c) * 16777619u);
            return unchecked((int)hash);
        }

        private static string FirstFrame(string stackTrace)
        {
            string text = (stackTrace ?? "").TrimStart();
            int end = text.IndexOf('\n');
            return (end < 0 ? text : text.Substring(0, end)).TrimEnd();
        }

        // Called on any thread. The main thread writes the records later.
        internal static void CaptureUnityLog(string condition, string stackTrace, UnityEngine.LogType type)
        {
            int kind = FaultKind(type);
            if (kind == 0 || !Enabled) return;
            QueueFault(kind, StableHash(condition ?? ""), StableHash(FirstFrame(stackTrace)));
        }

        private static void QueueFault(int kind, int message, int frame)
        {
            lock (runtimeFaults)
            {
                var known = runtimeFaults.Find(f => f.Kind == kind && f.Message == message && f.Frame == frame);
                if (known != null) known.Repeat = (int)Math.Min(int.MaxValue, known.Repeat + 1L);
                else if (runtimeFaults.Count < MaxRuntimeFaults)
                    runtimeFaults.Add(new RuntimeFault { Kind = kind, Message = message, Frame = frame, Repeat = 1 });
                else Interlocked.Increment(ref runtimeDropped);
            }
        }

        private static void DrainRuntimeFaults()
        {
            skipped += Interlocked.Exchange(ref runtimeDropped, 0);
            RuntimeFault[] faults;
            lock (runtimeFaults)
            {
                if (runtimeFaults.Count == 0) return;
                faults = runtimeFaults.ToArray();
                runtimeFaults.Clear();
            }
            foreach (var f in faults) Event(DiagEvent.RuntimeError, f.Kind, f.Message, f.Frame, f.Repeat);
        }

        internal static void Tick(double now)
        {
            if (!Enabled) return;
            DrainRuntimeFaults();
            if (next == 0) next = now + interval;
            if (now >= next)
            {
                next = now + interval;
                FlushMetrics();
                ReportWriterIssues();
                if (Allows(DiagEvent.SessionHealth))
                    Event(DiagEvent.SessionHealth, (int)(GC.GetTotalMemory(false) / 1048576), GC.CollectionCount(0));
            }
            DiagnosticWire.Tick(now);
        }

        private static void ReportWriterIssues()
        {
            long losses = store.Dropped;
            long failures = store.SummaryFailures;
            if (losses > reportedLoss)
                Plugin.Log.LogWarning("Structured diagnostics lost records. Check log folder access and disk space. Total " + losses);
            if (failures > reportedSummaryFailures)
                Plugin.Log.LogWarning("Diagnostic summary updates failed. Check JSONL files for current records. Total " + failures);
            reportedLoss = losses;
            reportedSummaryFailures = failures;
            ReportEvictions(store.EvictedFiles);
        }

        private static void ReportEvictions(long evicted)
        {
            if (evicted <= reportedEvictions) return;
            // Event ignores this once Stop has turned logging off.
            Event(DiagEvent.WriterEviction, (int)Math.Min(int.MaxValue, evicted - reportedEvictions));
            Plugin.Log.LogWarning("Diagnostic storage budget removed unexpired log files. Raise MaxStorageMB to keep more. Total " + evicted);
            reportedEvictions = evicted;
        }

        internal static void Stop()
        {
            if (!Enabled) return;
            UnityEngine.Application.logMessageReceivedThreaded -= CaptureUnityLog;
            DiagnosticWire.Shutdown();
            FlushMetrics();
            Event(DiagEvent.Shutdown);
            level = Detail.Off;
            store.Dispose();
            ReportWriterIssues();
            if (store.DrainTimedOut)
            {
                Plugin.Log.LogWarning("Structured diagnostics background writer timed out draining on shutdown.");
                TryFile(MarkDrainTimeout);
            }
            store = null;
        }
    }
}
