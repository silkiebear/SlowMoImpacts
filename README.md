# Slow-motion Impacts

A plugin for Kerbal Space Program 1.12 that turns crashes into slow motion. When the craft you fly hits something, or is about to, physics warp drops to a slow-motion rate so you can watch the impact (or still save the landing). When it is over, the game returns to normal speed by itself.

Inspired by the deathcam in GTA.

- **No dependencies.** Works with stock KSP. It does not need Better Time Warp, and it leaves Better Time Warp alone if you use it.
- **KSP version:** made and tested on 1.12.5; should work on any 1.12.x.
- **Licence:** GPL-3.0 (see [LICENSE](LICENSE)).
- **Recommended:** install the mod "Volumetric Explosion FX" alongside this, to enjoy more realistic explosions and part disintegration in slow motion.

## What to look for

The mod adds one button to the stock toolbar in flight: a snail. Its badge shows the state.

| Button | Meaning |
|:---:|---|
| <img src="SlowMoImpacts/Icons/slowmo-off.png" width="76" alt="snail, no badge"> | Off |
| <img src="SlowMoImpacts/Icons/slowmo-on-contact.png" width="76" alt="snail with an X badge"> | On, slow motion **at impact** (default) |
| <img src="SlowMoImpacts/Icons/slowmo-on-predict.png" width="76" alt="snail with a warning badge"> | On, slow motion **before impact** |

- **Left click:** turn the mod on or off.
- **Right click:** open or close the settings window.

The mod is **on** after a new install, in the "At impact" mode. In your first flight a message tells you that it is on and which button it has.

## What it does

- **Two trigger modes.**
  - *At impact:* slow motion starts when a part of your craft hits something hard enough to break.
  - *Before impact:* the mod looks a short time ahead (2 game seconds by default) and starts slow motion before a hit that would break something, so you see the whole crash, or have time to pull up.
- **Only hits that matter.** The speed that counts comes from KSP's own break rule for the parts that would touch first (landing gear included), so a normal landing, take-off or taxi does not trigger it.
- **Smooth start.** The game speed is lowered by a fifth on each physics step until it reaches the slowest step. A sudden jump to a very slow rate can tear weak joints apart.
- **Protection against break-ups caused by slow motion itself.** While the physics steps are shorter, joints are strengthened to match, then restored; before a predicted hit, KSP's collision damage is briefly held off for your craft while slow motion starts; and overlapping debris is kept from being thrown apart.
- **Auto-end.** On by default. After 1 game second without danger, or once every piece of the crash has been moving slower than 1 m/s for about 6 real seconds, the game speeds up smoothly back to 1x within 1.5 seconds. 3 seconds later (1 second in "Before impact") the mod is ready for the next hit, also while wreckage is still exploding.
- **Ending it yourself.** Go back to 1x with KSP's stop-warp key (default "/", Settings > Input, "Time warp stop"). After you end it, slow motion does not come back for the same crash, only for a new one.
- **Your own slow motion is left alone.** If you are already at a physics rate below 1x (for example a Better Time Warp slow-motion set), the mod does not take over.
- **Parts with more than one collider.** In slow motion, only an outer collision shape of a part (an engine nozzle, for example) may touch something in a physics step, and KSP ignores such a contact. The mod passes a hard one on to KSP's own damage rule, so parts do not survive hits that would destroy them at normal speed.
- **Impact report.** After each crash, one report goes into KSP's message list (the envelope button): which part hit what, why a lost part was lost (hit, water, G-force, pressure, overheating, broken joint or gear), at which speed, which part breaks at which speed, the damage, the kerbals lost and how long the slow motion lasted (without pauses). There is no report when nothing broke and you ended slow motion yourself. It waits (up to about 20 seconds) for the pieces to stop moving. On a tumbling craft, the hardest hit speed in the report can read high.
- **Your rates are restored.** The mod uses its own slow-motion steps only while slow motion runs, then puts your previous warp rates back.

## Settings window (right click)

<img src="docs/settings-window.png" alt="The settings window">

- **Slow-motion Impacts ON:** the same as a left click on the button.
- **Trigger:** "At impact" or "Before impact". Clicking a mode also turns the mod on.
- **Watch:** what may start slow motion. At least one stays on.
  - *Ground:* the ground, buildings and the runway.
  - *Water:* the sea, including a part of your craft that the water destroys.
  - *Craft:* other craft. Off by default, still being tested.
  - *Kerbals:* kerbals on EVA, including the one you fly. Off by default, still being tested.
  - *Part loss:* a part of your craft is destroyed or breaks off. Off by default.
