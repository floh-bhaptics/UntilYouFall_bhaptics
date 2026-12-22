# UntilYouFall_bhaptics
bhaptics support for Until You Fall

## Installation
1. Get the [MelonLoader installer](https://melonwiki.xyz/#/?id=automated-installation) and install the latest version on your game executable.
2. If you had an older version of this mod, delete the "bHaptics" folder from the "Mods" directory. It is not needed anymore.
3. Download the [latest release](https://github.com/floh-bhaptics/UntilYouFall_bhaptics/releases/latest/download/UntilYouFall_bhaptics.zip) of the mod and unzip the contents into the "Mods" directory in your game folder.
4. Start the game. There should be a heartbeat on startup to show you that the mod is working.

## Featured effects
- Getting hit by enemies (directional), projectiles (directional) and ground attacks
- Blocking attacks and hitting enemies, per hand and for two-handed weapons
- Summoning weapons, activating supers, Bulwark
- Crushing crystals and healing
- Dashing and knockback
- Heartbeat at death's door

## Settings
In `UserData/MelonPreferences.cfg`, category `UntilYouFall_bhaptics`:
- `LogHapticEvents`: log every played event

## Building
Set `GameDir` in the .csproj if your game is not in `F:\SteamLibrary\steamapps\common\UntilYouFall`.
The build copies the DLLs into the game's `Mods` folder and creates `Releases\UntilYouFall_bhaptics.zip`.

The `bHaptics` folder contains the original .tact patterns. They are not part of the release, the events come from the bHaptics developer portal.
