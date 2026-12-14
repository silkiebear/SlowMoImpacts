# Changelog

## 0.3.2.1 (first public release)

- Slow motion at contact or before impact, with the mod's own three slow-motion steps (0.5x, 0.25x, 0.1x by default; lowest 0.05x) and a smooth start.
- Thresholds from KSP's break rule for the parts that would touch first, landing gear included.
- Watch row: Ground, Water, Craft, Kerbals, Part loss. Craft and Kerbals are off by default until they have been tested more.
- Auto-end after 1 game second without danger, with a smooth return to 1x; ending slow motion yourself is respected for the rest of the crash.
- Your own slow motion (any physics rate below 1x, for example from Better Time Warp) is left alone.
- One impact report per crash in KSP's message list.
- On by default in the "At contact" mode, with a one-time message in the first flight that names the toolbar button.
- No dependencies.
