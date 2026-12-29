using System;
using System.Globalization;
using System.Security.Cryptography;

namespace ValheimQoL
{
    // Each save contains two copies of the same generation. A previous save could
    // reintroduce consumed items or duplicate equipment left on a tombstone.
    internal sealed class SlotSnapshot
    {
        internal readonly byte[] Bytes;
        internal readonly int Count;
        internal readonly bool Recovered;

        private SlotSnapshot(byte[] bytes, int count, bool recovered)
        {
            if (bytes.Length < 6 || BitConverter.ToInt32(bytes, 0) < 108 ||
                BitConverter.ToUInt16(bytes, 4) != count || count < 1 || count > 16)
                throw new FormatException("Invalid slot inventory header.");
            Bytes = bytes;
            Count = count;
            Recovered = recovered;
        }

        private static string Checksum(byte[] bytes)
        {
            using (var sha = SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(bytes));
        }

        internal static string Encode(byte[] bytes, int count)
        {
            var snapshot = new SlotSnapshot(bytes, count, false);
            string payload = Convert.ToBase64String(snapshot.Bytes);
            // Retain the original count:payload prefix for existing installations.
            return count.ToString(CultureInfo.InvariantCulture) + ":" + payload +
                ":" + Checksum(bytes) + ":" + payload;
        }

        internal static SlotSnapshot Decode(string value)
        {
            if (String.IsNullOrEmpty(value)) throw new FormatException("Missing slot data.");
            string[] parts = value.Split(new[] { ':' }, 5);
            int count;
            if (!Int32.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out count))
                throw new FormatException("Invalid slot count.");
            if (parts.Length == 2)
                return new SlotSnapshot(Convert.FromBase64String(parts[1]), count, false);
            if (parts.Length != 4) throw new FormatException("Unknown slot format.");

            byte[] primary = Verified(parts[1], parts[2]);
            if (primary != null) return new SlotSnapshot(primary, count, false);
            byte[] mirror = Verified(parts[3], parts[2]);
            if (mirror == null) throw new FormatException("Both slot copies failed verification.");
            return new SlotSnapshot(mirror, count, true);
        }

        private static byte[] Verified(string encoded, string checksum)
        {
            byte[] bytes;
            try { bytes = Convert.FromBase64String(encoded); }
            catch (FormatException) { return null; }
            return Checksum(bytes) == checksum ? bytes : null;
        }
    }
}
