using System;
using System.Globalization;
using UnityEngine;

namespace SlowMoImpacts
{
    // Settings window (spec S6.3, layout of 9 Dec 2026, texts of 11 Dec 2026, Watch row and report checkbox of 0.2.3, mode order, look-ahead and auto-end of 0.3.1.1, coloured note of 0.3.2.1, ramp-guard checkbox of the 0.3.3.1 test build, At impact wording, dimmed Watch buttons and the push-limit checkbox of the 0.3.4.1 test build, the saved push-limit checkbox of 0.3.5.1, its warning line and no test checkboxes in 0.3.6.1, the diagnostics checkbox in 0.3.8.1): KSP's own GUI skin. Opened and closed by a right click on the launcher button,
    // closed by the small "x" in the top-right corner. Owned by SlowMoController, which calls Draw from OnGUI.
    // Frame, "x", separators, dimmed help text and click lock adapted from VolumetricsPerformance 0.3.0 SettingsWindow.
    internal sealed class SettingsWindow
    {
        internal const string Title = "Slow-motion Impacts";
        private const int WindowId = 0x534D4931;
        private const string LockId = "SlowMoImpacts_window";
        private const float Width = 340f;

        private const string ToggleLabel = " Slow-motion Impacts ON";
        private const string ReportLabel = " Impact report in messages";
        private const string DiagLabel = " Diagnostics in log";   // NEW 0.3.8.1 (spec S6.3e1b)
        private const string AutoEndLabel = " End slow motion by itself";
        private const string PushLabel = " Limit overlap push";   // NEW 0.3.5.1 (spec S4.10, S6.3e3)
        // NEW 0.3.6.1 (spec S6.3e3, owner 19 Dec 2026: keep the push limit on, with a short warning when it is off). K from 3e2 T9:
        // with the checkbox off, resting debris about 170 m away exploded when a kerbal's slow motion started (about 80 parts lost in
        // 2 of 2 runs); with it on, 0, 0 and 20 parts in 3 runs.
        private const string PushOffNote = "Off: nearby debris may explode.";
        private const string LastWatchNote = "At least one must stay on.";
        private const float NoteSeconds = 3f;
        private const float DimAlpha = 0.4f;     // Watch buttons that cannot trigger now (spec S6.3d, NEW 0.3.4.1)
        // Mode-button images: the 24-pixel copies of the two "on" toolbar icons, so players see which badge means
        // which mode (spec S6.3c). Missing file: the button shows its text only, one log line.
        private static readonly string[] BadgeNames = { "slowmo-on-predict-24", "slowmo-on-contact-24" };
        private static Texture2D[] badges;
        private static readonly Color SelectedText = new Color(1f, 0.824f, 0.29f, 1f);   // #ffd24a, KSP's tooltip-title yellow
        private static readonly Color OtherText = new Color(0.62f, 0.62f, 0.62f, 1f);

        private readonly Func<string> describeStatus;
        private readonly Action<string> onSwitchChanged;
        private Rect rect;
        private bool open;
        private bool locked;
        private bool moved;
        private bool closeRequested;
        private string step1Text = "";
        private string step2Text = "";
        private string step3Text = "";
        private string lookText = "";
        private string afterText = "";
        private string stepNote = "";
        // Colour of the note under Apply and Defaults (NEW 0.3.2.1, owner 14 Dec 2026): green = saved, yellow-green = defaults
        // restored, red-orange = not saved. Bold, with a line below it, so it is not taken for one of the dimmed hint lines.
        private Color stepNoteColor = SavedColor;
        private static readonly Color SavedColor = new Color(0.45f, 0.9f, 0.45f, 1f);
        private static readonly Color DefaultsColor = new Color(0.78f, 0.9f, 0.3f, 1f);
        private static readonly Color NotSavedColor = new Color(1f, 0.47f, 0.25f, 1f);
        private GUIStyle noteStyle;
        private GUIStyle hintStyle;
        private GUIStyle closeStyle;
        private GUIStyle selectedStyle;
        private GUIStyle otherStyle;
        private GUIStyle watchOnStyle;
        private GUIStyle watchOffStyle;
        private GUIStyle warnStyle;
        // Whether the push-off note is drawn, set only in the Layout pass so every IMGUI pass of a frame draws the same controls.
        private bool pushNoteShown;
        private string statusNote = "";
        private float statusNoteUntil = -1f;
        private static Texture2D lineTexture;

