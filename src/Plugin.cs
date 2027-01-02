using BepInEx;
using HarmonyLib;
using UnityEngine;

namespace ValheimQoL
{
    [BepInPlugin(Id, "Valheim QoL", Version)]
    [BepInIncompatibility("shudnal.ExtraSlots")]
    [DefaultExecutionOrder(10000)]
    public sealed class Plugin : BaseUnityPlugin
    {
        internal const string Version = "0.5.8";
        internal static bool PerformanceSamples;
        internal static bool BoatHandling;
        internal static bool RemoveActionSlowdown;
        internal static bool CartHandling;
        private const string Id = "avidianity.ValheimQoL";
        internal static bool EnabledSlots, PlantingEnabled, SharedMap, ChestBuilding, ChestCrafting, ChestPlanting;
        internal static bool BuildToggleAllowed, FirstPersonEnabled, VerticalMelee, BowAim, ResponsiveBlock, RecoverableArrows;
        internal static bool InventoryDeposit, MassHarvest, MassHarvestSameTypeOnly, NeckDropBoost;
        internal static bool SleepProgress, SleepProgressWildPickables, SleepProgressGuardianPower;
        internal static float SleepProgressScale = 3f, SleepProgressMaxSeconds = 1800f;
        internal static KeyCode BuildKey, FirstPersonKey;
        internal static KeyCode DepositKey;
        internal static float BuildRadius, InventoryDepositRange = 20f, MassHarvestRange = 6f;
        internal static float ParryWindow = 0.35f;
        internal static BepInEx.Logging.ManualLogSource Log;
        internal static bool CameraDiagnostics;
        private static bool dirty;
        private Harmony harmony;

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

        private void BindGameplayConfig()
        {
            BoatHandling = Config.Bind("Boats", "ImprovedHandling", true,
                "Stabilize and recover capsized vanilla boats. Match on all peers.").Value;
            RemoveActionSlowdown = Config.Bind("Movement", "RemoveActionSlowdown", true,
                "Keep your movement speed during interactions, eating and equipment changes.").Value;
            CartHandling = Config.Bind("Carts", "ImprovedHandling", true,
                "Stabilize vanilla carts and keep their wheels aligned. Match on all peers.").Value;
            DepositKey = Config.Bind("Interaction", "DepositKey", KeyCode.F,
                "Stack matching unequipped backpack items, fill machines, deposit nearby in Tab, or mass harvest. None disables.").Value;
            InventoryDeposit = Config.Bind("Interaction", "InventoryDeposit", true,
                "Press DepositKey while Inventory (Tab) is open to deposit matching backpack items into nearby public chests.").Value;
            InventoryDepositRange = Mathf.Clamp(Config.Bind("Interaction", "InventoryDepositRange", 20f,
                "Horizontal range in meters for Tab inventory deposit into nearby chests (4 to 40).").Value, 4f, 40f);
            MassHarvest = Config.Bind("Interaction", "MassHarvest", true,
                "Press DepositKey while aiming at a ready crop, berry bush, or mushroom to harvest matching nearby pickables.").Value;
            MassHarvestRange = Mathf.Clamp(Config.Bind("Interaction", "MassHarvestRange", 6f,
                "Horizontal range in meters for mass harvesting around the targeted pickable (2 to 15).").Value, 2f, 15f);
            MassHarvestSameTypeOnly = Config.Bind("Interaction", "MassHarvestSameTypeOnly", true,
                "Only mass harvest pickables that drop the same item as the targeted pickable.").Value;
            NeckDropBoost = Config.Bind("Gameplay", "NeckDropBoost", true,
                "Guarantee Neck Tail drops (100% chance, 1-2 tails per 0-star Neck). Match on all peers.").Value;
            BindSleepConfig();
            VerticalMelee = Config.Bind("Combat", "VerticalMelee", true,
                "Aim local melee swings up and down slopes with the crosshair.").Value;
            BowAim = Config.Bind("Combat", "ExpandedBowAim", true,
                "Tilt bow aim animation and steep ranged aim up and down to match the crosshair.").Value;
            ResponsiveBlock = Config.Bind("Combat", "ResponsiveBlock", true,
                "Cancel attacks into an immediate block animation, clear buffered attacks on block, and allow instant counter-attacks after blocking.").Value;
            ParryWindow = Mathf.Clamp(Config.Bind("Combat", "ParryWindow", 0.35f,
                "Timed parry window in seconds (vanilla 0.25, range 0.25 to 0.60).").Value, 0.25f, 0.60f);
            RecoverableArrows = Config.Bind("Combat", "RecoverableArrows", true,
                "Recover fired arrows and crossbow bolts based on impact surface. Match on all peers.").Value;
        }

        private void BindSleepConfig()
        {
            SleepProgress = Config.Bind("Gameplay", "SleepProgress", true,
                "Advance crops, honey, fermenters, machines, animals, and cooldowns when sleeping. Match on all peers.").Value;
            SleepProgressScale = Mathf.Clamp(Config.Bind("Gameplay", "SleepProgressScale", 3f,
                "Multiplier applied to skipped sleep duration for productive timers (1.0 to 10.0).").Value, 1f, 10f);
            SleepProgressMaxSeconds = Mathf.Clamp(Config.Bind("Gameplay", "SleepProgressMaxSeconds", 1800f,
                "Maximum effective seconds advanced per completed sleep (540 to 7200).").Value, 540f, 7200f);
            SleepProgressWildPickables = Config.Bind("Gameplay", "SleepProgressWildPickables", false,
                "Also apply bonus sleep progress to wild (unplanted) pickable bushes, mushrooms, and forage.").Value;
            SleepProgressGuardianPower = Config.Bind("Gameplay", "SleepProgressGuardianPower", true,
                "Advance local Forsaken Power cooldown by effective sleep duration.").Value;
        }