- **Impact report in messages:** the report described above.
- **Diagnostics in log:** writes detailed lines to `KSP.log`. Off by default. See [Bug reports](#bug-reports).
- **End slow motion by itself:** auto-end.
- **Limit overlap push:** keeps overlapping pieces from being thrown apart during slow motion. On by default. With it off, nearby debris may explode.
- **Slow-motion steps:** the three rates of the mod's own physics warp (default 0.5x, 0.25x and 0.1x). An impact goes to step 3. The lowest allowed step is 0.05x. Below 0.1x, weak joints may snap when slow motion starts.
- **Look-ahead:** how far ahead "Before impact" looks, in game seconds (0.2 to 10, default 2).
- **Auto-end after:** game seconds without danger before the auto-end (0.2 to 30, default 1). A wreck that has come to rest ends slow motion sooner.
- **Apply / Defaults:** saves the five fields, or restores their defaults. A green note means saved; a red-orange note names what was not accepted.

Settings are kept in `GameData/SlowMoImpacts/PluginData/settings.cfg` (created on the first change). They apply to every save game. Settings that the window does not show have a comment line in the file.

Keys for clashes with other mods, all `True` by default:

- `rampGuard` (file only): holds off KSP's collision damage while slow motion starts before a predicted hit.
- `jointScale` (file only): strengthens joints while the physics steps are shorter.
- `hullDamage` (file only): full damage in slow motion for parts with more than one collider, such as engines (see above).
- `pushLimit`: the "Limit overlap push" checkbox.

The key `diagnostics` (`False` by default) is the "Diagnostics in log" checkbox.

## Screenshots

<img src="docs/slow-motion.png" alt="A crash in slow motion">

<img src="docs/impact-report.png" alt="An impact report in the message list">

## Installation

- **CKAN:** submitted, not listed yet. Once it is, search for "Slow-motion Impacts".
- **By hand:** download the zip from [Releases](https://github.com/silkiebear/SlowMoImpacts/releases) and copy its `GameData/SlowMoImpacts` folder into your KSP `GameData` folder. To update, delete the old `GameData/SlowMoImpacts/Plugins` and `Icons` folders first; keep `PluginData` if you want to keep your settings.

## Good to know

- Physics warp is global in KSP: every loaded craft slows down, not only yours.
- Physics is not exactly the same in slow motion as at normal speed: a crash can break a few parts more or less.
- While the mod is on, KSP's "physics warp" warning dialog is not shown (it would pop up at every slow-motion start). Turning the mod off brings back your own setting.
- At 0.1x the game runs 10 times slower in real time, and your control inputs take effect just as slowly; at 0.05x, 20 times. 0.1x is a good lowest step if you want to fly out of a dive.

## Bug reports

1. In the settings window, tick "Diagnostics in log".
2. Repeat the problem.
3. Untick the box again (the log grows quickly while it is on).
4. Attach `KSP.log` from your KSP folder to an [issue](https://github.com/silkiebear/SlowMoImpacts/issues) or to the forum thread, before you start KSP again. The mod's lines start with `[SlowMoImpacts]`.

## Reading the source

Start with [`src/SlowMoController.cs`](src/SlowMoController.cs). It opens with an overview of how the mod works, what each file does and the KSP words used in the comments. Every class, method and field is explained where it stands.

## Building from source

The source is in `src/` (C# 7.3, .NET Framework 4.7.2, SDK-style project). It needs the .NET SDK and the managed DLLs of your KSP install:

```
dotnet build src/SlowMoImpacts.csproj -c Release -p:KspRefs="C:\Games\Kerbal Space Program\KSP_x64_Data\Managed"
```

Copy `src/bin/Release/SlowMoImpacts.dll` into `GameData/SlowMoImpacts/Plugins/`. The `SlowMoImpacts` folder of this repository is the GameData folder without the DLL.

## Licence

Copyright (C) 2026 silkiebear. Slow-motion Impacts is free software under the GNU General Public License version 3 (GPL-3.0-only); see [LICENSE](LICENSE). It comes with no warranty. Jeb was harmed many times during tests of this mod.