        // stateText: the status line. switchChanged: called with "enabled" or "mode" after the checkbox or a mode button
        // changed a setting (the controller posts the message and logs it), with "watch" or "report" after a Watch button or
        // the report checkbox, "autoend" after the auto-end checkbox, "push" after the push-limit checkbox (log line only), "diagnostics"
        // after the diagnostics checkbox.
        internal SettingsWindow(Func<string> stateText, Action<string> switchChanged)
        {
            describeStatus = stateText;
            onSwitchChanged = switchChanged;
        }

        internal bool IsOpen
        {
            get { return open; }
        }

        // Right click on the launcher button.
        internal void Toggle()
        {
            if (open)
            {
                Close("button");
            }
            else
            {
                Open();
            }
        }

        internal void Open()
        {
            float x = Settings.WindowX;
            float y = Settings.WindowY;
            if (x < 0f || y < 0f || x > Screen.width - 50f || y > Screen.height - 50f)
            {
                x = (Screen.width - Width) / 2f;
                y = Screen.height / 4f;
            }
            rect = new Rect(x, y, Width, 10f);
            open = true;
            moved = false;
            closeRequested = false;
            step1Text = Settings.FormatRate(Settings.Rate1);
            step2Text = Settings.FormatRate(Settings.Rate2);
            step3Text = Settings.FormatRate(Settings.Rate3);
            lookText = Settings.FormatRate(Settings.LookAheadSeconds);
            afterText = Settings.FormatRate(Settings.AutoEndSeconds);
            stepNote = "";
            Log.Info("window: open");
        }

        // reason: "x" (corner button), "button" (right click on the launcher button), "scene" (scene end).
        internal void Close(string reason)
        {
            if (!open)
            {
                return;
            }
            open = false;
            closeRequested = false;
            Unlock();
            if (moved)
            {
                Settings.WindowX = rect.x;
                Settings.WindowY = rect.y;
                Settings.Save("window moved");
                moved = false;
            }
            Log.Info("window: closed reason=" + reason);
        }

        internal void Draw()
        {
            if (!open)
            {
                Unlock();
                return;
            }

            GUISkin oldSkin = GUI.skin;
            GUI.skin = HighLogic.Skin;
            EnsureStyles();
            Rect before = rect;
            rect = GUILayout.Window(WindowId, rect, DrawContents, Title, GUILayout.Width(Width));
            GUI.skin = oldSkin;
            if (rect.x != before.x || rect.y != before.y)
            {
                moved = true;
            }

            // The "x" is handled here, after the window function, so the controls stay the same within a frame.
            if (closeRequested)
            {
                Close("x");
                return;
            }

            // Clicks on the window must not reach the game (parts, map objects).
            Vector2 mouse = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            if (rect.Contains(mouse))
            {
                Lock();
            }
            else
            {
                Unlock();
            }
        }

        internal void Destroy()
        {
            Close("scene");
            Unlock();
        }

