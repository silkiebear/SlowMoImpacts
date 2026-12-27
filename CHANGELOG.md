# Changelog

## 0.3.10.3

Bug fixes only; your settings are kept.

- Fixed: an engine or another part with more than one collider could come through a very hard hit in slow motion, although the same hit destroys it at normal speed.
- Fixed: after slow motion ended by itself, exploding wreckage could keep the mod waiting so long that it missed the next impacts.
- Fixed: "Before impact" could start while driving on or off a slope such as the runway edge.
- The impact report names your part, with what it hit or why it was lost in parentheses at the end of the line (hit, water, G-force, pressure, overheating, broken joint or gear).
- With Water on, a part destroyed by the water now starts slow motion, also in a fast, shallow skim.
- No impact report any more when nothing broke and you ended slow motion yourself.
- Fixed: "Real time" in the report counted pauses.
- Fixed: "Hardest hit" could show an impossibly high speed from landing gear.
- KSP's warp message shows the true speed (0.25x and 0.05x, no longer "0.3x" and "0.1x").
- Slow motion no longer lingers over a wreck that has stopped: small bumps and rattles do not keep it going, and it ends once every piece of the crash has been moving slower than 1 m/s for about 6 seconds.
- Fixed: when your craft was completely destroyed, slow motion did not end by itself, and the impact report only came when you left the flight.
- Fixed: the impact report left out the part that hit first, and the kerbal in it. It also counts landing gear that breaks at the same moment as another part.
- Fixed: pausing while the game returns to normal speed could let the game run on behind the pause menu. The same went for switching the mod off during a pause.
- Fixed: a warp key pressed while the game returns to normal speed is now respected.
- Fixed: a needless second report could appear when you left the flight.
- "Before impact" can no longer overlook the ground with very large craft.
- The settings window stays at the edge of the screen when it was dragged over it, instead of jumping to the middle.
- Errors in KSP.log now come with full details, for better bug reports.
- The snail button keeps the pin and scene settings you gave it in Adjustable Mod Panel.
- The settings file now explains the settings that the window does not show. One of them, hullDamage, switches the handling of those parts off.
- For modders: the source code is simplified and commented throughout. Start with `src/SlowMoController.cs`.

## 0.3.8.1

- "At contact" is now called "At impact". Your settings are kept.
- Slow motion starts more gently, in smaller speed steps.
- Fewer break-ups caused by slow motion itself:
  - Joints are strengthened while the physics steps are shorter, then restored.
  - New checkbox "Limit overlap push" (on by default) keeps overlapping debris from being thrown apart. With it off, nearby debris may explode.
  - Before a predicted hit, KSP's collision damage is briefly held off for your craft while slow motion starts.
- "At impact" also reacts when KSP's Collision Enhancer destroys a part.
- Impact report: new layout, one report per crash, lists kerbals lost, and waits (up to about 20 seconds) for the pieces to stop.
- Impossibly high contact speeds (for example from landing legs) are limited.
- The settings window shows "On" or "Paused" and dims Watch buttons that cannot trigger at the moment.
- Fixed: slow motion on the sea floor with Water off.
- New checkbox "Diagnostics in log" (off by default) writes detailed lines to KSP.log. For a bug report: tick it, repeat the problem, untick it, and attach KSP.log.
- New settings-file keys: rampGuard, pushLimit, jointScale, diagnostics.

## 0.3.2.1 (first public release)

- Slow motion at contact or before impact, with the mod's own three slow-motion steps (0.5x, 0.25x, 0.1x by default; lowest 0.05x) and a smooth start.
- Thresholds from KSP's break rule for the parts that would touch first, landing gear included.
- Watch row: Ground, Water, Craft, Kerbals, Part loss. Craft and Kerbals are off by default until they have been tested more.
- Auto-end after 1 game second without danger, with a smooth return to 1x; ending slow motion yourself is respected for the rest of the crash.
- Your own slow motion (any physics rate below 1x, for example from Better Time Warp) is left alone.
- One impact report per crash in KSP's message list.
- On by default in the "At contact" mode, with a one-time message in the first flight that names the toolbar button.
- No dependencies.
