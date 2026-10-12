# Blood West Blink

An experimental **Blood West** mod that adds a Dishonored-inspired aimed teleport ability. Current version: **0.1.8**. The mod uses Blood West's own hand model; mist and sound effects are generated procedurally. No Dishonored assets are used.

## Features

- A swirling blue mist marks valid destinations; red mist indicates that teleportation is blocked.
- Teleport up to 15 meters with a 2-second cooldown by default.
- Left-hand casting gestures, finger curling, hand glow, and charging and teleport sounds.
- Ledge detection and checks for enough space to fit the player.
- Destination locking when the key is released and safe-zone state reconciliation after teleportation.

## Installation

Tested on Windows x64 with the Steam version of Blood West 5.1.2 / Unity 2022.3.62f2 and BepInEx 5.4.23.5.

1. Close the game.
2. Install [BepInEx 5 x64 for Windows](https://github.com/BepInEx/BepInEx/releases/tag/v5.4.23.5). Extract the archive contents next to `Blood West.exe`.
3. Launch the game once, then close it to generate the configuration files.
4. In `BepInEx/config/BepInEx.cfg`, under `[Chainloader]`, set **`HideManagerGameObject = true`**. On the tested installation, the mod loaded but did not run without this setting.
5. Copy [BloodWestBlink.dll](dist/BloodWestBlink.dll) into `BepInEx/plugins/BloodWestBlink/`.
6. Launch the game normally, including through Steam.

## Controls

| Action | Input |
| --- | --- |
| Aim and charge the ability | Hold **V** or **F6** |
| Teleport | Release the key while the destination is blue |
| Cancel | Right mouse button or Escape |

Releasing the key starts a 0.12-second casting delay. The destination is locked, and the surface, range, and obstacles are checked again before teleporting. The ability is disabled in menus, during dialogue, while sleeping, after death, and while climbing a ladder.

## Configuration

After launching the game, edit `BepInEx/config/local.bloodwest.blink.cfg` with the game closed.

| Section | Setting | Default |
| --- | --- | --- |
| Blink | Key | V (F6 remains a fallback key) |
| Blink | Range | 15 meters |
| Blink | Cooldown | 2 seconds |
| Visuals | LeftHandAnimation | true |
| Visuals | Diagnostics | false |
| Audio | Volume | 0.55, adjustable from 0 to 1 |

The mod plays sound through FMOD and has its own volume setting. Enable `Diagnostics` to display technical status messages.

## Building

Requires an installed copy of the game, BepInEx 5, and a .NET SDK with the C# compiler. Building does not modify the game directory or download game libraries.

```powershell
.\build.ps1 -GameDirectory 'C:\Program Files (x86)\Steam\steamapps\common\Blood West'
```

Output: `dist/BloodWestBlink.dll`. The script references DLLs from your local game installation at compile time; those libraries are not included in this repository. The build was verified with .NET SDK 10.0.301.

## Status and limitations

This is a prototype. Teleportation, mist, and the hand gesture have been tested in-game by the user. The latest **0.1.8** fixes for sprinting with Shift, safe-zone state, and ledge targeting compile successfully but still need in-game verification. The build script has been verified separately.

Surface checks may reject narrow or uneven ledges. Hand poses depend on the equipped weapon. Instant movement can skip intermediate game triggers; the safe-zone fix does not provide general support for all story, water, or other triggers. The field of view briefly widens during teleportation.

When reporting a bug, include your game version, equipped weapon, a description of the location, and relevant lines from `BepInEx/LogOutput.log`. The log records rejection reasons and teleport coordinates.

To uninstall, close the game and remove `BepInEx/plugins/BloodWestBlink`. The mod does not replace the game's original DLLs.

## Files

- `src/Blink.cs` — destination selection, teleportation, mist, and safe-zone state handling.
- `src/BlinkHand.cs` — temporary poses applied to the existing left-arm skeleton.
- `src/BlinkAudio.cs` — sound synthesis and FMOD playback.
- `build.ps1` — builds against libraries from a local game installation.
- `dist/BloodWestBlink.dll` — compiled plugin.
