using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

namespace ValheimQoL
{
    // A disconnect may leave either the previous revision or our in-flight
    // edit on the server. Never replay a deletion against any other state.
    internal sealed class MapRemovals
    {
        private readonly string path;
        private readonly Dictionary<string, string[]> expected = new Dictionary<string, string[]>();
        private bool snapshotComplete;
        private bool dirty;
        private DateTime retryAfter;

        internal MapRemovals(string directory, long world, long player)
        {
            path = Path.Combine(directory, world + "." + player + ".removals");
            if (!File.Exists(path)) return;
            try
            {
                foreach (var line in File.ReadLines(path))
                {
                    var parts = line.Split(new[] { ' ' });
                    Guid id;
                    if (parts.Length != 3 || !Guid.TryParseExact(parts[0], "N", out id)) continue;
                    expected[parts[0]] = new[] { parts[1], parts[2] };
                }
            }
            catch (Exception e) { Diagnostics.Event(DiagEvent.MapJournalFailed, 1); Plugin.Log.LogWarning("Could not load pending map removals: " + e.Message); }
        }

        private static string Digest(SharedPin pin)
        {
            if (pin == null || pin.Deleted || !MapStore.Valid(pin)) return "-";
            using (var sha = SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(MapWire.Pin(pin).GetArray()));
        }

        internal void Remember(string id, SharedPin accepted, SharedPin pending)
        {
            if (pending != null && !pending.Deleted)
            {
                pending = pending.Copy();
                pending.Revision++;
            }
            expected[id] = new[] { Digest(accepted), Digest(pending) };
            dirty = true;
            Save();
        }

        internal bool Retry(SharedPin pin)
        {
            string[] states;
            if (!expected.TryGetValue(pin.Id, out states)) return false;
            string digest = Digest(pin);
            if (digest != "-" && Array.IndexOf(states, digest) >= 0) { Diagnostics.Count(DiagEvent.PinRestored); return true; }
            Forget(pin.Id);
            return false;
        }

        internal void Forget(string id)
        {
            if (expected.Remove(id)) dirty = true;
        }

        internal void FinishSnapshot(IEnumerable<string> active)
        {
            if (snapshotComplete) return;
            snapshotComplete = true;
            var absent = new HashSet<string>(expected.Keys);
            absent.ExceptWith(active);
            foreach (var id in absent) Forget(id);
        }

        internal void Save() { Write(false); }

        internal void Flush() { Write(true); }

        private void Write(bool force)
        {
            if (!dirty || (!force && DateTime.UtcNow < retryAfter)) return;
            try
            {
                if (expected.Count == 0)
                {
                    if (File.Exists(path)) File.Delete(path);
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    var temp = path + ".tmp";
                    using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                    using (var writer = new StreamWriter(file))
                    {
                        foreach (var pair in expected)
                            writer.WriteLine(pair.Key + " " + String.Join(" ", pair.Value));
                        writer.Flush();
                        file.Flush(true);
                    }
                    if (File.Exists(path)) File.Replace(temp, path, null);
                    else File.Move(temp, path);
                }
                dirty = false;
            }
            catch (Exception e)
            {
                // A full or read-only disk must not stall every map tick.
                retryAfter = DateTime.UtcNow.AddSeconds(5);
                Diagnostics.Event(DiagEvent.MapJournalFailed, 2);
                Plugin.Log.LogWarning("Could not save pending map removals: " + e.Message);
            }
        }
    }
}
