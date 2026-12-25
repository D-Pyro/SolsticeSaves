# Solstice Saves

A small Windows app that brings your *Sea of Stars* saves from Nintendo Switch to PC.

![The app showing six save slots, each with a manual save and an autosave](docs/screenshot.png)

- Shows the level, play time and date of every save, and what's in the same slot on PC
- Asks before replacing anything
- Backs up your PC saves first, and can restore a backup
- One `.exe`, with nothing to install

## Before you start

- You need your Switch save files on your PC already. The app can't read them from a console.
  They're named `SOS_SaveSlot0`, `Autosave_SOS_SaveSlot0` and so on, with no file extension.
- Close the PC game if it's running. If you've never started it, the app creates its save folder.

## Using the app

1. Download `SolsticeSaves.exe` from the
   [latest release](https://github.com/D-Pyro/SolsticeSaves/releases/latest) and open it. Windows may
   warn that it's from an unknown publisher, because it isn't signed. You can also
   [build it yourself](#building).
2. If your saves aren't found, click **Change** next to **Switch saves** and choose their folder.
   You can also drop the folder, or a `.zip` of it, onto the window.
   The app remembers a folder, but not a zip. A folder named `Switch` next to the app is found automatically.
3. Select the saves you want and click **Install selected**.
4. Start the game. If its store reports a cloud save conflict, choose the local files.

Saves for empty PC slots are selected for you. Anything that would replace a PC save is marked in red.

### Backups

Before changing your PC saves, the app copies them to a `Sea of Stars backup <date>` folder next to
the game's save folder. If a backup with the same saves already exists, it uses that one.

**Restore backup** makes your PC saves match a backup, which removes saves the backup doesn't have.
Your current saves are backed up first, so you can undo it. Backups are never deleted automatically.

### Where things are

| | Folder |
|---|---|
| PC saves | `%USERPROFILE%\AppData\LocalLow\Sabotage Studio\Sea of Stars` |
| Remembered folders | `%LOCALAPPDATA%\Solstice Saves\folders.txt` |

## Compatibility

Tested on Windows 11 with the Epic Games version. Steam should use the same save folder, but that
hasn't been tested. The Game Pass version stores saves differently and isn't supported.

Converting from PC to Switch isn't supported.

## Building

You need the [.NET SDK](https://dotnet.microsoft.com/download), version 8 or later. From the project folder:

```
dotnet build app -c Release
```

This creates `app/bin/Release/net48/SolsticeSaves.exe`. You can also open
`app/SolsticeSaves.csproj` in Visual Studio.

| File | What it does |
|---|---|
| `app/Saves.cs` | Reads, checks, installs, backs up and restores saves |
| `app/App.cs` | Runs the window and draws the pixel art |
| `app/Window.xaml` | Lays out and styles the window |
| `app/make-icon.ps1` | Redraws `app.ico` if the emblem in `Window.xaml` changes |

## How it works

Switch and PC saves use the same format: a length (LEB128) followed by that much UTF-8 JSON. The PC
version adds `.sos` to the file names and lists the saves in `SOS_SaveDataIndex.sos`. The save data
itself is copied unchanged.

Older Switch saves have a lower `saveVersion` than PC saves. **Don't raise it by hand.** The PC game
upgrades old saves when it loads them, and skips rebuilding the party data if the save already says
version 4 or later.

Slot 99 is the game's own temporary slot. The app ignores it, and the game recreates it when needed.

## Disclaimer

This is an unofficial fan project. It isn't affiliated with or endorsed by Sabotage Studio or
Nintendo. All artwork in the app was made for it, and no game files are included.

## License

[MIT](LICENSE)
