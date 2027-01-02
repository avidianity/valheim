using System;
using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    // One completed sleep, measured by the server and shared with every peer.
    internal struct SleepSpan
    {
        // Values of the D diagnostic field.
        internal const int WildFlag = 1, CappedFlag = 2, GuardianFlag = 4, ServerFlag = 8;
        internal double StartSec, EffectiveSec, ExtraSec, RealSec;
        internal int Flags;

        internal bool Wild { get { return (Flags & WildFlag) != 0; } }
        internal long ExtraTicks { get { return (long)(ExtraSec * TimeSpan.TicksPerSecond); } }

        // Vanilla already ran its real-time updates while the screen was black.
        internal double Unspent(double seconds)
        {
            return Math.Max(0.0, Math.Min(EffectiveSec, seconds) - RealSec);
        }
    }

    // The world clock stays vanilla. Only the saved start times of timers move back.
    [HarmonyPatch]
    internal static class SleepProgress
    {
        private const string Advance = "ValheimQoL.SleepAdvance";
        private static readonly Action<ZNet> SendNetTime = SleepBind.Tick<ZNet>("SendNetTime");
        private static readonly Func<ZRoutedRpc, long> ServerPeer = SleepBind.Read<ZRoutedRpc, long>("GetServerPeerID");
        private static bool armed;
        private static double startSec;
        private static float startReal;
        private static int unloaded;

        [HarmonyPostfix, HarmonyPatch(typeof(ZNetScene), "Awake")]
        private static void BeginScene(Dictionary<int, GameObject> ___m_namedPrefabs)
        {
            armed = false;
            if (!Plugin.SleepProgress) return;
            SleepIndex.Build(___m_namedPrefabs);
            // Vanilla creates a new router for each world, just before this scene.
            ZRoutedRpc.instance.Register<double, double, double, double, int>(Advance, Receive);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(ZNetScene), "OnDestroy")]
        private static void EndScene(ZNetScene __instance)
        {
            if (!ReferenceEquals(ZNetScene.instance, __instance)) return;
            armed = false;
            SleepIndex.Clear();
        }

        [HarmonyPrefix, HarmonyPatch(typeof(ZNet), "StopAll")]
        private static void EndSession() { armed = false; }

        [HarmonyPrefix, HarmonyPatch(typeof(EnvMan), "SkipToMorning")]
        private static void BeginSkip(EnvMan __instance)
        {
            // A second skip request during the same night keeps the first start.
            if (!ZNet.instance.IsServer() || __instance.IsTimeSkipping()) return;
            startSec = ZNet.instance.GetTimeSeconds();
            startReal = Time.realtimeSinceStartup;
            armed = true;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Game), "UpdateSleeping")]
        private static void BeforeSleepCheck(bool ___m_sleeping, out bool __state) { __state = ___m_sleeping; }

        // The sleep console command skips time without m_sleeping, so it never gets here.
        [HarmonyPostfix, HarmonyPatch(typeof(Game), "UpdateSleeping")]
        private static void AfterSleepCheck(bool ___m_sleeping, bool __state)
        {
            if (!armed || !__state || ___m_sleeping) return;
            armed = false;
            if (FeatureHandshake.SleepProgressAllowed) Complete(ZNet.instance);
        }

        private static void Complete(ZNet net)
        {
            double skipped = net.GetTimeSeconds() - startSec;
            if (skipped <= 1.0) return;
            double scaled = skipped * Plugin.SleepProgressScale;
            double effective = Math.Min(scaled, Plugin.SleepProgressMaxSeconds);
            var span = new SleepSpan {
                StartSec = startSec, EffectiveSec = effective, ExtraSec = Math.Max(0.0, effective - skipped),
                RealSec = Math.Max(0.0, Time.realtimeSinceStartup - startReal),
                Flags = (Plugin.SleepProgressWildPickables ? SleepSpan.WildFlag : 0) |
                    (scaled > effective ? SleepSpan.CappedFlag : 0)
            };
            // Clients need the exact morning clock before they update timers.
            SendNetTime(net);
            // The broadcast also runs Receive here, after the unloaded pass is finished.
            unloaded = SleepUnloaded.Run(span);
            ZRoutedRpc.instance.InvokeRoutedRPC(ZRoutedRpc.Everybody, Advance,
                span.StartSec, span.EffectiveSec, span.ExtraSec, span.RealSec, span.Flags);
            unloaded = 0;
        }

        private static void Receive(long sender, double start, double effective, double extra, double real, int flags)
        {
            if (!FeatureHandshake.SleepProgressAllowed || sender != ServerPeer(ZRoutedRpc.instance)) return;
            var span = new SleepSpan {
                StartSec = start, EffectiveSec = effective, ExtraSec = extra, RealSec = real, Flags = flags
            };
            int loaded = SleepLoaded.Run(span);
            if (CoolGuardianPower(Player.m_localPlayer, span)) flags |= SleepSpan.GuardianFlag;
            if (ZNet.instance.IsServer()) flags |= SleepSpan.ServerFlag;
            Diagnostics.Event(DiagEvent.SleepProgress, (int)Math.Round(effective), loaded, unloaded, flags);
        }

        private static bool CoolGuardianPower(Player player, SleepSpan span)
        {
            if (!Plugin.SleepProgressGuardianPower || !player || player.m_guardianPowerCooldown <= 0f) return false;
            float rest = (float)span.Unspent(span.EffectiveSec);
            player.m_guardianPowerCooldown = Math.Max(0f, player.m_guardianPowerCooldown - rest);
            return rest > 0f;
        }
    }
}
