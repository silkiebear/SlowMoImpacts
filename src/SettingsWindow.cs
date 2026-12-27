using System;
using System.Globalization;
using UnityEngine;

namespace SlowMoImpacts
{
    /// <summary>What the player has changed in the window; tells the controller how to react.</summary>
    internal enum SettingChange
    {
        /// <summary>The mod was switched on or off, or the trigger mode was changed.</summary>
        OnOrMode,

        /// <summary>A Watch button or the checkbox for the report.</summary>
        WatchOrReport,

        /// <summary>The checkbox for the automatic end.</summary>
        AutoEnd,

        /// <summary>The checkbox for the push limit.</summary>
        PushLimit,

        /// <summary>The checkbox for the diagnostics.</summary>
        Diagnostics
    }

    /// <summary>The five Watch buttons, from left to right.</summary>
    internal enum WatchButton
    {
        /// <summary>Settings.WatchGround.</summary>
        Ground,

        /// <summary>Settings.WatchWater.</summary>
        Water,

        /// <summary>Settings.WatchCraft.</summary>
        Craft,

        /// <summary>Settings.WatchKerbals.</summary>
        Kerbals,

        /// <summary>Settings.WatchPartLoss.</summary>
        PartLoss
    }

    /// <summary>
    /// The settings window. A right click on the toolbar button opens and closes it.
    ///
    /// It uses Unity's IMGUI: there are no lasting button objects; instead <see cref="Draw"/> runs several times per frame and
    /// "draws" every control each time. A first pass (EventType.Layout) works out the positions, the later ones handle the mouse
    /// and paint. All passes of a frame must draw the same controls, or Unity reports an error; that is why a few things below
    /// are decided in the layout pass only, or after the window has been drawn.
    ///
    /// Buttons and checkboxes take effect and are saved at once. The five number fields are only used after a click on "Apply".
    /// </summary>
    internal sealed class SettingsWindow
    {
        /// <summary>Title of the window.</summary>
        private const string Title = "Slow-motion Impacts";

        /// <summary>IMGUI needs a number for each window that no other mod uses. These are the letters "SMI1".</summary>
        private const int WindowId = 0x534D4931;

        /// <summary>Name of the lock that keeps clicks on the window from reaching the game.</summary>
        private const string LockId = "SlowMoImpacts_window";

        /// <summary>Width in pixels. The height follows from the contents.</summary>
        private const float Width = 340f;

        /// <summary>At least this many pixels of the window stay on the screen.</summary>
        private const float VisibleEdge = 50f;

        /// <summary>Opacity of a Watch button that has no effect at the moment.</summary>
        private const float DimAlpha = 0.4f;

        /// <summary>How many real seconds a note replaces the status line.</summary>
        private const float NoteSeconds = 3f;

        /// <summary>Shown while "Limit overlap push" is off: in tests, about 80 parts of resting debris exploded then.</summary>
        private const string PushOffNote = "Off: nearby debris may explode.";

        /// <summary>Shown after a click on the only Watch button that is on.</summary>
        private const string LastWatchNote = "At least one must stay on.";

        /// <summary>
        /// Pictures on the two mode buttons: small copies of the toolbar pictures, so the player learns which badge means what.
        /// "Before impact" first.
        /// </summary>
        private static readonly string[] BadgeNames = { "slowmo-on-predict-24", "slowmo-on-contact-24" };

        /// <summary>Text of a selected button: the yellow of KSP's tooltip titles.</summary>
        private static readonly Color SelectedText = new Color(1f, 0.824f, 0.29f, 1f);

        /// <summary>Text of a button that is not selected.</summary>
        private static readonly Color OtherText = new Color(0.62f, 0.62f, 0.62f, 1f);

        /// <summary>Small explanations at the bottom.</summary>
        private static readonly Color HintColor = new Color(0.72f, 0.72f, 0.72f, 1f);

        /// <summary>Note: saved (green).</summary>
        private static readonly Color SavedColor = new Color(0.45f, 0.9f, 0.45f, 1f);