        // Styles are made inside OnGUI (GUI.skin is only valid there), from KSP's skin, once per window object.
        private void EnsureStyles()
        {
            if (hintStyle == null)
            {
                hintStyle = new GUIStyle(GUI.skin.label);
                hintStyle.wordWrap = true;
                hintStyle.normal.textColor = new Color(0.72f, 0.72f, 0.72f, 1f);
            }
            if (noteStyle == null)
            {
                noteStyle = new GUIStyle(GUI.skin.label);
                noteStyle.wordWrap = true;
                noteStyle.fontStyle = FontStyle.Bold;
            }
            if (warnStyle == null)
            {
                warnStyle = new GUIStyle(GUI.skin.label);
                warnStyle.wordWrap = true;
                warnStyle.fontStyle = FontStyle.Bold;
                warnStyle.normal.textColor = NotSavedColor;
            }
            if (closeStyle == null)
            {
                closeStyle = new GUIStyle(GUI.skin.button);
                closeStyle.padding = new RectOffset(0, 0, 0, 0);
                closeStyle.alignment = TextAnchor.MiddleCenter;
            }
            if (selectedStyle == null)
            {
                selectedStyle = new GUIStyle(GUI.skin.button);
                selectedStyle.imagePosition = ImagePosition.ImageLeft;
                selectedStyle.fontStyle = FontStyle.Bold;
                selectedStyle.normal.textColor = SelectedText;
                selectedStyle.hover.textColor = SelectedText;
                selectedStyle.active.textColor = SelectedText;
                otherStyle = new GUIStyle(GUI.skin.button);
                otherStyle.imagePosition = ImagePosition.ImageLeft;
                otherStyle.normal.textColor = OtherText;
            }
            if (watchOnStyle == null)
            {
                // Watch buttons (spec S6.3d): like the mode buttons, smaller text so five fit across the window.
                watchOnStyle = new GUIStyle(selectedStyle);
                watchOnStyle.fontSize = 11;
                watchOnStyle.padding = new RectOffset(2, 2, 3, 3);
                watchOffStyle = new GUIStyle(otherStyle);
                watchOffStyle.fontSize = 11;
                watchOffStyle.padding = new RectOffset(2, 2, 3, 3);
            }
            if (badges == null)
            {
                badges = new Texture2D[BadgeNames.Length];
                for (int i = 0; i < BadgeNames.Length; i++)
                {
                    string path;
                    badges[i] = LauncherButton.LoadPng(BadgeNames[i], out path);
                    if (badges[i] == null)
                    {
                        Log.Info("window: badge " + BadgeNames[i] + ".png missing or unreadable at " + path + ", using text only");
                    }
                }
            }
            if (lineTexture == null)
            {
                lineTexture = new Texture2D(1, 1, TextureFormat.ARGB32, false);
                lineTexture.SetPixel(0, 0, new Color(0.6f, 0.6f, 0.6f, 0.45f));
                lineTexture.Apply();
            }
        }

