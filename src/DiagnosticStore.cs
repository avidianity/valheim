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

        private readonly string root;
        private readonly int days;
        private readonly long budget;
        private readonly string session = Guid.NewGuid().ToString("N");
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
        private static readonly string[] Levels = { "", "error", "warn", "info", "debug" };
        private static readonly Regex Owned = new Regex(
            @"\A(?:summary\.json(?:\.tmp)?|(?:local|server|player-(?:0[1-9]|[1-9][0-9]+))(?:\.[0-9]{18,19})?\.jsonl)\z");

        // Only the writer touches disk and maintains these daily counters.
        private DateTime day;
        private long used, records, lastRotation;
        private readonly long[] totals = new long[5];
        private readonly Dictionary<DiagEvent, long> events = new Dictionary<DiagEvent, long>();

        internal static Action<Thread> StartWorker = thread => thread.Start();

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

        internal void Write(int peer, DiagRecord record)
        {
            lock (queue)
            {
                if (stopping) return;
                if (worker == null || queue.Count == Capacity) { Interlocked.Increment(ref dropped); return; }
                queue.Enqueue(new Entry { Peer = peer, Record = record });
                if (queue.Count == 1 || queue.Count == BatchSize) Monitor.Pulse(queue);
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
            if (worker != null) worker.Join(2000);
        }

        private void Run()
        {
            var batch = new List<Entry>(BatchSize);
            for (;;)
            {
                ReadBatch(batch);
                try
                {
                    PrepareDay(DateTime.UtcNow.Date);
                    if (batch.Count != 0) SaveBatch(batch);
                }
                catch (Exception)
                {
                    used = budget + 1; // Recount after a failed scan or summary replacement.
                    Interlocked.Add(ref dropped, batch.Count);
                }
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
                if (!stopping && queue.Count == 0 && day != DateTime.MinValue)
                    Monitor.Wait(queue, 60000);
                if (!stopping && queue.Count > 0 && queue.Count < BatchSize)
                    Monitor.Wait(queue, 250);
                int count = Math.Min(queue.Count, BatchSize);
                for (int i = 0; i < count; i++) batch.Add(queue.Dequeue());
            }
        }

        private void PrepareDay(DateTime today)
        {
            if (today != day)
            {
                day = today;
                records = 0;
                Array.Clear(totals, 0, totals.Length);
                events.Clear();
                used = budget + 1;
            }
            Reserve(0);
        }

        private void SaveBatch(List<Entry> batch)
        {
            var dir = Directory.CreateDirectory(Path.Combine(root, day.ToString("yyyy-MM-dd", Invariant)));
            CheckPath(dir);
            foreach (var group in batch.GroupBy(e => e.Peer))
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
            batch.Clear();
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
                events.TryGetValue(r.Code, out n);
                events[r.Code] = n + r.Count;
                ++totals[r.Level]; // Severity totals count rows. Event totals retain units such as bytes.
                records++;
            }
        }

        private void FormatLine(StringBuilder lines, Entry e)
        {
            var r = e.Record;
            lines.AppendFormat(Invariant,
                @"{{""utc"":""{0:o}"",""session"":""{1}"",""version"":""{2}"",""peer"":{3}," +
                @"""level"":""{4}"",""event"":""{5}"",""count"":{6},""a"":{7},""b"":{8},""c"":{9},""d"":{10}}}" + "\n",
                new DateTime(r.UtcTicks, DateTimeKind.Utc), session, Plugin.Version, e.Peer,
                Levels[r.Level], r.Code, r.Count, r.A, r.B, r.C, r.D);
        }

        private void Append(string stem, byte[] data)
        {
            Reserve(data.Length);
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
            using (var stream = new FileStream(stem + ".jsonl", FileMode.Append, FileAccess.Write, FileShare.Read))
                stream.Write(data, 0, data.Length);
            used += data.Length;
        }

        private void SaveSummary(string dir)
        {
            var counts = string.Join(",", events.Select(p =>
                string.Format(Invariant, @"""{0}"":{1}", p.Key, p.Value)));
            var json = string.Format(Invariant,
                @"{{""session"":""{0}"",""version"":""{1}"",""updatedUtc"":""{2:o}"",""records"":{3}," +
                @"""errors"":{4},""warnings"":{5},""info"":{6},""debug"":{7},""dropped"":{8},""events"":{{{9}}}}}" + "\n",
                session, Plugin.Version, DateTime.UtcNow, records, totals[1], totals[2], totals[3], totals[4],
                Dropped, counts);
            var bytes = Encoding.UTF8.GetBytes(json);
            Reserve(bytes.Length);
            var file = new FileInfo(Path.Combine(dir, "summary.json"));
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
            foreach (var file in files
                .OrderBy(f => f.Name.StartsWith("player-", StringComparison.Ordinal) ? 0 : 1)
                .ThenBy(f => f.DirectoryName, StringComparer.Ordinal)
                .ThenBy(f => f.LastWriteTimeUtc))
            {
                if (used + bytes <= budget) break;
                try
                {
                    long len = file.Length;
                    file.Delete();
                    used -= len;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            if (used + bytes > budget) throw new IOException();
        }

        private void ScanDay(DirectoryInfo dir, List<FileInfo> files)
        {
            DateTime date;
            if (!DateTime.TryParseExact(dir.Name, "yyyy-MM-dd", Invariant, DateTimeStyles.None, out date)
                || (dir.Attributes & FileAttributes.ReparsePoint) != 0) return;
            var entries = TryGetFiles(dir);
            if (entries == null) return;
            bool expired = (day - date).Days >= days;
            foreach (var file in entries.Where(IsLogFile))
            {
                if (expired) TryDeleteExpired(file);
                else { files.Add(file); used += file.Length; }
            }
            if (date < day) TryDeleteEmptyDir(dir);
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