        /// <summary>Note: defaults restored (yellow-green).</summary>
        private static readonly Color DefaultsColor = new Color(0.78f, 0.9f, 0.3f, 1f);

        /// <summary>Note: not saved; also the warning about the push limit (red-orange).</summary>
        private static readonly Color NotSavedColor = new Color(1f, 0.47f, 0.25f, 1f);

        /// <summary>The loaded pictures; null for one that is missing.</summary>
        private static Texture2D[] badges;

        /// <summary>One grey pixel, stretched to a separating line.</summary>
        private static Texture2D lineTexture;

        /// <summary>Gives the text of the first line.</summary>
        private readonly Func<string> statusText;

        /// <summary>Told about every change, after it has been saved.</summary>
        private readonly Action<SettingChange> onChanged;

        /// <summary>Position and size in pixels, from the upper left corner of the screen.</summary>
        private Rect rect;

        /// <summary>The player has moved the window since it was opened.</summary>
        private bool moved;

        /// <summary>The "x" was clicked in this pass.</summary>
        private bool closeClicked;

        /// <summary>Clicks are kept from the game at the moment.</summary>
        private bool locked;

        // ----- Texts in the number fields; they may be half typed -----

        /// <summary>Field "Step 1".</summary>
        private string step1Text = "";

        /// <summary>Field "Step 2".</summary>
        private string step2Text = "";

        /// <summary>Field "Step 3 (impact)".</summary>
        private string step3Text = "";

        /// <summary>Field "Look-ahead".</summary>
        private string lookText = "";

        /// <summary>Field "Auto-end after".</summary>
        private string afterText = "";

        /// <summary>The note under "Apply" and "Defaults".</summary>
        private string fieldNote = "";

        /// <summary>Its colour.</summary>
        private Color fieldNoteColor = SavedColor;

        /// <summary>A note that replaces the status line for a moment.</summary>
        private string statusNote = "";

        /// <summary>Real time until which it does.</summary>
        private float statusNoteUntil = -1f;

        /// <summary>The warning about the push limit is drawn in this frame.</summary>
        private bool pushNoteShown;

        // ----- Styles, made from KSP's own look when the window is first drawn -----

        /// <summary>The explanations at the bottom.</summary>
        private GUIStyle hintStyle;

        /// <summary>The note under "Apply".</summary>
        private GUIStyle noteStyle;

        /// <summary>The warning about the push limit.</summary>
        private GUIStyle warnStyle;

        /// <summary>The "x" in the corner.</summary>
        private GUIStyle closeStyle;

        /// <summary>The mode button that is selected.</summary>
        private GUIStyle selectedStyle;

        /// <summary>The other mode button.</summary>
        private GUIStyle otherStyle;

        /// <summary>A Watch button that is on.</summary>
        private GUIStyle watchOnStyle;

        /// <summary>A Watch button that is off.</summary>
        private GUIStyle watchOffStyle;

        /// <summary>Makes the window, closed.</summary>
        /// <param name="statusText">Gives the text of the first line.</param>
        /// <param name="onChanged">Called after a setting has been changed and saved.</param>
        internal SettingsWindow(Func<string> statusText, Action<SettingChange> onChanged)
        {
            this.statusText = statusText;
            this.onChanged = onChanged;
        }

        /// <summary>The window is on the screen.</summary>
        internal bool IsOpen { get; private set; }

        /// <summary>Opens the window when it is closed, and the other way round.</summary>
        internal void Toggle()
        {
            if (IsOpen)
            {
                Close("button");
            }
            else
            {
                Open();
            }
        }

