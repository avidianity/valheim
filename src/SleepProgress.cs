using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    // One completed sleep, measured by the server and sent directly to each matched peer.
    internal struct SleepSpan
    {
        // Bits 1..8 appear in the D diagnostic field; bits 16..32 travel on the wire only.
        internal const int WildFlag = 1, CappedFlag = 2, GuardianFlag = 4, ServerFlag = 8;
        internal const int GuardianAllowedFlag = 16, ParticipatedFlag = 32;
        internal const int TelemetryMask = WildFlag | CappedFlag;
        internal const int WireMask = WildFlag | CappedFlag | GuardianAllowedFlag | ParticipatedFlag;

        internal long Token;
        internal double StartSec, SkippedSec, EffectiveSec, ExtraSec, RealSec;
        internal int Flags;

        internal bool Wild { get { return (Flags & WildFlag) != 0; } }
        internal bool GuardianAllowed { get { return (Flags & GuardianAllowedFlag) != 0; } }
        internal bool Participated { get { return (Flags & ParticipatedFlag) != 0; } }
        internal double EndSec { get { return StartSec + SkippedSec; } }
        internal long ExtraTicks { get { return (long)(ExtraSec * TimeSpan.TicksPerSecond); } }

        // Vanilla already ran its real-time updates while the screen was black.
        internal double Unspent(double seconds)
        {
            return Math.Max(0.0, Math.Min(EffectiveSec, seconds) - RealSec);
        }

        // Age-based timers started mid-sleep earn bonus proportional to their active share.
        internal double BonusFor(double timerStartSec)
        {
            if (ExtraSec <= 0.0) return 0.0;
            if (timerStartSec <= StartSec) return ExtraSec;
            double active = Math.Max(0.0, EndSec - timerStartSec);
            return ExtraSec * Math.Min(1.0, active / SkippedSec);
        }
    }

    // The world clock stays vanilla. Only the saved start times of timers move back.
    [HarmonyPatch]
    internal static class SleepProgress
    {
        private const string Advance = "ValheimQoL.SleepAdvance";
        private const double MaxAdvanceSec = 7200.0;
        private const double MaxSkippedSec = 86400.0;
        private const double MaxRealSec = 3600.0;
        private static readonly Action<ZNet> SendNetTime = SleepBind.Tick<ZNet>("SendNetTime");
        private static readonly HashSet<ZDOID> Sleepers = new HashSet<ZDOID>();
        private static bool armed, hostSlept;
        private static double startSec, targetSec;
        private static float startGameTime;
        private static long lastToken;

        // Direct, non-routed server-to-client RPC binds every advance to the server connection.
        internal static void Register(ZNet net, ZNetPeer peer)
        {
            if (net.IsServer() || peer == null || peer.m_rpc == null) return;
            peer.m_rpc.Register<ZPackage>(Advance, Receive);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(ZNetScene), "Awake")]
        private static void BeginScene(Dictionary<int, GameObject> ___m_namedPrefabs)
        {
            ClearState(true);
            SleepIndex.Clear();
            if (!Plugin.SleepProgress) return;
            SleepIndex.Build(___m_namedPrefabs);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(ZNetScene), "OnDestroy")]
        private static void EndScene(ZNetScene __instance)
        {
            if (!ReferenceEquals(ZNetScene.instance, __instance)) return;
            ClearState(true);
            SleepIndex.Clear();
        }

        [HarmonyPrefix, HarmonyPatch(typeof(ZNet), "StopAll")]
        private static void EndSession() { ClearState(true); }

        private static void ClearState(bool resetToken)
        {
            armed = false;
            hostSlept = false;
            targetSec = 0.0;
            Sleepers.Clear();
            if (resetToken) lastToken = 0L;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(EnvMan), "SkipToMorning")]
        private static void BeginSkip(EnvMan __instance, out bool __state)
        {
            // A second skip request during the same night keeps the first start.
            if (!ZNet.instance.IsServer() || __instance.IsTimeSkipping()) { __state = false; return; }
            startSec = ZNet.instance.GetTimeSeconds();
            startGameTime = Time.time;
            CaptureSleepers();
            armed = true;
            __state = true;
        }

        [HarmonyPostfix, HarmonyPatch(typeof(EnvMan), "SkipToMorning")]
        private static void CaptureTarget(double ___m_skipToTime, bool __state)
        {
            if (__state) targetSec = ___m_skipToTime;
        }

        private static void CaptureSleepers()
        {
            Sleepers.Clear();
            foreach (var zdo in ZNet.instance.GetAllCharacterZDOS())
                if (zdo.GetBool(ZDOVars.s_inBed, false)) Sleepers.Add(zdo.m_uid);
            var local = Player.m_localPlayer;
            hostSlept = local && !local.IsDead() && local.InBed();
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Game), "UpdateSleeping")]
        private static void BeforeSleepCheck(bool ___m_sleeping, out bool __state) { __state = ___m_sleeping; }

        // The sleep console command skips time without m_sleeping, so it never gets here.
        [HarmonyPostfix, HarmonyPatch(typeof(Game), "UpdateSleeping")]
        private static void AfterSleepCheck(bool ___m_sleeping, bool __state)
        {
            if (!armed || !__state || ___m_sleeping) return;
            armed = false;
            try
            {
                if (FeatureHandshake.SleepProgressAllowed) Complete(ZNet.instance);
            }
            finally { ClearState(false); }
        }

        private static void Complete(ZNet net)
        {
            double now = net.GetTimeSeconds();
            double endSec = targetSec > startSec ? Math.Min(now, targetSec) : now;
            double skipped = endSec - startSec;
            if (skipped <= 1.0) return;
            double scaled = skipped * Plugin.SleepProgressScale;
            double effective = Math.Min(scaled, Plugin.SleepProgressMaxSeconds);
            lastToken = Math.Max(lastToken + 1L, DateTime.UtcNow.Ticks);
            var span = new SleepSpan {
                Token = lastToken, StartSec = startSec, SkippedSec = skipped, EffectiveSec = effective,
                ExtraSec = Math.Max(0.0, effective - skipped), RealSec = Math.Max(0.0, Time.time - startGameTime),
                Flags = (Plugin.SleepProgressWildPickables ? SleepSpan.WildFlag : 0) |
                    (scaled > effective ? SleepSpan.CappedFlag : 0) |
                    (Plugin.SleepProgressGuardianPower ? SleepSpan.GuardianAllowedFlag : 0)
            };
            // Clients need the exact morning clock before they update timers.
            TrySendNetTime(net);
            int unloaded = SleepUnloaded.Run(span);
            Broadcast(net, span);
            if (hostSlept) span.Flags |= SleepSpan.ParticipatedFlag;
            Apply(span, unloaded);
        }

        private static void TrySendNetTime(ZNet net)
        {
            try { SendNetTime(net); }
            catch (Exception error) { Plugin.Log.LogError(error); }
        }

        private static void Broadcast(ZNet net, SleepSpan span)
        {
            foreach (var peer in net.GetPeers())
                TrySendPeer(peer, span);
        }

        internal static bool CanReceive(ZNetPeer peer)
        {
            return peer != null && peer.m_rpc != null && peer.m_rpc.IsConnected() &&
                peer.IsReady() && FeatureHandshake.Matches(peer.m_rpc);
        }

        private static void TrySendPeer(ZNetPeer peer, SleepSpan span)
        {
            try
            {
                if (!CanReceive(peer)) return;
                if (Sleepers.Contains(peer.m_characterID)) span.Flags |= SleepSpan.ParticipatedFlag;
                peer.m_rpc.Invoke(Advance, Pack(span));
            }
            catch (Exception error) { Plugin.Log.LogError(error); }
        }

        private static ZPackage Pack(SleepSpan span)
        {
            var packet = new ZPackage();
            packet.Write(span.Token);
            packet.Write(span.StartSec);
            packet.Write(span.SkippedSec);
            packet.Write(span.EffectiveSec);
            packet.Write(span.ExtraSec);
            packet.Write(span.RealSec);
            packet.Write(span.Flags);
            return packet;
        }

        private static void Receive(ZRpc rpc, ZPackage packet)
        {
            var net = ZNet.instance;
            if (!net || net.IsServer() || !FeatureHandshake.SleepProgressAllowed ||
                !ReferenceEquals(rpc, net.GetServerRPC())) return;
            SleepSpan span;
            if (!TryUnpack(packet, out span)) return;
            lastToken = span.Token;
            Apply(span, 0);
        }

        private static bool TryUnpack(ZPackage packet, out SleepSpan span)
        {
            span = default(SleepSpan);
            if (packet == null) return false;
            try
            {
                span.Token = packet.ReadLong();
                span.StartSec = packet.ReadDouble();
                span.SkippedSec = packet.ReadDouble();
                span.EffectiveSec = packet.ReadDouble();
                span.ExtraSec = packet.ReadDouble();
                span.RealSec = packet.ReadDouble();
                span.Flags = packet.ReadInt() & SleepSpan.WireMask;
            }
            catch (Exception) { return false; }
            return ValidSpan(span);
        }

        private static bool ValidSpan(SleepSpan span)
        {
            return span.Token > lastToken &&
                InRange(span.StartSec, 0.0, double.MaxValue) &&
                InRange(span.SkippedSec, 1.0001, MaxSkippedSec) &&
                InRange(span.EffectiveSec, 0.0, MaxAdvanceSec) &&
                InRange(span.ExtraSec, 0.0, span.EffectiveSec + 0.001) &&
                InRange(span.RealSec, 0.0, MaxRealSec);
        }

        private static bool InRange(double value, double min, double max)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value) && value >= min && value <= max;
        }

        private static void Apply(SleepSpan span, int unloaded)
        {
            int loaded = SleepLoaded.Run(span);
            int flags = span.Flags & SleepSpan.TelemetryMask;
            if (CoolGuardianPower(Player.m_localPlayer, span)) flags |= SleepSpan.GuardianFlag;
            if (ZNet.instance.IsServer()) flags |= SleepSpan.ServerFlag;
            Diagnostics.Event(DiagEvent.SleepProgress, (int)Math.Round(span.EffectiveSec), loaded, unloaded, flags);
        }

        private static bool CoolGuardianPower(Player player, SleepSpan span)
        {
            if (!span.GuardianAllowed || !span.Participated || !Plugin.SleepProgressGuardianPower ||
                !player || player.IsDead() || player.m_guardianPowerCooldown <= 0f) return false;
            float rest = (float)span.Unspent(span.EffectiveSec);
            player.m_guardianPowerCooldown = Math.Max(0f, player.m_guardianPowerCooldown - rest);
            return rest > 0f;
        }
    }
}