        private void BindInterfaceConfig()
        {
            CameraDiagnostics = Config.Bind("Diagnostics", "CameraSamples", true,
                "Log first-person timing summaries every 10 seconds.").Value;
            SharedMap = Config.Bind("Map", "SharedMap", true,
                "Share exploration and new manual pins in compatible multiplayer worlds. Prefix private pins with !.").Value;
            ChestCrafting = Config.Bind("Crafting", "UseStationChests", true,
                "Craft and upgrade at stations using accessible nearby storage.").Value;
            ChestBuilding = Config.Bind("Building", "UseWorkbenchChests", true,
                "Use accessible storage chests within the workbench radius for hammer construction.").Value;
            EnabledSlots = Config.Bind("Inventory", "DedicatedSlots", true,
                "Enable dedicated slots on startup. Disable to empty them before removal.").Value;
            PlantingEnabled = Config.Bind("Cultivator", "Planting", true,
                "Add planting recipes. Set the same value on server and clients.").Value;
            ChestPlanting = Config.Bind("Cultivator", "UseNearbyChests", true,
                "Plant crops and cultivator recipes using accessible nearby player-built storage.").Value;
            BuildToggleAllowed = Config.Bind("Camera", "BuildCamera", true, "Allow the BuildKey shortcut. The camera starts off and resets when you leave build mode.").Value;
            FirstPersonEnabled = Config.Bind("Camera", "FirstPerson", true, "Allow first person.").Value;
            BuildKey = Config.Bind("Camera", "BuildKey", KeyCode.B, "Toggle while building.").Value;
            FirstPersonKey = Config.Bind("Camera", "FirstPersonKey", KeyCode.F6, "Toggle first person.").Value;
            BuildRadius = Mathf.Clamp(Config.Bind("Camera", "BuildRadius", 10f,
                "Camera travel in meters (1 to 20). Does not extend build reach.").Value, 1f, 20f);
            PerformanceSamples = Config.Bind("Diagnostics", "PerformanceSamples", true,
                "Collect bounded runtime summaries and spike context in active worlds.").Value;
        }

        private void Awake()
        {
            Log = Logger;
            BindGameplayConfig();
            BindInterfaceConfig();
            Diagnostics.Start(Config);
            harmony = new Harmony(Id);
            try { harmony.PatchAll(typeof(Plugin).Assembly); }
            catch (System.Exception error)
            {
                enabled = false;
                Diagnostics.Event(DiagEvent.PatchFailure);
                Diagnostics.Stop();
                Log.LogError(error);
                harmony.UnpatchSelf();
                harmony = null;
                throw;
            }
            if (PerformanceSamples && Diagnostics.Allows(DiagEvent.FrameWindow))
                StartCoroutine(Performance.AfterPhysics());
            Diagnostics.Event(DiagEvent.Startup, Diagnostics.Features);
            Diagnostics.Event(DiagEvent.ConfigSnapshot, (int)System.Math.Round(ParryWindow * 100f),
                (int)System.Math.Round(BuildRadius * 10f), Diagnostics.UploadSeconds, Diagnostics.ConfigFlags());
            Log.LogInfo("Ready " + Version + " removeActionSlowdown=" + RemoveActionSlowdown +
                " boats=" + BoatHandling + " carts=" + CartHandling + " slots=" + EnabledSlots + " planting=" + PlantingEnabled +
                " verticalMelee=" + VerticalMelee + " bowAim=" + BowAim + " responsiveBlock=" + ResponsiveBlock + " parryWindow=" + ParryWindow.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " firstPerson=" + FirstPersonEnabled + " buildCamera=" + BuildToggleAllowed +
                " cameraSamples=" + CameraDiagnostics + " sharedMap=" + SharedMap + " chestBuilding=" + ChestBuilding + " chestCrafting=" + ChestCrafting + " chestPlanting=" + ChestPlanting + " recoverableArrows=" + RecoverableArrows +
                " inventoryDeposit=" + InventoryDeposit + " massHarvest=" + MassHarvest + " neckDropBoost=" + NeckDropBoost +
                " sleepProgress=" + SleepProgress);
        }

        internal static void MarkDirty() { dirty = true; }

        private void OnDestroy()
        {
            ValheimQoL.BowAim.Detach();
            MapSync.Shutdown();
            if (harmony != null) { harmony.UnpatchSelf(); harmony = null; }
            Diagnostics.Stop();
        }
        private void OnApplicationQuit() { Diagnostics.Stop(); }

        private void LateUpdate()
        {
            Performance.LateUpdate();
            Diagnostics.Tick(Time.unscaledTimeAsDouble);
            CartMap.Tick(Time.unscaledTimeAsDouble);
            if (SharedMap)
            {
                long start = Diagnostics.StartTimer();
                MapSync.Tick();
                Diagnostics.Elapsed(DiagEvent.MapTiming, start);
            }
            if (!dirty || !EnabledSlots || !Player.m_localPlayer) return;
            dirty = false;
            Slots.Refresh(Player.m_localPlayer);
        }
    }
}