        /// <summary>Opens the window where it was last, or in the middle the first time.</summary>
        private void Open()
        {
            float x = Settings.WindowX;
            float y = Settings.WindowY;
            if (x == -1f && y == -1f)
            {
                x = (Screen.width - Width) / 2f;
                y = Screen.height / 4f;
            }
            // Bring it back when it was dragged over the edge, or when the screen is smaller now.
            x = Mathf.Clamp(x, 0f, Mathf.Max(0f, Screen.width - VisibleEdge));
            y = Mathf.Clamp(y, 0f, Mathf.Max(0f, Screen.height - VisibleEdge));
            rect = new Rect(x, y, Width, 10f); // IMGUI makes it as high as needed
            IsOpen = true;
            moved = false;
            closeClicked = false;
            ShowSettingsInFields();
            fieldNote = "";
            Log.Info("window: open");
        }

        /// <summary>Closes the window and saves its position when it was moved.</summary>
        /// <param name="reason">"x" (the corner), "button" (the toolbar button) or "scene" (the scene ends).</param>
        private void Close(string reason)
        {
            if (!IsOpen)
            {
                return;
            }
            IsOpen = false;
            closeClicked = false;
            LockGame(false);
            if (moved)
            {
                Settings.WindowX = rect.x;
                Settings.WindowY = rect.y;
                Settings.Save("window moved");
                moved = false;
            }
            Log.Info("window: closed reason=" + reason);
        }

        /// <summary>The scene ends.</summary>
        internal void Destroy()
        {
            Close("scene");
        }

        /// <summary>Draws the window when it is open. Must be called from OnGUI.</summary>
        internal void Draw()
        {
            if (!IsOpen)
            {
                return;
            }
            GUISkin oldSkin = GUI.skin;
            GUI.skin = HighLogic.Skin;
            MakeStyles();
            Rect before = rect;
            rect = GUILayout.Window(WindowId, rect, DrawContents, Title, GUILayout.Width(Width));
            GUI.skin = oldSkin;
            moved |= rect.x != before.x || rect.y != before.y;

            if (closeClicked)
            {
                Close("x");
                return;
            }
            // Clicks on the window must not reach the game. (The mouse is counted from the bottom of the screen, windows from the
            // top.)
            LockGame(rect.Contains(new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y)));
        }

        /// <summary>
        /// Keeps mouse clicks and keys from the game while the mouse is over the window; the camera still works.
        /// </summary>
        private void LockGame(bool on)
        {
            if (on == locked)
            {
                return;
            }
            locked = on;
            if (on)
            {
                InputLockManager.SetControlLock(ControlTypes.ALLBUTCAMERAS, LockId);
            }
            else
            {
                InputLockManager.RemoveControlLock(LockId);
            }
        }

        // =====================================================================================================================
        // Contents
        // =====================================================================================================================

