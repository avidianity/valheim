using BepInEx;
using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    [BepInPlugin(Id, "Valheim QoL", Version)]
    [BepInIncompatibility("shudnal.ExtraSlots")]
    public sealed class Plugin : BaseUnityPlugin
    {
        internal const string Version = "0.2.0";
        private const string Id = "avidianity.ValheimQoL";
        internal static bool EnabledSlots, PlantingEnabled;
        internal static bool BuildToggleAllowed, FirstPersonEnabled;
        internal static KeyCode BuildKey, FirstPersonKey;
        internal static float BuildRadius;
        private static bool dirty;

        // Reuse Valheim's own chat, menu, cutscene and teleport checks.
        private static readonly System.Func<Player, bool> TakeInput =
            (System.Func<Player, bool>)System.Delegate.CreateDelegate(typeof(System.Func<Player, bool>),
                AccessTools.Method(typeof(Player), "TakeInput", System.Type.EmptyTypes));

        internal static bool CanUseCamera(Player player)
        {
            return player && !player.IsDead() && !player.IsTeleporting() &&
                !player.InCutscene() && !GameCamera.InFreeFly();
        }

        internal static bool CameraInputAllowed()
        {
            var player = Player.m_localPlayer;
            return player && Hud.instance && TakeInput(player) && !Hud.InRadial() && !Hud.IsPieceSelectionVisible();
        }

        private void Awake()
        {
            EnabledSlots = Config.Bind("Inventory", "DedicatedSlots", true,
                "Enable dedicated slots on startup. Disable to empty them before removal.").Value;
            PlantingEnabled = Config.Bind("Cultivator", "Planting", true,
                "Add planting recipes. Set the same value on server and clients.").Value;
            BuildToggleAllowed = Config.Bind("Camera", "BuildCamera", true, "Allow the BuildKey shortcut. The camera starts off and resets when you leave build mode.").Value;
            FirstPersonEnabled = Config.Bind("Camera", "FirstPerson", true, "Allow first person.").Value;
            BuildKey = Config.Bind("Camera", "BuildKey", KeyCode.B, "Toggle while building.").Value;
            FirstPersonKey = Config.Bind("Camera", "FirstPersonKey", KeyCode.F6, "Toggle first person.").Value;
            BuildRadius = Mathf.Clamp(Config.Bind("Camera", "BuildRadius", 10f,
                "Camera travel in meters (1 to 20). Does not extend build reach.").Value, 1f, 20f);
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
