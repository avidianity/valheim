using System;

namespace ValheimQoL
{
    // Only these codes and bounded integers can cross the diagnostic channel.
    // The handshake requires the same mod version before interpreting codes.
    internal enum DiagEvent
    {
        Unknown = 0,
        Startup, Shutdown, PatchFailure, VersionMismatch, Handshake, SessionStart, SessionEnd,
        PacketRejected, UploadDropped, UploadSent, UploadReceived, PeerJoined, PeerLeft,
        SlotSave, SlotRestore, GraveFit, InventoryTake, InventoryDeath, SlotBackup, SlotRejected,
        SlotLayoutFallback, InventoryIntegrity, InventoryFailure, SlotDropBlocked, SlotUpgradeBlocked,
        SlotGearMoved, SlotStackMoved, SlotControllerMove, SlotControllerJump,
        BuildCamera, FirstPerson, CameraFrames, CameraClip, PlantRecipes, PlantBlocked, PlantPlaced,
        PlantFailed, BuildBlocked, BuildPlaced, BuildMissing, ChestWaiting, ChestRequest, ChestGranted,
        ChestDenied, ChestBusy, ChestStale, ChestDebit, ChestMismatch, BuildFailure,
        MapOpened, MapBackup, MapUnavailable, MapConnected, MapStopped, MapPacketRejected, MapSaved,
        MapSaveFailed, MapJournalFailed, MapRateLimited, MapBytesSent, MapBytesReceived, MapResend,
        PinImport, PinAttempt, PinRetry, PinApplied, PinConflict, PinRejected, PinDuplicate,
        PinCancelled, PinPrivate, PinRestored, PinAckTiming, MapBacklog, MapTiming, MapSaveTiming,
        SlotTiming, GraveTiming, ChestScanTiming, BuildTiming, PlantTiming, CameraTiming,
        SessionHealth, CraftPaid, CraftMissing, CraftWaiting, CraftFailure, CraftTiming,
        RepairAll, RepairFailure, QuickDeposit, DepositFailure, CartFailure, DiagnosticsDropped,
        DepositBlocked, DepositWaiting, DepositTimeout, DepositCancelled, DepositTiming,
        ChestStored, FuelLoaded, InputLoaded, CartScanTiming, CartPopulation, CartSent, CartReceived,
        CartRendered, CartExpired, CartInvalid, CartSendFailed, MeleeTiming, MeleeRaised, MeleeLowered,
        MeleeFallback, DiagnosticConnectionFailure,
        CartStabilized, CartHitch, CartWheelCorrection, CartHandoff, CartRecovered, CartUnsupported,
        BoatPopulation, ChestRefuel, RefuelRejected,
        BoatStabilized, BoatCapsized, BoatObstructed, BoatRecovered, BoatPhysicsFailure,
        BoatRecoveryTiming, BoatQueryFull, ActionSpeedMaintained,
        FrameWindow, ClientFps, FixedWindow, PhysicsWindow, RuntimeMemory, RuntimeWorld,
        RuntimeNetwork, WorldSave, RuntimeSpike, SpikeContext, SamplerFailure, ScriptWindow, FixedTailWindow,
        PatchUprooted, UprootDenied, PlantPaid, ArrowRecovered, ArrowBroken, ArrowRecoveryFailure,
        UpdateWindow, LateUpdateWindow, RuntimeGc, RuntimeNetQuality, SpikePhase, ZoneSpawnTiming,
        BowAimTiming, BowAimRestored, BowAimSteep, BowAimFailure,
        BlockRecoveryCancel, BlockUnfreeze, BlockQueueCleared,
        CartCoopAssist, BerryPlanted, BerryRestored, BoatDestroyed,
        RuntimeError, ConfigSnapshot, WriterEviction, WriterDrainTimeout,
        PlantResult, CropHarvest, CropRegrown, CropStunted, UprootResult, CropTagFailed,
        ResourceHit, ResourceDestroyed, ToolTooWeak, ToolBroken, PickupBlocked, EncumberedChanged,
        BlockOutcome, BlockCancelDetail, BlockCancelRejected, CombatStagger, PlayerDeath,
        BowClothHook, BowShot, ArrowSurfaceSummary, MeleeAimSummary,
        ActionSlowdownUnknown, BowAimAnomaly, CartDetach,
        AccessDenied, AccessTimeout, CraftResult, BuildResult, ChestSaveFailed, SlotDeferred,
        InventoryDeposit, MassHarvest, NeckDropBoost, SleepProgress
    }