        private void DrawContents(int id)
        {
            try
            {
                // Small close button in the title bar, top-right corner.
                if (GUI.Button(new Rect(rect.width - 25f, 3f, 20f, 18f), "x", closeStyle))
                {
                    closeRequested = true;
                }

                GUILayout.BeginVertical();

                // a) Status line.
                // A short note (for example after a click on the last Watch button that is on) replaces it for a few seconds.
                bool noteShown = statusNote.Length > 0 && Time.realtimeSinceStartup < statusNoteUntil;
                GUILayout.Label(noteShown ? statusNote : (describeStatus == null ? "" : describeStatus()));

                Separator();

                // b) On or off; the same as a left click on the toolbar button.
                bool enabled = GUILayout.Toggle(Settings.Enabled, ToggleLabel);
                if (enabled != Settings.Enabled)
                {
                    Settings.Enabled = enabled;
                    Settings.Save("enabled from window");
                    if (onSwitchChanged != null)
                    {
                        onSwitchChanged("enabled");
                    }
                }

                // c) Trigger mode: two buttons, the selected one highlighted. A click sets that mode and turns the mod on.
                // "At impact" comes first: it is the mode of a new install (owner, 12 Dec 2026). CHANGED 0.3.4.1 (owner, 18 Dec
                // 2026): the contact mode is called "At impact" wherever a player reads it; the settings file and the log keep
                // "contact".
                GUILayout.BeginHorizontal();
                GUILayout.Label("Trigger:", GUILayout.Width(58f));
                ModeButton(false, " At impact", 1);
                ModeButton(true, " Before impact", 0);
                GUILayout.EndHorizontal();

                // d) What may start slow motion (spec S2.7): label on its own line, five buttons below; at least one stays on.
                GUILayout.Label("Watch:");
                GUILayout.BeginHorizontal();
                WatchButton(0, "Ground");
                WatchButton(1, "Water");
                WatchButton(2, "Craft");
                WatchButton(3, "Kerbals");
                WatchButton(4, "Part loss");
                GUILayout.EndHorizontal();

                // e) Impact report in KSP's message list (spec S6.5).
                bool reportOn = GUILayout.Toggle(Settings.ReportMessages, ReportLabel);
                if (reportOn != Settings.ReportMessages)
                {
                    Settings.ReportMessages = reportOn;
                    Settings.Save("report from window");
                    if (onSwitchChanged != null)
                    {
                        onSwitchChanged("report");
                    }
                }

                // e1b) NEW 0.3.8.1 (owner, 23 Dec 2026): detailed lines in KSP.log, off by default (key diagnostics).
                bool diagOn = GUILayout.Toggle(Settings.DiagnosticsOn, DiagLabel);
                if (diagOn != Settings.DiagnosticsOn)
                {
                    Settings.DiagnosticsOn = diagOn;
                    Settings.Save("diagnostics from window");
                    if (onSwitchChanged != null)
                    {
                        onSwitchChanged("diagnostics");
                    }
                }

                // e2) NEW 0.3.1.1 (spec S4.7): the mod ends its own slow motion after the time set below without danger.
                bool autoOn = GUILayout.Toggle(Settings.AutoEnd, AutoEndLabel);
                if (autoOn != Settings.AutoEnd)
                {
                    Settings.AutoEnd = autoOn;
                    Settings.Save("auto-end from window");
                    if (onSwitchChanged != null)
                    {
                        onSwitchChanged("autoend");
                    }
                }

                // e3) CHANGED 0.3.5.1 (spec S4.10, owner 19 Dec 2026): the push limit is a player setting, saved (key pushLimit).
                bool pushOn = GUILayout.Toggle(Settings.PushLimitOn, PushLabel);
                if (pushOn != Settings.PushLimitOn)
                {
                    Settings.PushLimitOn = pushOn;
                    Settings.Save("push from window");
                    if (onSwitchChanged != null)
                    {
                        onSwitchChanged("push");
                    }
                }

                // NEW 0.3.6.1 (spec S6.3e3): a short red-orange line under the checkbox while it is off. Decided in the Layout pass only,
                // so a click in this frame changes the controls from the next frame on (IMGUI needs the same controls in every pass).
                if (Event.current.type == EventType.Layout)
                {
                    pushNoteShown = !Settings.PushLimitOn;
                }
                if (pushNoteShown)
                {
                    GUILayout.Label(PushOffNote, warnStyle);
                }
                // The test checkboxes of 0.3.5.1 (own-pieces guard, gentle ramp) are gone in 0.3.6.1 (spec S6.3e4): the guard was
                // removed and the gentle ramp is the only ramp.

                Separator();

                // f) Slow-motion steps, NEW 0.3.1.1 with the look-ahead and the auto-end time (game seconds).
                GUILayout.Label("Slow-motion steps");
                step1Text = StepRow("Step 1", step1Text, "x");
                step2Text = StepRow("Step 2", step2Text, "x");
                step3Text = StepRow("Step 3 (impact)", step3Text, "x");
                lookText = StepRow("Look-ahead", lookText, "game s");
                afterText = StepRow("Auto-end after", afterText, "game s");
                GUILayout.Space(2f);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Apply"))
                {
                    ApplySteps();
                }
                if (GUILayout.Button("Defaults"))
                {
                    ResetSteps();
                }
                GUILayout.EndHorizontal();
                // Always drawn (empty when there is no note), so the controls are the same in every IMGUI pass of a frame.
                noteStyle.normal.textColor = stepNoteColor;
                GUILayout.Label(stepNote, noteStyle);
                Separator();

                // g) and h) Dimmed lines (owner's wording). Below 0.1x KSP's physics can tear weakly attached parts off at the
                // moment the rate drops (2c2, 11 Dec 2026: also without the mod), so the window says so.
                GUILayout.Label("Keep mouse on window while typing.", hintStyle);
                GUILayout.Label("Min " + Settings.FormatRate(Settings.MinRate) + "x. Below 0.1x, weak joints may snap.", hintStyle);
                GUILayout.Label("Back to 1x ends slow motion.", hintStyle);

                GUILayout.EndVertical();
                GUI.DragWindow();
            }
            catch (Exception e)
            {
                Log.Error("SettingsWindow.DrawContents", e);
            }
        }

