# Valheim QoL

Experimental C# plugin for BepInEx 5 and Harmony. Build with `.\build.cmd` on
64-bit Windows using .NET Framework 4.8. Set `VALHEIM_DIR` to your Valheim
directory if Steam is installed outside the default location. The project
references your installed game and BepInEx assemblies. The only file to deploy
is `artifacts\ValheimQoL.dll`.

## Dedicated slots

The inventory adds one slot each for helmet, chest, legs, cape, utility and
trinket, plus three food and three ammunition slots. Equipping gear moves it
into place. Sorting leaves existing hotbar stacks alone. Carry weight and
equipment effects use the game rules. The supported base inventory is 8 by 4.
Avoid other inventory layout plugins. [ExtraSlots](https://github.com/shudnal/ExtraSlots)
was a design reference and is incompatible with this plugin.

## Test before deployment

Back up the world and characters. Use a disposable world and fresh characters
on a test server. Copy the DLL into BepInEx/plugins on each stopped instance.
The enabled server checks for matching plugin versions and enabled slots.
Automatic distribution with Auto Mod Sync has not been verified.

1. Run `tests/check.ps1` after building to check patch signatures against the
   installed game. Run `codeint check` for code quality.
2. Connect two clients. Confirm a missing or mismatched client is rejected.
3. Drag, equip, unequip and swap gear. Check invalid drops, full bags, weight,
   stack splitting, food use, ammo consumption and controller navigation.
4. Record every stack, save, reconnect, restart the server and compare counts.
   Repeat after death, including partial recovery and taking the entire grave.
5. Test removal on a copy. Recover all graves first. Set `DedicatedSlots = false`
   in `BepInEx/config/avidianity.ValheimQoL.cfg` on the server and clients.
   Restart with the plugin still installed, empty the extra cells, save,
   reconnect and check counts before removing the DLL.

Slot items are serialized separately in character custom data. They will be
inaccessible without the plugin until recovered. Keep backups. In-game save
recovery, network timing, UI placement and multiplayer behavior still need
validation. Do not use on a valued character yet.
