using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

namespace ValheimQoL
{
    internal sealed class SharedPin
    {
        public string Id, Name;
        public int Type;
        public Vector3 Position;
        public bool Checked, Deleted;
        public int Revision;

        internal SharedPin Copy() { return (SharedPin)MemberwiseClone(); }
    }

    internal sealed class MapStore
    {
        private const int Magic = 0x01514D56; // VMQ, version 1
        private const int MaxLive = 4096, MaxRecords = 65536;
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        private readonly string path;
        private readonly int pixels;
        private readonly Dictionary<string, SharedPin> records = new Dictionary<string, SharedPin>();
        private int live;
        private bool recovered;
        internal readonly byte[] Area;
        internal bool Dirty { get; private set; }
        internal bool Recovered { get { return recovered; } }

        internal IEnumerable<SharedPin> Pins
        {
            get
            {
                foreach (var pin in records.Values)
                    if (!pin.Deleted) yield return pin.Copy();
            }
        }

        internal MapStore(string path, int pixels)
        {
            if (pixels <= 0 || pixels > 8192 * 8192) throw new ArgumentOutOfRangeException("pixels");
            this.path = Path.GetFullPath(path);
            this.pixels = pixels;
            Area = new byte[(pixels + 7) / 8];
            if (File.Exists(this.path))
            {
                try { Load(this.path); return; }
                catch (InvalidDataException)
                {
                    if (!File.Exists(this.path + ".bak")) throw;
                    records.Clear();
                    live = 0;
                }
            }
            if (File.Exists(this.path + ".bak"))
            {
                Load(this.path + ".bak");
                recovered = Dirty = true;
            }
        }

        // Offset is in bytes. Pixel n occupies bit (n % 8), low bit first.
        internal bool Merge(int offset, byte[] bits)
        {
            if (bits == null || offset < 0 || offset > Area.Length - bits.Length) return false;
            bool changed = false;
            for (int i = 0; i < bits.Length; i++)
            {
                int index = offset + i;
                int value = Area[index] | bits[i];
                if (index == Area.Length - 1 && pixels % 8 != 0)
                    value &= (1 << (pixels % 8)) - 1;
                if (Area[index] == value) continue;
                Area[index] = (byte)value;
                changed = Dirty = true;
            }
            return changed;
        }

        internal static bool Manual(int type)
        {
            return (type >= 0 && type <= 3) || type == 6;
        }

        internal static bool Valid(SharedPin pin)
        {
            Guid id;
            if (pin == null || pin.Id == null || pin.Id.Length != 32 ||
                !Guid.TryParseExact(pin.Id, "N", out id) || id == Guid.Empty ||
                id.ToString("N") != pin.Id || pin.Revision < 0) return false;
            return ValidContent(pin.Type, pin.Name, pin.Position);
        }

        internal static bool ValidContent(int type, string name, Vector3 pos)
        {
            if (!Manual(type) || name == null || name.Length > 64 ||
                name.TrimStart((char[])null).StartsWith("!", StringComparison.Ordinal)) return false;
            return ValidLabel(name) && Math.Abs(pos.x) <= 12000 && Math.Abs(pos.z) <= 12000 && Math.Abs(pos.y) <= 10000;
        }

        private static bool ValidLabel(string name)
        {
            foreach (char c in name)
                if (Char.IsControl(c) || c == '<' || c == '>' || c == '$') return false;
            try { Utf8.GetByteCount(name); }
            catch (EncoderFallbackException) { return false; }
            return true;
        }

        internal SharedPin Edit(SharedPin proposed)
        {
            bool applied;
            return TryEdit(proposed, out applied);
        }

        internal SharedPin TryEdit(SharedPin proposed, out bool applied)
        {
            applied = false;
            if (!Valid(proposed)) return null;
            SharedPin current;
            if (records.TryGetValue(proposed.Id, out current))
            {
                // A stale create or edit must never resurrect a deleted pin.
                if (!CanRevise(current, proposed) || Unchanged(current, proposed)) return current.Copy();
                if (proposed.Deleted) live--;
            }
            else
            {
                SharedPin existing;
                if (!CanCreate(proposed, out existing)) return existing;
                live++;
            }
            var accepted = proposed.Copy();
            if (accepted.Deleted) accepted.Name = "";
            accepted.Revision++;
            records[accepted.Id] = accepted;
            applied = Dirty = true;
            return accepted.Copy();
        }

        private bool CanCreate(SharedPin proposed, out SharedPin existing)
        {
            existing = null;
            if (proposed.Revision != 0 || proposed.Deleted) return false;
            var duplicate = FindDuplicate(proposed);
            if (duplicate != null) { existing = duplicate.Copy(); return false; }
            return live < MaxLive && records.Count < MaxRecords;
        }

        private static bool Unchanged(SharedPin current, SharedPin proposed)
        {
            return !proposed.Deleted && current.Type == proposed.Type && current.Checked == proposed.Checked &&
                current.Name == proposed.Name && current.Position.Equals(proposed.Position);
        }

        private static bool CanRevise(SharedPin current, SharedPin proposed)
        {
            return !current.Deleted && proposed.Revision == current.Revision &&
                current.Revision < Int32.MaxValue;
        }

        internal bool IsCurrent(SharedPin snapshot)
        {
            SharedPin current;
            return records.TryGetValue(snapshot.Id, out current) && !current.Deleted &&
                current.Revision == snapshot.Revision;
        }