        // One trigger-mode button (spec S6.3c): highlighted when selected; a click selects the mode and turns the mod on,
        // also when that mode is already selected.
        private void ModeButton(bool predict, string text, int badge)
        {
            bool selected = Settings.TriggerBeforeImpact == predict;
            Texture2D image = badges != null ? badges[badge] : null;
            GUIContent content = image != null ? new GUIContent(text, image) : new GUIContent(text.Trim());
            if (!GUILayout.Button(content, selected ? selectedStyle : otherStyle, GUILayout.Height(30f)))
            {
                return;
            }
            bool changed = false;
            string why = "";
            if (Settings.TriggerBeforeImpact != predict)
            {
                Settings.TriggerBeforeImpact = predict;
                changed = true;
                why = "mode from window";
            }
            if (!Settings.Enabled)
            {
                Settings.Enabled = true;
                why = changed ? "mode and enabled from window" : "enabled from window";
                changed = true;
            }
            if (!changed)
            {
                return;
            }
            Settings.Save(why);
            if (onSwitchChanged != null)
            {
                onSwitchChanged("mode");
            }
        }

        private static bool WatchValue(int which)
        {
            switch (which)
            {
                case 0: return Settings.WatchGround;
                case 1: return Settings.WatchWater;
                case 2: return Settings.WatchCraft;
                case 3: return Settings.WatchKerbals;
                default: return Settings.WatchPartLoss;
            }
        }

        private static void SetWatch(int which, bool value)
        {
            switch (which)
            {
                case 0: Settings.WatchGround = value; break;
                case 1: Settings.WatchWater = value; break;
                case 2: Settings.WatchCraft = value; break;
                case 3: Settings.WatchKerbals = value; break;
                default: Settings.WatchPartLoss = value; break;
            }
        }

        // One Watch button (spec S6.3d): bold yellow when on, grey when off; a click switches it, except the last one that is
        // on, which stays on with a note in the status line. NEW 0.3.4.1 (owner, 18 Dec 2026): drawn dimmed (DimAlpha) when it
        // cannot start slow motion for the craft you fly now (SlowMoController.WatchApplies); it still works when clicked.
        private void WatchButton(int which, string text)
        {
            bool on = WatchValue(which);
            SlowMoController controller = SlowMoController.Instance;
            bool applies = controller == null || controller.WatchApplies(which);
            Color oldColor = GUI.color;
            if (!applies)
            {
                GUI.color = new Color(oldColor.r, oldColor.g, oldColor.b, oldColor.a * DimAlpha);
            }
            bool clicked = GUILayout.Button(text, on ? watchOnStyle : watchOffStyle, GUILayout.Height(24f), GUILayout.ExpandWidth(true));
            GUI.color = oldColor;
            if (!clicked)
            {
                return;
            }
            if (on)
            {
                SetWatch(which, false);
                if (!Settings.AnyWatch)
                {
                    SetWatch(which, true);
                    statusNote = LastWatchNote;
                    statusNoteUntil = Time.realtimeSinceStartup + NoteSeconds;
                    Log.Info("watch: kept " + text + " on (at least one must stay on)");
                    return;
                }
            }
            else
            {
                SetWatch(which, true);
            }
            Settings.Save("watch from window");
            if (onSwitchChanged != null)
            {
                onSwitchChanged("watch");
            }
        }

