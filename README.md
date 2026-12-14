# Slow-motion Impacts

A plugin for Kerbal Space Program 1.12 that turns crashes into slow motion. When the craft you fly hits something, or is about to, physics warp drops to a slow-motion rate so you can watch the impact (or still save the landing). When it is over, the game returns to normal speed by itself.

Inspired by the deathcam in GTA.

- **No dependencies.** Works with stock KSP. It does not need Better Time Warp, and it leaves Better Time Warp alone if you use it.
- **KSP version:** made and tested on 1.12.5; should work on any 1.12.x.
- **Licence:** GPL-3.0 (see [LICENSE](LICENSE)).
- **Recommended** Install the mod "Volumetric Explosion FX" alongside this, to enjoy more realistic explosions and part disintegration in slow motion.

## What to look for

The mod adds one button to the stock toolbar in flight: a snail. Its badge shows the state.

| Button | Meaning |
|:---:|---|
| <img src="SlowMoImpacts/Icons/slowmo-off.png" width="76" alt="snail, no badge"> | Off |
| <img src="SlowMoImpacts/Icons/slowmo-on-contact.png" width="76" alt="snail with an X badge"> | On, slow motion **at contact** (default) |
| <img src="SlowMoImpacts/Icons/slowmo-on-predict.png" width="76" alt="snail with a warning badge"> | On, slow motion **before impact** |

- **Left click:** turn the mod on or off.
- **Right click:** open or close the settings window.

The mod is **on** after a new install, in the "At contact" mode. In your first flight a message tells you that it is on and which button it has.

## What it does

- **Two trigger modes.**
  - *At contact:* slow motion starts when a part of your craft hits something hard enough to break.
  - *Before impact:* the mod looks a short time ahead (2 game seconds by default) and starts slow motion before a hit that would break something, so you see the whole crash, or have time to pull up.
- **Only hits that matter.** The speed that counts comes from KSP's own break rule for the parts that would touch first (landing gear included), so a normal landing, take-off or taxi does not trigger it.
- **Smooth start.** The game speed is halved once per physics step until it reaches the slowest step. A sudden jump to a very slow rate can tear weak joints apart.
- **Auto-end.** After 1 game second without danger (on by default), the game speeds up smoothly back to 1x within 1.5 seconds.
- **Ending it yourself.** Go back to 1x with KSP's stop-warp key (default "/", Settings > Input, "Time warp stop"). After you end it, slow motion does not come back for the same crash, only for a new one.
- **Your own slow motion is left alone.** If you are already at a physics rate below 1x (for example a Better Time Warp slow-motion set), the mod does not take over.
- **Impact report.** After each crash, one report goes into KSP's message list (the envelope button): what was hit, at which speed, which part breaks at which speed, how many parts were lost and how long the slow motion lasted.
- **Your rates are restored.** The mod uses its own slow-motion steps only while slow motion runs, then puts your previous warp rates back.

## Settings window (right click)

<img src="docs/settings-window.png" alt="The settings window">

- **Slow-motion Impacts ON:** the same as a left click on the button.
- **Trigger:** "At contact" or "Before impact". Clicking a mode also turns the mod on.
- **Watch:** what may start slow motion. At least one stays on.
  - *Ground:* the ground, buildings and the runway.
  - *Water:* the sea.
  - *Craft:* other craft. Off by default, still being tested.
  - *Kerbals:* kerbals on EVA, including the one you fly. Off by default, still being tested.
  - *Part loss:* a part of your craft is destroyed or breaks off. Off by default.
- **Impact report in messages:** the report described above.
- **End slow motion by itself:** auto-end.
- **Slow-motion steps:** the three rates of the mod's own physics warp (default 0.5x, 0.25x and 0.1x). An impact goes to step 3. The lowest allowed step is 0.05x. Below 0.1x, weak joints may snap when slow motion starts.
- **Look-ahead:** how far ahead "Before impact" looks, in game seconds (0.2 to 10, default 2).
- **Auto-end after:** game seconds without danger before the auto-end (0.2 to 30, default 1).
- **Apply / Defaults:** saves the five fields, or restores their defaults. A green note means saved; a red-orange note names what was not accepted.

Settings are kept in `GameData/SlowMoImpacts/PluginData/settings.cfg` (created on the first change). They apply to every save game.

## Screenshots

<img src="docs/slow-motion.png" alt="A crash in slow motion">

<img src="docs/impact-report.png" alt="An impact report in the message list">

## Installation

- **CKAN:** search for "Slow-motion Impacts".
- **By hand:** download the zip from [Releases](https://github.com/silkiebear/SlowMoImpacts/releases) and copy its `GameData/SlowMoImpacts` folder into your KSP `GameData` folder. To update, delete the old `GameData/SlowMoImpacts/Plugins` and `Icons` folders first; keep `PluginData` if you want to keep your settings.

## Good to know

- Physics warp is global in KSP: every loaded craft slows down, not only yours.
- While the mod is on, KSP's "physics warp" warning dialog is not shown (it would pop up at every slow-motion start). Turning the mod off brings back your own setting.
- At 0.1x the game runs 10 times slower in real time, and your control inputs take effect just as slowly; at 0.05x, 20 times. 0.1x is a good lowest step if you want to fly out of a dive.
- The log lines start with `[SlowMoImpacts]` (in `KSP.log`). Please attach `KSP.log` to bug reports.

## Building from source

The source is in `src/` (C# 7.3, .NET Framework 4.7.2, SDK-style project). It needs the .NET SDK and the managed DLLs of your KSP install:

```
dotnet build src/SlowMoImpacts.csproj -c Release -p:KspRefs="C:\Games\Kerbal Space Program\KSP_x64_Data\Managed"
```

Copy `src/bin/Release/SlowMoImpacts.dll` into `GameData/SlowMoImpacts/Plugins/`. The `SlowMoImpacts` folder of this repository is the GameData folder without the DLL.

## Licence

Copyright (C) 2026 silkiebear. Slow-motion Impacts is free software under the GNU General Public License version 3 (GPL-3.0-only); see [LICENSE](LICENSE). It comes with no warranty. Jeb was harmed many times during tests of this mod.
