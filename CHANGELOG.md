# Changelog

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
