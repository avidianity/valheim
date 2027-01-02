using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace ValheimQoL
{
    internal sealed class DiagnosticStore : IDisposable
    {
        private struct Entry { internal int Peer; internal DiagRecord Record; }
        private const int Capacity = 4096, BatchSize = 256;
        private readonly Queue<Entry> queue = new Queue<Entry>(Capacity);
        private readonly Thread worker;
        private bool stopping;
        private long dropped;
        internal long Dropped { get { return Interlocked.Read(ref dropped); } }
        private long summaryFailures;
        internal long SummaryFailures { get { return Interlocked.Read(ref summaryFailures); } }
        private long evictedFiles;
        internal long EvictedFiles { get { return Interlocked.Read(ref evictedFiles); } }
        internal bool DrainTimedOut { get; private set; }

        private readonly string root;
        private readonly int days;
        private readonly long budget;
        private readonly string session = Guid.NewGuid().ToString("N");
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private static readonly string[] Levels = { "", "error", "warn", "info", "debug" };
        private static readonly Regex Owned = new Regex(
            @"\A(?:summary(?:\.[a-f0-9]{32})?\.json(?:\.tmp)?|(?:local|server|player-(?:0[1-9]|[1-9][0-9]+))(?:\.[0-9]{18,19})?\.jsonl)\z");

        private static readonly Regex Rotated = new Regex(@"\.[0-9]{18,19}\.jsonl\z");

        private sealed class DayStats
        {
            internal long Records;
            internal readonly long[] Totals = new long[5];
            internal readonly Dictionary<DiagEvent, long> Events = new Dictionary<DiagEvent, long>();
        }

        // Only the writer touches disk and maintains these daily counters. Keep
        // each day so a late record cannot restart a summary already on disk.
        private DateTime day, today;
        private long used, lastRotation;
        private DayStats stats;
        private readonly Dictionary<DateTime, DayStats> history = new Dictionary<DateTime, DayStats>();
        // Streams known to end with a complete line.
        private readonly HashSet<string> intact = new HashSet<string>(StringComparer.Ordinal);

        internal static Action<Thread> StartWorker = thread => thread.Start();
        internal static Func<DateTime> UtcNow = () => DateTime.UtcNow;

        internal DiagnosticStore(string root, int days, int maxMB)
        {
            this.root = root;
            this.days = Math.Max(1, days);
            budget = Math.Max(1, maxMB) * 1048576L;
            try
            {
                worker = new Thread(Run) { IsBackground = true, Name = "ValheimQoL diagnostics" };
                StartWorker(worker);
            }
            catch (Exception) { worker = null; }
        }

        // False means this record will never reach the disk.
        internal bool Write(int peer, DiagRecord record)
        {
            lock (queue)
            {
                if (stopping) return false;
                if (worker == null || queue.Count == Capacity) { Interlocked.Increment(ref dropped); return false; }
                queue.Enqueue(new Entry { Peer = peer, Record = record });
                if (queue.Count == 1 || queue.Count == BatchSize) Monitor.Pulse(queue);
                return true;
            }
        }

        public void Dispose()
        {
            lock (queue)
            {
                if (stopping) return;
                stopping = true;
                Monitor.Pulse(queue);
            }
            // Give queued entries a chance to drain, even during scene teardown.
            if (worker == null) return;
            bool drained = worker.Join(2000);
            DrainTimedOut = !drained;
        }

        private void Run()
        {
            var batch = new List<Entry>(BatchSize);
            for (;;)
            {
                ReadBatch(batch);
                SaveBatch(batch);
                lock (queue)
                {
                    if (stopping && queue.Count == 0) return;
                }
            }
        }

        private void ReadBatch(List<Entry> batch)
        {
            batch.Clear();
            lock (queue)
            {
                // Wake periodically even without traffic for UTC rollover.
                if (!stopping && queue.Count == 0 && today != DateTime.MinValue)
                    Monitor.Wait(queue, 60000);
                if (!stopping && queue.Count > 0 && queue.Count < BatchSize)
                    Monitor.Wait(queue, 250);
                int count = Math.Min(queue.Count, BatchSize);
                for (int i = 0; i < count; i++) batch.Add(queue.Dequeue());
            }
        }

        private void PrepareDay(DateTime date)
        {
            if (date != day)
            {
                day = date;
                if (!history.TryGetValue(date, out stats)) history[date] = stats = new DayStats();
                intact.Clear();
            }
            Reserve(0);
        }

        // Retention follows the clock, not the dates of records that arrive late.
        private void FollowClock()
        {
            var now = UtcNow().Date;
            if (now == today) return;
            today = now;
            foreach (var old in history.Keys.Where(Expired).ToList()) history.Remove(old);
            used = budget + 1; // Sweep expired folders before the next write.
        }

        private bool Expired(DateTime date)
        {
            return (today - date).Days >= days;
        }

        private static DateTime RecordDay(DiagRecord record)
        {
            return record.UtcTicks > 0 ? new DateTime(record.UtcTicks, DateTimeKind.Utc).Date : UtcNow().Date;
        }

        // Entries queued before midnight can drain after it. File them by their own date.
        private void SaveBatch(List<Entry> batch)
        {
            FollowClock();
            if (batch.Count == 0) SaveDay(today, batch);
            foreach (var group in batch.GroupBy(e => RecordDay(e.Record)).OrderBy(g => g.Key))
            {
                // Writing these would bring back a folder that retention removed.
                if (Expired(group.Key)) Interlocked.Add(ref dropped, group.Count());
                else SaveDay(group.Key, group.ToList());
            }
        }

        private void SaveDay(DateTime date, List<Entry> entries)
        {
            try
            {
                PrepareDay(date);
                if (entries.Count != 0) SaveStreams(entries);
            }
            catch (Exception)
            {
                used = budget + 1; // Recount after a failed scan or summary replacement.
                Interlocked.Add(ref dropped, entries.Count);
            }
        }

        private void SaveStreams(List<Entry> entries)
        {
            var dir = Directory.CreateDirectory(Path.Combine(root, day.ToString("yyyy-MM-dd", Invariant)));
            CheckPath(dir);
            foreach (var group in entries.GroupBy(e => e.Peer))
            {
                try { SaveStream(dir.FullName, group); }
                catch (Exception)
                {
                    // A locked player file need not suppress other players.
                    used = budget + 1;
                    Interlocked.Add(ref dropped, group.Count());
                }
            }
            // A summary failure does not lose the already appended records.
            try { SaveSummary(dir.FullName); }
            catch (Exception)
            {
                Interlocked.Increment(ref summaryFailures);
                used = budget + 1;
            }
        }

        private void SaveStream(string dir, IGrouping<int, Entry> group)
        {
            var lines = new StringBuilder();
            foreach (var e in group) FormatLine(lines, e);
            var name = group.Key == 0 ? "server" : group.Key < 0 ? "local" :
                "player-" + group.Key.ToString("D2", Invariant);
            Append(Path.Combine(dir, name), Encoding.UTF8.GetBytes(lines.ToString()));
            foreach (var e in group)
            {
                var r = e.Record;
                long n;
                stats.Events.TryGetValue(r.Code, out n);
                stats.Events[r.Code] = n + r.Count;
                ++stats.Totals[r.Level]; // Severity totals count rows. Event totals retain units such as bytes.
                stats.Records++;
            }
        }

        private void FormatLine(StringBuilder lines, Entry e)
        {
            var r = e.Record;
            lines.AppendFormat(Invariant,
                @"{{""utc"":""{0:o}"",""session"":""{1}"",""version"":""{2}"",""peer"":{3}," +
                @"""level"":""{4}"",""event"":""{5}"",""count"":{6},""a"":{7},""b"":{8},""c"":{9},""d"":{10},""age"":{11},""seq"":{12}}}" + "\n",
                new DateTime(r.UtcTicks, DateTimeKind.Utc), session, Plugin.Version, e.Peer,
                Levels[r.Level], r.Code, r.Count, r.A, r.B, r.C, r.D, r.AgeMs, r.Seq);
        }

        private void Append(string stem, byte[] data)
        {
            Reserve(data.Length + 1);
            var file = new FileInfo(stem + ".jsonl");
            if (file.Exists)
            {
                CheckPath(file);
                if (file.Length + data.Length > budget / 4)
                {
                    long stamp = Math.Max(DateTime.UtcNow.Ticks, lastRotation + 1);
                    string target = stem + "." + stamp.ToString(Invariant) + ".jsonl";
                    while (File.Exists(target)) target = stem + "." + (++stamp).ToString(Invariant) + ".jsonl";
                    lastRotation = stamp;
                    file.MoveTo(target);
                }
            }
            WriteLines(stem + ".jsonl", data); // MoveTo points file at the rotated segment.
        }

        // A crash can leave half a row at the end. Close it before the first append
        // so that it cannot merge with a new row. Check again after a failed write.
        private void WriteLines(string path, byte[] data)
        {
            bool known = intact.Remove(path);
            using (var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read))
            {
                long before = stream.Length;
                if (!known && EndsMidLine(stream)) data = new[] { (byte)'\n' }.Concat(data).ToArray();
                stream.Seek(0, SeekOrigin.End);
                stream.Write(data, 0, data.Length);
                used += stream.Length - before;
            }
            intact.Add(path);
        }

        private static bool EndsMidLine(FileStream stream)
        {
            if (stream.Length == 0) return false;
            stream.Seek(-1, SeekOrigin.End);
            return stream.ReadByte() != '\n';
        }

        private void SaveSummary(string dir)
        {
            var counts = string.Join(",", stats.Events.Select(p =>
                string.Format(Invariant, @"""{0}"":{1}", p.Key, p.Value)));
            var json = string.Format(Invariant,
                @"{{""session"":""{0}"",""version"":""{1}"",""updatedUtc"":""{2:o}"",""records"":{3}," +
                @"""errors"":{4},""warnings"":{5},""info"":{6},""debug"":{7},""dropped"":{8},""evicted"":{9},""events"":{{{10}}}}}" + "\n",
                session, Plugin.Version, DateTime.UtcNow, stats.Records, stats.Totals[1], stats.Totals[2],
                stats.Totals[3], stats.Totals[4], Dropped, EvictedFiles, counts);
            var bytes = Encoding.UTF8.GetBytes(json);
            // A restart replaces the latest summary, never one from an earlier session.
            ReplaceFile(Path.Combine(dir, "summary." + session + ".json"), bytes);
            ReplaceFile(Path.Combine(dir, "summary.json"), bytes);
        }

        private void ReplaceFile(string path, byte[] bytes)
        {
            Reserve(bytes.Length);
            var file = new FileInfo(path);
            var temp = new FileInfo(file.FullName + ".tmp");
            long previous = 0;
            if (temp.Exists) { CheckPath(temp); previous += temp.Length; }
            if (file.Exists) { CheckPath(file); previous += file.Length; }
            File.WriteAllBytes(temp.FullName, bytes);
            if (file.Exists) File.Replace(temp.FullName, file.FullName, null);
            else File.Move(temp.FullName, file.FullName);
            used += bytes.Length - previous;
        }

        private static void CheckPath(FileSystemInfo path)
        {
            if ((path.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException();
        }

        // Scan on startup, UTC rollover, I/O failure or budget pressure. Account
        // for both summary files during replacement. Leave foreign files alone.
        private void Reserve(int bytes)
        {
            if (used + bytes <= budget) return;
            used = 0;
            var files = new List<FileInfo>();
            var folder = Directory.CreateDirectory(root);
            CheckPath(folder);
            foreach (var dir in folder.GetDirectories()) ScanDay(dir, files);
            // Oldest date first, then finished segments before streams still in use.
            foreach (var file in files
                .OrderBy(f => f.DirectoryName, StringComparer.Ordinal)
                .ThenBy(f => IsActiveToday(f) ? 1 : 0)
                .ThenBy(f => f.LastWriteTimeUtc))
            {
                if (used + bytes <= budget) break;
                try
                {
                    long len = file.Length;
                    file.Delete();
                    used -= len;
                    Interlocked.Increment(ref evictedFiles);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            if (used + bytes > budget) throw new IOException();
        }

        private static bool IsActiveToday(FileInfo file)
        {
            return file.Directory.Name == UtcNow().ToString("yyyy-MM-dd", Invariant) && !Rotated.IsMatch(file.Name);
        }

        private void ScanDay(DirectoryInfo dir, List<FileInfo> files)
        {
            DateTime date;
            if (!DateTime.TryParseExact(dir.Name, "yyyy-MM-dd", Invariant, DateTimeStyles.None, out date)
                || (dir.Attributes & FileAttributes.ReparsePoint) != 0) return;
            var entries = TryGetFiles(dir);
            if (entries == null) return;
            bool expired = Expired(date);
            foreach (var file in entries.Where(IsLogFile))
            {
                if (expired) TryDeleteExpired(file);
                else { files.Add(file); used += file.Length; }
            }
            if (date < today && date != day) TryDeleteEmptyDir(dir); // The open day may still be empty.
        }

        private static FileInfo[] TryGetFiles(DirectoryInfo dir)
        {
            try { return dir.GetFiles(); }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private void TryDeleteExpired(FileInfo file)
        {
            try { file.Delete(); }
            catch (IOException) { used += file.Length; }
            catch (UnauthorizedAccessException) { used += file.Length; }
        }

        private static void TryDeleteEmptyDir(DirectoryInfo dir)
        {
            try { if (!dir.EnumerateFileSystemInfos().Any()) dir.Delete(); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static bool IsLogFile(FileInfo file)
        {
            return Owned.IsMatch(file.Name) && (file.Attributes & FileAttributes.ReparsePoint) == 0;
        }
    }
}