        /// <summary>Everything inside the window, from top to bottom. Called by GUILayout.Window.</summary>
        private void DrawContents(int id)
        {
            try
            {
                if (GUI.Button(new Rect(rect.width - 25f, 3f, 20f, 18f), "x", closeStyle))
                {
                    closeClicked = true; // closed by Draw, after the window has been drawn
                }
                GUILayout.BeginVertical();

                bool noteShown = statusNote.Length > 0 && Time.realtimeSinceStartup < statusNoteUntil;
                GUILayout.Label(noteShown ? statusNote : statusText());
                Separator();

                Checkbox(ref Settings.Enabled, " Slow-motion Impacts ON", "enabled from window", SettingChange.OnOrMode);

                GUILayout.BeginHorizontal();
                GUILayout.Label("Trigger:", GUILayout.Width(58f));
                ModeButton(false, " At impact", 1);
                ModeButton(true, " Before impact", 0);
                GUILayout.EndHorizontal();

                GUILayout.Label("Watch:");
                GUILayout.BeginHorizontal();
                DrawWatchButton(WatchButton.Ground, "Ground", ref Settings.WatchGround);
                DrawWatchButton(WatchButton.Water, "Water", ref Settings.WatchWater);
                DrawWatchButton(WatchButton.Craft, "Craft", ref Settings.WatchCraft);
                DrawWatchButton(WatchButton.Kerbals, "Kerbals", ref Settings.WatchKerbals);
                DrawWatchButton(WatchButton.PartLoss, "Part loss", ref Settings.WatchPartLoss);
                GUILayout.EndHorizontal();

                Checkbox(ref Settings.ReportMessages, " Impact report in messages", "report from window", SettingChange.WatchOrReport);
                Checkbox(ref Settings.DiagnosticsOn, " Diagnostics in log", "diagnostics from window", SettingChange.Diagnostics);
                Checkbox(ref Settings.AutoEnd, " End slow motion by itself", "auto-end from window", SettingChange.AutoEnd);
                Checkbox(ref Settings.PushLimitOn, " Limit overlap push", "push from window", SettingChange.PushLimit);
                if (Event.current.type == EventType.Layout)
                {
                    pushNoteShown = !Settings.PushLimitOn; // so a click changes the controls from the next frame on
                }
                if (pushNoteShown)
                {
                    GUILayout.Label(PushOffNote, warnStyle);
                }
                Separator();

                GUILayout.Label("Slow-motion steps");
                step1Text = FieldRow("Step 1", step1Text, "x");
                step2Text = FieldRow("Step 2", step2Text, "x");
                step3Text = FieldRow("Step 3 (impact)", step3Text, "x");
                lookText = FieldRow("Look-ahead", lookText, "game s");
                afterText = FieldRow("Auto-end after", afterText, "game s");
                GUILayout.Space(2f);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Apply"))
                {
                    ApplyFields();
                }
                if (GUILayout.Button("Defaults"))
                {
                    RestoreDefaults();
                }
                GUILayout.EndHorizontal();
                noteStyle.normal.textColor = fieldNoteColor;
                GUILayout.Label(fieldNote, noteStyle); // drawn even when empty, so every pass has the same controls
                Separator();

                GUILayout.Label("Keep mouse on window while typing.", hintStyle);
                GUILayout.Label("Min " + Fmt.Short(Settings.MinRate) + "x. Below 0.1x, weak joints may snap.", hintStyle);
                GUILayout.Label("Back to 1x ends slow motion.", hintStyle);

                GUILayout.EndVertical();
                GUI.DragWindow(); // the whole window can be dragged, wherever there is no control
            }
            catch (Exception e)
            {
                Log.Error("SettingsWindow.DrawContents", e);
            }
        }

        /// <summary>A checkbox that belongs to one setting.</summary>
        /// <param name="setting">The setting.</param>
        /// <param name="label">Text next to the box. The space in front keeps it off the box.</param>
        /// <param name="why">Reason for saving, for the log.</param>
        /// <param name="change">What to tell the controller.</param>
        private void Checkbox(ref bool setting, string label, string why, SettingChange change)
        {
            bool ticked = GUILayout.Toggle(setting, label);
            if (ticked != setting)
            {
                setting = ticked;
                Settings.Save(why);
                onChanged(change);
            }
        }

        /// <summary>
        /// One of the two buttons for the trigger mode. A click selects the mode and also switches the mod on: whoever picks a
        /// mode wants it to work.
        /// </summary>
        /// <param name="predict">The value of Settings.TriggerBeforeImpact it stands for.</param>
        /// <param name="text">Its text.</param>
        /// <param name="badge">Its picture, a place in <see cref="BadgeNames"/>.</param>
        private void ModeButton(bool predict, string text, int badge)
        {
            bool selected = Settings.TriggerBeforeImpact == predict;
            GUIContent content = badges[badge] != null ? new GUIContent(text, badges[badge]) : new GUIContent(text.Trim());
            if (!GUILayout.Button(content, selected ? selectedStyle : otherStyle, GUILayout.Height(30f)) || (selected && Settings.Enabled))
            {
                return;
            }
            string why = selected ? "enabled from window" : (Settings.Enabled ? "mode from window" : "mode and enabled from window");
            Settings.TriggerBeforeImpact = predict;
            Settings.Enabled = true;
            Settings.Save(why);
            onChanged(SettingChange.OnOrMode);
        }

