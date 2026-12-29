# Valheim dedicated slots

Run `.\build.cmd` on 64-bit Windows with .NET Framework 4.8. The script compiles Build.cs with the included C# compiler.
The build verifies three Thunderstore archives and stages a fresh
`dist/BepInEx` folder. Move an existing output aside before rebuilding.

This first version configures [ExtraSlots 1.2.25](https://github.com/shudnal/ExtraSlots)
with ConditionalConfigSync 1.0.5 and YamlDotNet 16.3.1. Upstream handles inventory
and saves. The profile enables equipment (including utility and trinket), three
food slots and three ammo slots. Extra utility slots, general rows and quick slots
are disabled. The repository license covers our files. Dependencies retain their
own licenses.

## Test on disposable characters first

1. Back up characters and world. Check BepInExPack_Valheim 5.4.2351 on both
   clients and the dedicated server. Check for duplicate plugins and conflicting
   inventory mods before merging the staged files into each stopped installation.
2. Verify both clients can join and see identical slots. Check item weight, full
   inventory swaps, food use and ammo consumption.
3. Disconnect, reconnect and recover a tombstone. Verify every item and stack count.
   Test Auto Mod Sync separately before relying on it to distribute the files.

Empty all special slots and save with the mod active before removing it.
Saving without ExtraSlots can lose items. Keep a separate backup.
