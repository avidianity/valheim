using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    [HarmonyPatch]
    internal static class MapExploration
    {
        private static readonly FieldInfo Generated = AccessTools.Field(typeof(Minimap), "m_hasGenerated");
        private static readonly FieldInfo Personal = AccessTools.Field(typeof(Minimap), "m_explored");
        private static readonly FieldInfo Shared = AccessTools.Field(typeof(Minimap), "m_exploredOthers");
        private static readonly FieldInfo Fog = AccessTools.Field(typeof(Minimap), "m_fogTexture");
        private static readonly Func<Minimap, int, int, bool> ExploreOthers =
            (Func<Minimap, int, int, bool>)Delegate.CreateDelegate(typeof(Func<Minimap, int, int, bool>),
                AccessTools.Method(typeof(Minimap), "ExploreOthers"));

        // Each block can be queued only once, even during a burst of overlapping updates.
        private sealed class Pending
        {
            internal readonly byte[] Bits;
            private readonly int blockSize;
            private readonly bool[] dirty;
            private readonly Queue<int> blocks = new Queue<int>();

            internal Pending(int bytes, int size)
            {
                Bits = new byte[bytes];
                blockSize = size;
                dirty = new bool[(bytes + size - 1) / size];
            }

            internal void Mark(int index)
            {
                int block = index / blockSize;
                if (dirty[block]) return;
                dirty[block] = true;
                blocks.Enqueue(block);
            }

            // Empty snapshot blocks would each cost a frame before a real
            // discovery could be sent or displayed, even on a fresh world.
            internal void MarkSnapshot()
            {
                for (int start = 0; start < Bits.Length; start += blockSize)
                {
                    int end = Math.Min(start + blockSize, Bits.Length);
                    for (int i = start; i < end; ++i)
                    {
                        if (Bits[i] == 0) continue;
                        Mark(i);
                        break;
                    }
                }
            }

            internal bool Take(out int start, out int end)
            {
                start = end = 0;
                if (blocks.Count == 0) return false;
                int block = blocks.Dequeue();
                dirty[block] = false;
                start = block * blockSize;
                end = Math.Min(start + blockSize, Bits.Length);
                while (start < end && Bits[start] == 0) ++start;
                while (end > start && Bits[end - 1] == 0) --end;
                return start < end;
            }
        }

        private static Minimap current;
        private static Pending outgoing, incoming;
        private static float nextSend, nextRefresh;
        private static bool refresh;

        internal static void Reset()
        {
            current = null;
            outgoing = incoming = null;
            nextSend = nextRefresh = 0;
            refresh = false;
        }

        internal static int PixelCount(Minimap map)
        {
            if (!map || !(bool)Generated.GetValue(map)) return 0;
            int count = map.m_textureSize * map.m_textureSize;
            var local = (BitArray)Personal.GetValue(map);
            var shared = (BitArray)Shared.GetValue(map);
            return local != null && shared != null && local.Length == count && shared.Length == count
                ? count : 0;
        }

        private static bool Initialize(Minimap map)
        {
            if (map && map == current) return true;
            int pixels = PixelCount(map);
            if (pixels <= 0) return false;
            Reset();
            int bytes = (pixels + 7) / 8;
            outgoing = new Pending(bytes, 8192);
            incoming = new Pending(bytes, 1024);
            current = map;
            Resend();
            return true;
        }

        internal static void Resend()
        {
            if (!current || outgoing == null) return;
            // BitArray packs pixel y * width + x into the least significant bit first.
            ((BitArray)Personal.GetValue(current)).CopyTo(outgoing.Bits, 0);
            outgoing.MarkSnapshot();
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Minimap), "Explore", new Type[] { typeof(int), typeof(int) })]
        private static void Discovered(Minimap __instance, int __0, int __1, bool __result)
        {
            if (!__result || !ReferenceEquals(__instance, current)) return;
            int pixel = __1 * __instance.m_textureSize + __0;
            outgoing.Bits[pixel >> 3] |= (byte)(1 << (pixel & 7));
            outgoing.Mark(pixel >> 3);
        }

        internal static void ApplyInitial(Minimap map, byte[] area)
        {
            if (!Initialize(map) || incoming.Bits.Length != area.Length) return;
            Buffer.BlockCopy(area, 0, incoming.Bits, 0, area.Length);
            incoming.MarkSnapshot();
        }

        internal static void Apply(Minimap map, int byteOffset, byte[] bits)
        {
            if (bits == null || bits.Length > 8192 || byteOffset < 0 || !Initialize(map) ||
                byteOffset > incoming.Bits.Length - bits.Length) return;
            for (int i = 0; i < bits.Length; ++i)
            {
                if (bits[i] == 0) continue;
                incoming.Bits[byteOffset + i] |= bits[i];
                incoming.Mark(byteOffset + i);
            }
        }

        internal static void Tick(Minimap map)
        {
            if (!MapSync.Ready || !Initialize(map)) return;
            float now = Time.unscaledTime;
            int start, end;
            if (now >= nextSend && outgoing.Take(out start, out end))
            {
                byte[] bits = new byte[end - start];
                Buffer.BlockCopy(outgoing.Bits, start, bits, 0, bits.Length);
                Array.Clear(outgoing.Bits, start, bits.Length);
                nextSend = now + 0.05f;
                MapSync.SendArea(start, bits);
            }

            // Match AddSharedMapData's union, with at most 8192 pixel writes per frame.
            if (incoming.Take(out start, out end)) Reveal(map, start, end);
            if (refresh && now >= nextRefresh)
            {
                ((Texture2D)Fog.GetValue(map)).Apply();
                nextRefresh = now + 0.25f;
                refresh = false;
            }
        }
        private static void Reveal(Minimap map, int start, int end)
        {
            var local = (BitArray)Personal.GetValue(map);
            var shared = (BitArray)Shared.GetValue(map);
            int width = map.m_textureSize;
            for (int i = start; i < end; ++i)
            {
                int bits = incoming.Bits[i];
                incoming.Bits[i] = 0;
                for (int p = i * 8; bits != 0; ++p, bits >>= 1)
                    if ((bits & 1) != 0 && !local[p] && !shared[p])
                        refresh |= ExploreOthers(map, p % width, p / width);
            }
        }
    }
}