        private string StepRow(string label, string text, string unit)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GUILayout.Width(120f));
            string result = GUILayout.TextField(text ?? "", 8, GUILayout.Width(70f));
            GUILayout.Label(unit);
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            return result;
        }

        private void ApplySteps()
        {
            float r1;
            float r2;
            float r3;
            float look;
            float after;
            if (!ParseStep(step1Text, out r1) || !ParseStep(step2Text, out r2) || !ParseStep(step3Text, out r3)
                || !ParseStep(lookText, out look) || !ParseStep(afterText, out after))
            {
                stepNote = "Not saved: every field must be a number such as 0.25.";
                stepNoteColor = NotSavedColor;
                Log.Info("steps: rejected not a number");
                return;
            }
            string why;
            if (!Settings.ValidSteps(r1, r2, r3, out why))
            {
                stepNote = "Not saved: " + why + ".";
                stepNoteColor = NotSavedColor;
                Log.Info("steps: rejected " + why);
                return;
            }
            if (look < Settings.MinLookAhead || look > Settings.MaxLookAhead)
            {
                why = "look-ahead must be " + Settings.FormatRate(Settings.MinLookAhead) + " to " + Settings.FormatRate(Settings.MaxLookAhead) + " s";
                stepNote = "Not saved: " + why + ".";
                stepNoteColor = NotSavedColor;
                Log.Info("steps: rejected " + why);
                return;
            }
            if (after < Settings.MinAutoEndSeconds || after > Settings.MaxAutoEndSeconds)
            {
                why = "auto-end must be " + Settings.FormatRate(Settings.MinAutoEndSeconds) + " to " + Settings.FormatRate(Settings.MaxAutoEndSeconds) + " s";
                stepNote = "Not saved: " + why + ".";
                stepNoteColor = NotSavedColor;
                Log.Info("steps: rejected " + why);
                return;
            }
            Settings.Rate1 = r1;
            Settings.Rate2 = r2;
            Settings.Rate3 = r3;
            Settings.LookAheadSeconds = look;
            Settings.AutoEndSeconds = after;
            step1Text = Settings.FormatRate(r1);
            step2Text = Settings.FormatRate(r2);
            step3Text = Settings.FormatRate(r3);
            lookText = Settings.FormatRate(look);
            afterText = Settings.FormatRate(after);
            stepNote = "Saved. Used from the next slow-motion start.";
            stepNoteColor = SavedColor;
            Log.Info("steps: applied " + Settings.StepsText);
            Settings.Save("steps");
        }

        private void ResetSteps()
        {
            Settings.Rate1 = Settings.DefaultRate1;
            Settings.Rate2 = Settings.DefaultRate2;
            Settings.Rate3 = Settings.DefaultRate3;
            Settings.LookAheadSeconds = Settings.DefaultLookAhead;
            Settings.AutoEndSeconds = Settings.DefaultAutoEndSeconds;
            step1Text = Settings.FormatRate(Settings.Rate1);
            step2Text = Settings.FormatRate(Settings.Rate2);
            step3Text = Settings.FormatRate(Settings.Rate3);
            lookText = Settings.FormatRate(Settings.LookAheadSeconds);
            afterText = Settings.FormatRate(Settings.AutoEndSeconds);
            stepNote = "Defaults restored and saved.";
            stepNoteColor = DefaultsColor;
            Log.Info("steps: reset to defaults");
            Settings.Save("steps defaults");
        }

        // Accepts a comma as the decimal sign too (Finnish keyboards).
        private static bool ParseStep(string text, out float value)
        {
            value = 0f;
            if (string.IsNullOrEmpty(text))
            {
                return false;
            }
            string clean = text.Trim().Replace(',', '.');
            return float.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && !float.IsNaN(value);
        }

        // A thin grey line with some space above and below.
        private static void Separator()
        {
            GUILayout.Space(6f);
            Rect line = GUILayoutUtility.GetRect(1f, 1f, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint && lineTexture != null)
            {
                GUI.DrawTexture(line, lineTexture);
            }
            GUILayout.Space(6f);
        }

        private void Lock()
        {
            if (!locked)
            {
                InputLockManager.SetControlLock(ControlTypes.ALLBUTCAMERAS, LockId);
                locked = true;
            }
        }

        private void Unlock()
        {
            if (locked)
            {
                InputLockManager.RemoveControlLock(LockId);
                locked = false;
            }
        }
    }
}