    internal struct DiagRecord
    {
        internal DiagEvent Code;
        internal int A, B, C, D, Count, Level;
        // Sender age and send order. Zero for records made on this machine.
        internal int AgeMs, Seq;
        internal long UtcTicks;

        internal DiagRecord(DiagEvent code, int a, int b, int c, int d, int count)
            : this(code, a, b, c, d, count, 0, 0) { }

        internal DiagRecord(DiagEvent code, int a, int b, int c, int d, int count, int ageMs, int seq)
        {
            Code = code;
            A = a;
            B = b;
            C = c;
            D = d;
            Count = count;
            Level = Severity(code);
            UtcTicks = DateTime.UtcNow.Ticks;
            AgeMs = ageMs;
            Seq = seq;
        }

        internal static int Severity(DiagEvent code)
        {
            switch (code)
            {
                case DiagEvent.PatchFailure:
                case DiagEvent.InventoryFailure:
                case DiagEvent.InventoryIntegrity:
                case DiagEvent.SlotRejected:
                case DiagEvent.ChestMismatch:
                case DiagEvent.RepairFailure:
                case DiagEvent.DepositFailure:
                case DiagEvent.CartFailure:
                case DiagEvent.BoatPhysicsFailure:
                case DiagEvent.BowAimFailure:
                case DiagEvent.CraftFailure:
                case DiagEvent.BuildFailure:
                case DiagEvent.ArrowRecoveryFailure:
                case DiagEvent.RuntimeError:
                case DiagEvent.ChestSaveFailed:
                case DiagEvent.MapStopped:
                case DiagEvent.MapSaveFailed:
                case DiagEvent.MapJournalFailed: return 1;
                case DiagEvent.SamplerFailure:
                case DiagEvent.VersionMismatch:
                case DiagEvent.SlotBackup:
                case DiagEvent.SlotLayoutFallback:
                case DiagEvent.PacketRejected:
                case DiagEvent.UploadDropped:
                case DiagEvent.MapBackup:
                case DiagEvent.MapUnavailable:
                case DiagEvent.MapPacketRejected:
                case DiagEvent.MapRateLimited:
                case DiagEvent.PinRejected:
                case DiagEvent.DepositTimeout:
                case DiagEvent.CartExpired:
                case DiagEvent.CartInvalid:
                case DiagEvent.CartSendFailed:
                case DiagEvent.DiagnosticConnectionFailure:
                case DiagEvent.CartUnsupported:
                case DiagEvent.WriterEviction:
                case DiagEvent.WriterDrainTimeout:
                case DiagEvent.CropStunted:
                case DiagEvent.CropTagFailed:
                case DiagEvent.ToolTooWeak:
                case DiagEvent.ToolBroken:
                case DiagEvent.PickupBlocked:
                case DiagEvent.PlayerDeath:
                case DiagEvent.BowClothHook:
                case DiagEvent.BowAimAnomaly:
                case DiagEvent.AccessTimeout:
                case DiagEvent.SlotDeferred:
                case DiagEvent.DiagnosticsDropped: return 2;
                case DiagEvent.SlotControllerMove:
                case DiagEvent.SlotControllerJump:
                case DiagEvent.CameraClip:
                case DiagEvent.PinAttempt: return 4;
                default: return 3;
            }
        }
    }
}
