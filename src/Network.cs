using System.Runtime.CompilerServices;
using HarmonyLib;

namespace ValheimQoL
{
    [HarmonyPatch]
    internal static class SlotHandshake
    {
        private const string Query = "ValheimQoL.Slots.Query";
        private const string Reply = "ValheimQoL.Slots.Reply";
        private static readonly ConditionalWeakTable<ZRpc, string> Versions =
            new ConditionalWeakTable<ZRpc, string>();

        [HarmonyPostfix, HarmonyPatch(typeof(ZNet), "OnNewConnection")]
        private static void Register(ZNet __instance, ZNetPeer __0)
        {
            if (!Plugin.EnabledSlots) return;
            ZRpc rpc = __0.m_rpc;
            if (__instance.IsServer())
            {
                rpc.Register<string>(Reply, ReceiveVersion);
                // Ordered RPCs put this before ClientHandshake and the reply before PeerInfo.
                rpc.Invoke(Query);
            }
            else
            {
                // A vanilla server never asks, so it receives only vanilla messages.
                rpc.Register(Query, SendVersion);
            }
        }

        private static void SendVersion(ZRpc rpc)
        {
            rpc.Invoke(Reply, Plugin.Version);
        }

        private static void ReceiveVersion(ZRpc rpc, string version)
        {
            rpc.Unregister(Reply);
            Versions.Add(rpc, version);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(ZNet), "RPC_PeerInfo")]
        private static bool CheckVersion(ZNet __instance, ZRpc __0)
        {
            if (!Plugin.EnabledSlots || !__instance.IsServer()) return true;
            string version;
            if (Versions.TryGetValue(__0, out version) && version == Plugin.Version) return true;

            ZLog.LogWarning("ValheimQoL requires slots enabled and version " + Plugin.Version +
                ". Client slots are missing, disabled or incompatible.");
            __0.Invoke("Error", (int)ZNet.ConnectionStatus.ErrorVersion);
            return false;
        }
    }
}
