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
        private sealed class Vehicle
        {
            internal readonly string Name;
            internal readonly int Prefab;
            internal readonly HashSet<ZDOID> Ids = new HashSet<ZDOID>();
            internal Vehicle(string name) { Name = name; Prefab = name.GetStableHashCode(); }
        }

        // The first group is always carts. All subsequent groups share the boat sprite.
        private static readonly Vehicle[] vehicles = {
            new Vehicle("Cart"), new Vehicle("Raft"), new Vehicle("Karve"),
            new Vehicle("VikingShip"), new Vehicle("VikingShip_Ashlands")
        };
        private static readonly List<ZDO> scan = new List<ZDO>();
        private static readonly List<Vector3> positions = new List<Vector3>();
        private static readonly List<Vector3> pending = new List<Vector3>();
        private static readonly List<Pin> markers = new List<Pin>();
        private static int cursor, group, cartCount;
        private static double nextScan, nextSend, heartbeat, expires;
        private static bool refresh, failed;
        private static Sprite icon, boatIcon;
        private static Minimap owner;

        internal static void Tick(double now)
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
                nextSend = now + 1.0;
                Publish(now);
            }
            catch (Exception e) { Disable(1, e); }
        }

        internal static void SubscriberJoined() { heartbeat = 0; }

        private static bool CanTrackServerView(ZNetView view)
        {
            return !failed && ZNet.instance && ZNet.instance.IsServer() && view && view.IsValid();
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Vagon), "Awake"), HarmonyPatch(typeof(Ship), "Awake")]
        private static void TrackVehicle(ZNetView ___m_nview)
        {
            if (!CanTrackServerView(___m_nview)) return;
            var zdo = ___m_nview.GetZDO();
            int prefab = zdo.GetPrefab();
            for (int i = 0; i < vehicles.Length; ++i)
            {
                if (vehicles[i].Prefab != prefab) continue;
                if (vehicles[i].Ids.Count < Limit) vehicles[i].Ids.Add(zdo.m_uid);
                if (i == group && cursor > 0) scan.Add(zdo);
                return;
            }
        }

        private static void Publish(double now)
        {
            pending.Clear();
            Append(vehicles[0], Limit);
            int carts = pending.Count;
            for (int i = 1; i < vehicles.Length; ++i) Append(vehicles[i], carts + Limit);
            bool changed = Commit(carts, true);
            if (!MapSync.HasSubscribers || (!changed && now < heartbeat)) return;
            MapSync.SendCarts(Encode(positions, cartCount));
            heartbeat = now + 10.0;
        }

        private static void Append(Vehicle vehicle, int end)
        {
            foreach (var id in vehicle.Ids)
            {
                if (pending.Count >= end) break;
                var zdo = ZDOMan.instance.GetZDO(id);
                if (zdo != null && zdo.IsValid() && zdo.GetPrefab() == vehicle.Prefab && !Collect(zdo.GetPosition()))
                    Diagnostics.Count(DiagEvent.CartInvalid);
            }
        }

        private static bool Collect(Vector3 point)
        {
            if (!(point.sqrMagnitude < 1e10f)) return false;
            pending.Add(point);
            return true;
        }

        private static bool Commit(int carts, bool isServer)
        {
            bool changed = cartCount != carts || positions.Count != pending.Count;
            for (int i = 0; !changed && i < pending.Count; ++i)
                changed = positions[i] != pending[i];
            if (!changed) return false;
            int source = isServer ? 0 : 1;
            if (cartCount != carts) Diagnostics.Event(DiagEvent.CartPopulation, cartCount, carts, source);
            int boats = positions.Count - cartCount;
            if (boats != pending.Count - carts) Diagnostics.Event(DiagEvent.BoatPopulation, boats, pending.Count - carts, source);
            cartCount = carts;
            positions.Clear();
            positions.AddRange(pending);
            refresh = true;
            return true;
        }

        private static void Discover(double now)
        {
            long start = Diagnostics.StartTimer();
            try { Scan(now); }
            finally { Diagnostics.Elapsed(DiagEvent.CartScanTiming, start); }
        }

        private static void Scan(double now)
        {
            // Keep one native scan slice per frame and retain other groups during discovery.
            var vehicle = vehicles[group];
            if (!ZDOMan.instance.GetAllZDOsWithPrefabIterative(vehicle.Name, scan, ref cursor)) return;
            vehicle.Ids.Clear();
            foreach (var zdo in scan)
            {
                if (zdo != null && zdo.IsValid() && zdo.GetPrefab() == vehicle.Prefab) vehicle.Ids.Add(zdo.m_uid);
                if (vehicle.Ids.Count == Limit) break;
            }
            scan.Clear();
            cursor = 0;
            group = (group + 1) % vehicles.Length;
            if (group == 0) nextScan = now + 15.0;
        }

        internal static ZPackage Encode(List<Vector3> points, int carts)
        {
            var packet = new ZPackage();
            packet.Write(carts);
            packet.Write(points.Count - carts);
            foreach (var point in points) MapWire.WritePosition(packet, point);
            return packet;
        }

        internal static void Receive(ZPackage packet, double now)
        {
            if (failed) return;
            if (packet.Size() < 8) throw new InvalidDataException("Missing vehicle counts");
            int carts = packet.ReadInt();
            int boats = packet.ReadInt();
            if (carts < 0 || carts > Limit || boats < 0 || boats > Limit || packet.Size() != 8 + (carts + boats) * 12)
                throw new InvalidDataException("Invalid vehicle counts");
            pending.Clear();
            for (int i = 0; i < carts + boats; ++i)
                if (!Collect(packet.ReadVector3())) throw new InvalidDataException("Invalid vehicle position");
            Commit(carts, false);
            Diagnostics.Count(DiagEvent.CartReceived);
            expires = now + 30.0;
        }

        private static void Expire(double now)
        {
            if (expires <= 0 || now < expires) return;
            if (positions.Count > 0) Diagnostics.Count(DiagEvent.CartExpired);
            ClearPositions();
        }

        internal static void ClearPositions() { expires = 0; cartCount = 0; positions.Clear(); refresh = true; }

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
            catch (Exception e) { Disable(2, e); }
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

        private static void EnsureIcons()
        {
            if (cartCount > 0 && !icon) icon = CartIcon.Create(false);
            if (positions.Count > cartCount && !boatIcon) boatIcon = CartIcon.Create(true);
        }

        private static bool UpdateMarkers(List<Pin> pins)
        {
            EnsureIcons();
            bool changed = markers.Count != positions.Count;
            while (markers.Count > positions.Count)
            {
                int last = markers.Count - 1;
                owner.RemovePin(markers[last]);
                markers.RemoveAt(last);
            }
            for (int i = 0; i < positions.Count; ++i)
            {
                var sprite = i >= cartCount ? boatIcon : icon;
                if (i == markers.Count || markers[i].m_icon != sprite)
                {
                    var pin = new Pin { m_type = Minimap.PinType.None, m_save = false,
                        m_icon = sprite, m_name = "", m_pos = positions[i] };
                    pins.Add(pin);
                    if (i == markers.Count) markers.Add(pin);
                    else
                    {
                        owner.RemovePin(markers[i]);
                        markers[i] = pin;
                    }
                    changed = true;
                }
                else if (markers[i].m_pos != positions[i])
                {
                    markers[i].m_pos = positions[i];
                    changed = true;
                }
            }
            return changed;
        }

        private static void Disable(int stage, Exception e)
        {
            failed = true;
            int isServer = ZNet.instance && ZNet.instance.IsServer() ? 1 : 0;
            Diagnostics.Event(DiagEvent.CartFailure, stage, cartCount, positions.Count - cartCount, isServer);
            Plugin.Log.LogError("Cart and boat tracking stopped for this session: " + e);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(ZNet), "StopAll"), HarmonyPatch(typeof(ZNet), "OnDestroy")]
        private static void Reset(ZNet __instance)
        {
            if (__instance && ZNet.instance && !ReferenceEquals(ZNet.instance, __instance)) return;
            if (owner)
            {
                foreach (var marker in markers) owner.RemovePin(marker);
            }
            if (icon)
            {
                UnityEngine.Object.Destroy(icon.texture);
                UnityEngine.Object.Destroy(icon);
            }
            icon = null;
            if (boatIcon)
            {
                UnityEngine.Object.Destroy(boatIcon.texture);
                UnityEngine.Object.Destroy(boatIcon);
            }
            boatIcon = null;
            owner = null;
            markers.Clear();
            positions.Clear();
            pending.Clear();
            foreach (var vehicle in vehicles) vehicle.Ids.Clear();
            scan.Clear();
            cursor = group = cartCount = 0;
            nextScan = nextSend = heartbeat = expires = 0;
            refresh = failed = false;
        }
    }
}