        /// <summary>
        /// One Watch button. The last one that is on cannot be switched off, since the mod would then do nothing at all.
        /// </summary>
        /// <param name="which">Which of the five it is.</param>
        /// <param name="text">Its text.</param>
        /// <param name="setting">Its setting.</param>
        private void DrawWatchButton(WatchButton which, string text, ref bool setting)
        {
            SlowMoController controller = SlowMoController.Instance;
            Color oldColor = GUI.color;
            if (controller != null && !controller.WatchApplies(which))
            {
                GUI.color = new Color(oldColor.r, oldColor.g, oldColor.b, oldColor.a * DimAlpha);
            }
            bool clicked = GUILayout.Button(text, setting ? watchOnStyle : watchOffStyle, GUILayout.Height(24f), GUILayout.ExpandWidth(true));
            GUI.color = oldColor;
            if (!clicked)
            {
                return;
            }
            setting = !setting;
            if (!Settings.AnyWatch)
            {
                setting = true;
                statusNote = LastWatchNote;
                statusNoteUntil = Time.realtimeSinceStartup + NoteSeconds;
                Log.Info("watch: kept " + text + " on (at least one must stay on)");
                return;
            }
            Settings.Save("watch from window");
            onChanged(SettingChange.WatchOrReport);
        }

        /// <summary>A line with a label, a text field and a unit. Returns the text as it is now.</summary>
        private static string FieldRow(string label, string text, string unit)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label, GUILayout.Width(120f));
            string result = GUILayout.TextField(text, 8, GUILayout.Width(70f));
            GUILayout.Label(unit);
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            return result;
        }

        /// <summary>A thin grey line with some space around it.</summary>
        private static void Separator()
        {
            GUILayout.Space(6f);
            Rect line = GUILayoutUtility.GetRect(1f, 1f, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                GUI.DrawTexture(line, lineTexture);
            }
            GUILayout.Space(6f);
        }

        // =====================================================================================================================
        // The number fields
        // =====================================================================================================================

        /// <summary>Writes the current settings into the fields.</summary>
        private void ShowSettingsInFields()
        {
            step1Text = Fmt.Short(Settings.Rate1);
            step2Text = Fmt.Short(Settings.Rate2);
            step3Text = Fmt.Short(Settings.Rate3);
            lookText = Fmt.Short(Settings.LookAheadSeconds);
            afterText = Fmt.Short(Settings.AutoEndSeconds);
        }

        /// <summary>"Apply": checks all five fields and saves them, or says what is wrong and saves none.</summary>
        private void ApplyFields()
        {
            float r1;
            float r2;
            float r3;
            float look;
            float after;
            if (!ParseNumber(step1Text, out r1) || !ParseNumber(step2Text, out r2) || !ParseNumber(step3Text, out r3)
                || !ParseNumber(lookText, out look) || !ParseNumber(afterText, out after))
            {
                Refuse("every field must be a number such as 0.25", "not a number");
                return;
            }
            string why = Settings.WhyStepsAreBad(r1, r2, r3);
            if (why.Length == 0)
            {
                why = WhyOutside("look-ahead", look, Settings.MinLookAhead, Settings.MaxLookAhead);
            }
            if (why.Length == 0)
            {
                why = WhyOutside("auto-end", after, Settings.MinAutoEndSeconds, Settings.MaxAutoEndSeconds);
            }
            if (why.Length > 0)
            {
                Refuse(why, why);
                return;
            }
            Settings.Rate1 = r1;
            Settings.Rate2 = r2;
            Settings.Rate3 = r3;
            Settings.LookAheadSeconds = look;
            Settings.AutoEndSeconds = after;
            ShowSettingsInFields();
            Note("Saved. Used from the next slow-motion start.", SavedColor);
            Log.Info("steps: applied " + Settings.StepsText);
            Settings.Save("steps");
        }

        /// <summary>"Defaults": restores and saves the defaults of all five fields.</summary>
        private void RestoreDefaults()
        {
            Settings.Rate1 = Settings.DefaultRate1;
            Settings.Rate2 = Settings.DefaultRate2;
            Settings.Rate3 = Settings.DefaultRate3;
            Settings.LookAheadSeconds = Settings.DefaultLookAhead;
            Settings.AutoEndSeconds = Settings.DefaultAutoEndSeconds;
            ShowSettingsInFields();
            Note("Defaults restored and saved.", DefaultsColor);
            Log.Info("steps: reset to defaults");
            Settings.Save("steps defaults");
        }

        /// <summary>Says that nothing was saved.</summary>
        /// <param name="why">The reason, for the player.</param>
        /// <param name="logText">The reason, for the log.</param>
        private void Refuse(string why, string logText)
        {
            Note("Not saved: " + why + ".", NotSavedColor);
            Log.Info("steps: rejected " + logText);
        }

        /// <summary>Shows a note under the buttons.</summary>
        private void Note(string text, Color color)
        {
            fieldNote = text;
            fieldNoteColor = color;
        }

        /// <summary>"" when the value lies between min and max, otherwise the reason for a refusal.</summary>
        private static string WhyOutside(string name, float value, float min, float max)
        {
            return value >= min && value <= max ? "" : name + " must be " + Fmt.Short(min) + " to " + Fmt.Short(max) + " s";
        }

        /// <summary>
        /// Reads a number, with a point or a comma as the decimal sign. It is rounded to the three decimals the settings file
        /// keeps, so the values are the same after a restart.
        /// </summary>
        private static bool ParseNumber(string text, out float value)
        {
            bool ok = float.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                && !float.IsNaN(value) && !float.IsInfinity(value);
            value = ok ? (float)Math.Round(value, 3) : 0f;
            return ok;
        }

        // =====================================================================================================================
        // Look
        // =====================================================================================================================

        /// <summary>
        /// Makes the styles and loads the pictures, the first time only. KSP's skin can be read only while OnGUI runs.
        /// </summary>
        private void MakeStyles()
        {
            if (hintStyle != null)
            {
                return;
            }
            noteStyle = new GUIStyle(GUI.skin.label);
            noteStyle.wordWrap = true;
            noteStyle.fontStyle = FontStyle.Bold;

            warnStyle = new GUIStyle(noteStyle);
            warnStyle.normal.textColor = NotSavedColor;

            closeStyle = new GUIStyle(GUI.skin.button);
            closeStyle.padding = new RectOffset(0, 0, 0, 0);
            closeStyle.alignment = TextAnchor.MiddleCenter;

            selectedStyle = new GUIStyle(GUI.skin.button);
            selectedStyle.imagePosition = ImagePosition.ImageLeft;
            selectedStyle.fontStyle = FontStyle.Bold;
            selectedStyle.normal.textColor = SelectedText;
            selectedStyle.hover.textColor = SelectedText;
            selectedStyle.active.textColor = SelectedText;

            otherStyle = new GUIStyle(GUI.skin.button);
            otherStyle.imagePosition = ImagePosition.ImageLeft;
            otherStyle.normal.textColor = OtherText;

            // The Watch buttons have smaller text, so five fit next to each other.
            watchOnStyle = new GUIStyle(selectedStyle);
            watchOnStyle.fontSize = 11;
            watchOnStyle.padding = new RectOffset(2, 2, 3, 3);
            watchOffStyle = new GUIStyle(otherStyle);
            watchOffStyle.fontSize = 11;
            watchOffStyle.padding = new RectOffset(2, 2, 3, 3);

            if (badges == null)
            {
                badges = new Texture2D[BadgeNames.Length];
                for (int i = 0; i < badges.Length; i++)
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

            // Last: this one tells that all are there.
            hintStyle = new GUIStyle(GUI.skin.label);
            hintStyle.wordWrap = true;
            hintStyle.normal.textColor = HintColor;
        }
    }
}
