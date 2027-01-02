using System.Runtime.CompilerServices;
using HarmonyLib;

namespace ValheimQoL
{
    [HarmonyPatch]
    internal static class FeatureHandshake
    {
        // Vehicle simulation can move between peers as network ownership changes.
        private static bool Required { get { return SharesStorage || SharesGameplay; } }
        private static bool SharesStorage { get { return Plugin.EnabledSlots || Plugin.PlantingEnabled || Plugin.SharedMap || Plugin.ChestBuilding || Plugin.ChestCrafting || Plugin.ChestPlanting; } }
        private static bool SharesGameplay { get { return Plugin.CartHandling || Plugin.BoatHandling || Plugin.RecoverableArrows || Plugin.NeckDropBoost || Plugin.SleepProgress; } }
        // Feature settings are startup-only. Cache after configuration is loaded
        // because the build menu checks compatibility for every visible piece.
        private static string protocol;
        private static string Protocol
        {
            get
            {
                if (protocol == null)
                    protocol = Plugin.Version + ":" + Plugin.EnabledSlots + ":" + Plugin.PlantingEnabled +
                        ":" + Plugin.SharedMap + ":" + Plugin.ChestBuilding + ":" + Plugin.ChestCrafting +
                        ":" + Plugin.CartHandling + ":" + Plugin.BoatHandling + ":" + Plugin.ChestPlanting +
                        ":" + Plugin.RecoverableArrows + ":" + Plugin.NeckDropBoost + ":" + Plugin.SleepProgress;
                return protocol;
            }
        }

        internal static bool PlantingAllowed { get { return Plugin.PlantingEnabled && CompatibleWorld; } }
        internal static bool RecoverableArrowsAllowed { get { return Plugin.RecoverableArrows && CompatibleWorld; } }
        internal static bool BoatHandlingAllowed { get { return Plugin.BoatHandling && CompatibleWorld; } }
        internal static bool CartHandlingAllowed { get { return Plugin.CartHandling && CompatibleWorld; } }
        internal static bool NeckDropAllowed { get { return Plugin.NeckDropBoost && CompatibleWorld; } }
        internal static bool SleepProgressAllowed { get { return Plugin.SleepProgress && CompatibleWorld; } }

        internal static bool CompatibleWorld
        {
            get
            {
                var net = ZNet.instance;
                if (!net) return false;
                return net.IsServer() || Matches(net.GetServerRPC());
            }
        }

        internal static bool Matches(ZRpc rpc)
        {
            string version;
            return rpc != null && Versions.TryGetValue(rpc, out version) && version == Protocol;
        }

        private const string Query = "ValheimQoL.Features.Query";
        private const string Reply = "ValheimQoL.Features.Reply";
        private static readonly ConditionalWeakTable<ZRpc, string> Versions =
            new ConditionalWeakTable<ZRpc, string>();

        [HarmonyPostfix, HarmonyPatch(typeof(ZNet), "OnNewConnection")]
        private static void Register(ZNet __instance, ZNetPeer __0)
        {
            DiagnosticWire.Register(__instance, __0);
            ZRpc rpc = __0.m_rpc;
            if (Plugin.SharedMap) MapSync.Register(__instance, __0);
            if (Plugin.SleepProgress) SleepProgress.Register(__instance, __0);
            if (__instance.IsServer())
            {
                rpc.Register<string>(Reply, ReceiveVersion);
                // Ordered RPCs put this before ClientHandshake and the reply before PeerInfo.
                rpc.Invoke(Query, Protocol);
            }
            else
            {
                // A vanilla server never asks, so it receives only vanilla messages.
                rpc.Register<string>(Query, SendVersion);
            }
        }

        private static void SendVersion(ZRpc rpc, string serverVersion)
        {
            rpc.Unregister(Query);
            Versions.Add(rpc, serverVersion);
            rpc.Invoke(Reply, Protocol);
        }

        private static void ReceiveVersion(ZRpc rpc, string version)
        {
            rpc.Unregister(Reply);
            if (version == Protocol) Versions.Add(rpc, Protocol);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(ZNet), "RPC_PeerInfo")]
        private static bool CheckVersion(ZNet __instance, ZRpc __0)
        {
            if (!Required || !__instance.IsServer()) return true;
            if (Matches(__0)) { Diagnostics.Event(DiagEvent.Handshake); return true; }
            Diagnostics.Event(DiagEvent.VersionMismatch);
            ZLog.LogWarning("ValheimQoL requires matching version:slots:planting:map:building:crafting:carts:boats:chestPlanting:recoverableArrows:neckDropBoost:sleepProgress " + Protocol);
            __0.Invoke("Error", (int)ZNet.ConnectionStatus.ErrorVersion);
            return false;
        }
    }
}