        private SharedPin FindDuplicate(SharedPin proposed)
        {
            foreach (var pin in records.Values)
                if (!pin.Deleted && pin.Type == proposed.Type && pin.Name == proposed.Name &&
                    pin.Checked == proposed.Checked && pin.Position.Equals(proposed.Position))
                    return pin;
            return null;
        }

        private void Load(string source)
        {
            using (var file = File.OpenRead(source))
            using (var reader = new BinaryReader(file, Utf8))
            using (var sha = SHA256.Create())
            {
                Verify(file, reader, sha);
                if (reader.ReadInt32() != Magic)
                    throw new InvalidDataException("Incompatible shared map format.");
                if (reader.ReadInt32() != pixels)
                    throw new ArgumentException("Shared map resolution does not match the client.", "pixels");
                int count = reader.ReadInt32();
                if (count < 0 || count > MaxRecords) throw new InvalidDataException("Invalid pin count.");
                if (reader.Read(Area, 0, Area.Length) != Area.Length)
                    throw new InvalidDataException("Incomplete shared map.");
                for (int i = 0; i < count; i++) ReadRecord(reader, file);
                if (file.Position != file.Length) throw new InvalidDataException("Trailing shared map data.");
            }
            CompactTombstones();
        }

        private void CompactTombstones()
        {
            if (records.Count <= MaxRecords / 2) return;
            var stale = new List<string>();
            foreach (var pair in records)
                if (pair.Value.Deleted) stale.Add(pair.Key);
            if (stale.Count == 0) return;
            foreach (var id in stale) records.Remove(id);
            Dirty = true;
        }

        private void Verify(FileStream file, BinaryReader reader, SHA256 sha)
        {
            // 32-byte digest, 12-byte header, packed exploration, then pin records.
            // The requested resolution may differ from the valid primary file.
            if (file.Length < 44 || file.Length > 44 + 8192 * 8192 / 8 + MaxRecords * 232)
                throw new InvalidDataException("Invalid shared map size.");
            byte[] expected = reader.ReadBytes(32);
            byte[] actual = sha.ComputeHash(file);
            for (int i = 0; i < actual.Length; i++)
                if (expected[i] != actual[i]) throw new InvalidDataException("Damaged shared map.");
            file.Position = 32;
        }

        private void ReadRecord(BinaryReader reader, FileStream file)
        {
            if (file.Length - file.Position < 39) throw new InvalidDataException("Incomplete pin.");
            var pin = new SharedPin {
                Id = new Guid(reader.ReadBytes(16)).ToString("N"),
                Revision = reader.ReadInt32(),
                Type = reader.ReadInt32(),
                Position = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                Checked = reader.ReadBoolean(),
                Deleted = reader.ReadBoolean()
            };
            int size = reader.ReadByte();
            if (size > 192 || size > file.Length - file.Position)
                throw new InvalidDataException("Invalid pin label size.");
            try { pin.Name = Utf8.GetString(reader.ReadBytes(size)); }
            catch (DecoderFallbackException e) { throw new InvalidDataException("Invalid pin text.", e); }
            MigrateName(pin);
            if (!Valid(pin) || pin.Revision == 0 || records.ContainsKey(pin.Id))
                throw new InvalidDataException("Invalid shared pin.");
            records.Add(pin.Id, pin);
            if (!pin.Deleted && ++live > MaxLive) throw new InvalidDataException("Too many pins.");
        }

        private void MigrateName(SharedPin pin)
        {
            if (pin.Deleted && pin.Name.Length != 0)
            {
                pin.Name = "";
                Dirty = true;
            }
            else if (!pin.Deleted && pin.Name.IndexOf('$') >= 0)
            {
                pin.Name = pin.Name.Replace('$', '_');
                Dirty = true;
            }
        }

        internal void Save()
        {
            if (!Dirty) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + ".tmp";
            using (var buffer = new MemoryStream(Area.Length + 44 + records.Count * 48))
            using (var writer = new BinaryWriter(buffer, Utf8))
            using (var sha = SHA256.Create())
            {
                buffer.Position = 32;
                writer.Write(Magic);
                writer.Write(pixels);
                writer.Write(records.Count);
                writer.Write(Area);
                foreach (var pin in records.Values)
                {
                    writer.Write(new Guid(pin.Id).ToByteArray());
                    writer.Write(pin.Revision);
                    writer.Write(pin.Type);
                    writer.Write(pin.Position.x);
                    writer.Write(pin.Position.y);
                    writer.Write(pin.Position.z);
                    writer.Write(pin.Checked);
                    writer.Write(pin.Deleted);
                    byte[] label = Utf8.GetBytes(pin.Name);
                    writer.Write((byte)label.Length);
                    writer.Write(label);
                }
                writer.Flush();
                byte[] checksum = sha.ComputeHash(buffer.GetBuffer(), 32, (int)buffer.Length - 32);
                buffer.Position = 0;
                writer.Write(checksum);
                writer.Flush();
                using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    file.Write(buffer.GetBuffer(), 0, (int)buffer.Length);
                    file.Flush(true);
                }
            }
            // Preserve the known-good backup when replacing a damaged primary.
            if (File.Exists(path)) File.Replace(temp, path, path + (recovered ? ".corrupt" : ".bak"));
            else File.Move(temp, path);
            recovered = Dirty = false;
        }
    }
}
