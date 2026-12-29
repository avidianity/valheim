using System;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using UnityEngine;

namespace ValheimQoL
{
    internal static class MapWire
    {
        internal const int Block = 8192;

        internal static ZPackage Area(int offset, byte[] bits)
        {
            var packet = new ZPackage();
            packet.Write(offset);
            packet.Write(bits.Length);
            using (var buffer = new MemoryStream())
            {
                using (var stream = new DeflateStream(buffer, CompressionMode.Compress, true))
                    stream.Write(bits, 0, bits.Length);
                packet.Write(buffer.ToArray());
            }
            return packet;
        }

        internal static byte[] ReadArea(ZPackage packet, int capacity, out int offset)
        {
            offset = packet.ReadInt();
            int length = packet.ReadInt();
            int compressed = packet.ReadInt();
            if (length < 1 || length > Block || offset < 0 || offset > capacity - length ||
                compressed <= 0 || compressed > Block + 256 || compressed != packet.Size() - packet.GetPos())
                throw new InvalidDataException("Invalid map chunk.");
            return Inflate(packet.ReadByteArray(compressed), length);
        }

        private static byte[] Inflate(byte[] compressed, int length)
        {
            var result = new byte[length];
            using (var buffer = new MemoryStream(compressed))
            using (var stream = new DeflateStream(buffer, CompressionMode.Decompress))
            {
                int cursor = 0;
                while (cursor < length)
                {
                    int read = stream.Read(result, cursor, length - cursor);
                    if (read == 0) throw new InvalidDataException("Truncated map chunk.");
                    cursor += read;
                }
                if (stream.ReadByte() != -1) throw new InvalidDataException("Oversized map chunk.");
            }
            return result;
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct FloatBits
        {
            [FieldOffset(0)] internal float Value;
            [FieldOffset(0)] internal int Bits;
        }

        // Same IEEE 754 layout as ZPackage.Write(Vector3), also supported
        // by the .NET Framework test runner. Avoid allocating per coordinate.
        internal static void WritePosition(ZPackage packet, Vector3 point)
        {
            packet.Write(new FloatBits { Value = point.x }.Bits);
            packet.Write(new FloatBits { Value = point.y }.Bits);
            packet.Write(new FloatBits { Value = point.z }.Bits);
        }

        internal static ZPackage Pin(SharedPin pin)
        {
            var packet = new ZPackage();
            packet.Write(pin.Id);
            packet.Write(pin.Revision);
            packet.Write(pin.Deleted);
            packet.Write(pin.Type);
            WritePosition(packet, pin.Position);
            packet.Write(pin.Checked);
            packet.Write(pin.Name ?? "");
            return packet;
        }

        internal static SharedPin ReadPin(ZPackage packet)
        {
            if (packet.Size() > 512) throw new InvalidDataException("Oversized pin.");
            var pin = new SharedPin {
                Id = packet.ReadString(), Revision = packet.ReadInt(), Deleted = packet.ReadBool(),
                Type = packet.ReadInt(), Position = packet.ReadVector3(), Checked = packet.ReadBool(),
                Name = packet.ReadString()
            };
            if (!MapStore.Valid(pin) || packet.GetPos() != packet.Size())
                throw new InvalidDataException("Invalid map pin.");
            return pin;
        }
    }
}
