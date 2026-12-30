using System;
using System.Collections.Generic;
using System.IO;
using HarmonyLib;
using UnityEngine;
using Pin = Minimap.PinData;

namespace ValheimQoL
{
    // The server sees unloaded sectors. Send complete position snapshots so
    // disconnects, destruction and restarts need no persistent marker file.
    [HarmonyPatch]
    internal static class CartMap
    {
        internal const string Channel = "ValheimQoL.Map.Carts";
        private const int Limit = 512;
        private static readonly int prefab = "Cart".GetStableHashCode();
        private static readonly List<ZDO> scan = new List<ZDO>();
        private static readonly HashSet<ZDOID> carts = new HashSet<ZDOID>();
        private static readonly List<Vector3> positions = new List<Vector3>();
        private static readonly List<Vector3> pending = new List<Vector3>();
        private static readonly List<Pin> markers = new List<Pin>();
        private static int cursor;
        private static float nextScan, nextSend, heartbeat, expires;
        private static bool refresh, failed;
        private static Sprite icon;
        private static Minimap owner;

        internal static void Tick(float now)
        {
            var net = ZNet.instance;
            if (failed || !net) return;
            if (!net.IsServer())
            {
                Expire(now);
                return;
            }
            if (ZDOMan.instance == null ||
                (!MapSync.HasSubscribers && !Player.m_localPlayer)) return;
            try
            {
                if (now >= nextScan) Discover(now);
                if (now < nextSend) return;
                nextSend = now + 1f;
                Publish(now);
            }
            catch (Exception e) { Disable(e); }
        }

        internal static void SubscriberJoined() { heartbeat = 0; }

        private static void Publish(float now)
        {
            pending.Clear();
            foreach (var id in carts)
            {
                var zdo = ZDOMan.instance.GetZDO(id);
                if (zdo != null && zdo.IsValid() && zdo.GetPrefab() == prefab && !Collect(zdo.GetPosition()))
                    Diagnostics.Count(DiagEvent.CartInvalid);
            }
            bool changed = Commit();
            if (!MapSync.HasSubscribers || (!changed && now < heartbeat)) return;
            MapSync.SendCarts(Encode(positions));
            heartbeat = now + 10f;
        }

        private static bool Collect(Vector3 point)
        {
            if (!(point.sqrMagnitude < 1e10f)) return false;
            pending.Add(point);
            return true;
        }

        private static bool Commit()
        {
            bool changed = positions.Count != pending.Count;
            for (int i = 0; !changed && i < pending.Count; ++i)
                changed = positions[i] != pending[i];
            if (!changed) return false;
            if (positions.Count != pending.Count)
                Diagnostics.Event(DiagEvent.CartPopulation, positions.Count, pending.Count);
            positions.Clear();
            positions.AddRange(pending);
            refresh = true;
            return true;
        }

        private static void Discover(float now)
        {
            long start = Diagnostics.StartTimer();
            try { Scan(now); }
            finally { Diagnostics.Elapsed(DiagEvent.CartScanTiming, start); }
        }

        private static void Scan(float now)
        {
            // Valheim limits each step to a slice of the loaded world data.
            if (!ZDOMan.instance.GetAllZDOsWithPrefabIterative("Cart", scan, ref cursor)) return;
            carts.Clear();
            foreach (var cart in scan)
            {
                if (cart != null && cart.IsValid() && cart.GetPrefab() == prefab) carts.Add(cart.m_uid);
                if (carts.Count == Limit) break;
            }
            scan.Clear();
            cursor = 0;
            nextScan = now + 5f;
            nextSend = 0;
        }

        internal static ZPackage Encode(List<Vector3> points)
        {
            var packet = new ZPackage();
            packet.Write(points.Count);
            foreach (var point in points) MapWire.WritePosition(packet, point);
            return packet;
        }

        internal static void Receive(ZPackage packet, float now)
        {
            int count = packet.ReadInt();
            if (count < 0 || count > Limit || packet.Size() != 4 + count * 12)
                throw new InvalidDataException("Invalid cart count");
            pending.Clear();
            for (int i = 0; i < count; ++i)
                if (!Collect(packet.ReadVector3())) throw new InvalidDataException("Invalid cart position");
            Commit();
            Diagnostics.Count(DiagEvent.CartReceived);
            expires = now + 30f;
        }

        private static void Expire(float now)
        {
            if (expires <= 0 || now < expires) return;
            if (positions.Count > 0) Diagnostics.Count(DiagEvent.CartExpired);
            ClearPositions();
        }

        internal static void ClearPositions() { expires = 0; positions.Clear(); refresh = true; }

        [HarmonyPostfix, HarmonyPatch(typeof(Minimap), "ClearPins")]
        private static void Cleared() { markers.Clear(); refresh = true; }

        [HarmonyPrefix, HarmonyPatch(typeof(Minimap), "Update")]
        private static void Render(Minimap __instance, List<Pin> ___m_pins, ref bool ___m_pinUpdateRequired)
        {
            if (Application.isBatchMode) return;
            if (failed || (!refresh && owner == __instance)) return;
            try
            {
                if (owner != __instance) markers.Clear();
                owner = __instance;
                refresh = false;
                if (UpdateMarkers(___m_pins))
                {
                    ___m_pinUpdateRequired = true;
                    Diagnostics.Count(DiagEvent.CartRendered);
                }
            }
            catch (Exception e) { Disable(e); }
        }

        // Valheim creates visible pin transforms here, including after zoom or mode changes.
        [HarmonyPostfix, HarmonyPatch(typeof(Minimap), "UpdatePins")]
        private static void SizeMarkers(Minimap __instance)
        {
            if (markers.Count == 0 || owner != __instance) return;
            // LargeZoom increases as the map zooms out. Keep a readable minimum.
            float scale = __instance.m_mode == Minimap.MapMode.Large
                ? Math.Max(0.40f, 0.66f - 2f * __instance.LargeZoom)
                : 0.60f;
            var target = new Vector3(scale, scale, 1f);
            foreach (var marker in markers)
            {
                var rect = marker.m_uiElement;
                if (rect && rect.localScale != target) rect.localScale = target;
            }
        }

        private static bool UpdateMarkers(List<Pin> pins)
        {
            bool changed = markers.Count != positions.Count;
            while (markers.Count > positions.Count)
            {
                int last = markers.Count - 1;
                owner.RemovePin(markers[last]);
                markers.RemoveAt(last);
            }
            for (int i = 0; i < positions.Count; ++i)
            {
                if (i == markers.Count)
                {
                    if (!icon) icon = CartIcon.Create();
                    var pin = new Pin { m_type = Minimap.PinType.None, m_save = false,
                        m_icon = icon, m_name = "", m_pos = positions[i] };
                    pins.Add(pin);
                    markers.Add(pin);
                }
                else if (markers[i].m_pos != positions[i])
                {
                    markers[i].m_pos = positions[i];
                    changed = true;
                }
            }
            return changed;
        }

        private static void Disable(Exception e)
        {
            failed = true;
            Diagnostics.Event(DiagEvent.CartFailure);
            Plugin.Log.LogError("Cart tracking stopped for this session: " + e);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(ZNet), "OnDestroy")]
        private static void Reset()
        {
            if (icon)
            {
                UnityEngine.Object.Destroy(icon.texture);
                UnityEngine.Object.Destroy(icon);
            }
            icon = null;
            owner = null;
            markers.Clear();
            positions.Clear();
            pending.Clear();
            carts.Clear();
            scan.Clear();
            cursor = 0;
            nextScan = nextSend = heartbeat = expires = 0;
            refresh = failed = false;
        }
    }
}
