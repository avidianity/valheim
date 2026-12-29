using BepInEx;
using HarmonyLib;

namespace ValheimQoL
{
    [BepInPlugin(Id, "Valheim QoL", Version)]
    [BepInIncompatibility("shudnal.ExtraSlots")]
    public sealed class Plugin : BaseUnityPlugin
    {
        internal const string Version = "0.1.0";
        private const string Id = "avidianity.ValheimQoL";
        internal static bool EnabledSlots;
        private static bool dirty;

        private void Awake()
        {
            EnabledSlots = Config.Bind("Inventory", "DedicatedSlots", true,
                "Enable dedicated slots on startup. Disable to empty them before removal.").Value;
            new Harmony(Id).PatchAll(typeof(Plugin).Assembly);
        }

        internal static void MarkDirty() { dirty = true; }

        private void LateUpdate()
        {
            if (!dirty || !EnabledSlots || !Player.m_localPlayer) return;
            dirty = false;
            Slots.Refresh(Player.m_localPlayer);
        }
    }
}
