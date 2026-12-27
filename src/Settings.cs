using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace SlowMoImpacts
{
    /// <summary>
    /// The player's settings, and the file they are kept in: GameData/SlowMoImpacts/PluginData/settings.cfg. They apply to every
    /// save game. KSP does not load PluginData folders as game data, so changing the file does not disturb KSP's or
    /// ModuleManager's caches. The file is created at the first change. A setting without a control in the settings window has a
    /// comment line above it in the file (see <see cref="FileNotes"/>).
    ///
    /// The value each field is given here is its default, for a new install and for a key that is missing or bad. To add a
    /// setting: add a field, a line in Read and a line in Save,
    /// and a line in FileNotes when the window has no control for it.
    /// </summary>
    internal static class Settings
    {
        /// <summary>Name of the node in the file that holds the keys.</summary>
        private const string NodeName = "SLOWMO_IMPACTS";

        /// <summary>
        /// The keys that the settings window has no control for, each with the comment written above it in the file.
        /// </summary>
        private static readonly string[,] FileNotes =
        {
            { "welcomeShown", "True: the message of the first flight has been shown. False shows it once more." },
            { "minNormalSpeed", "Lowest speed (m/s, 0.5 to 100) at which a normal part can start slow motion." },
            { "minDeployableSpeed", "The same for solar panels, radiators and antennas (m/s, 0.2 to 100)." },
            { "armDelaySeconds", "Real seconds without slow motion after loading or switching craft (0 to 30)." },
            { "rearmContactSeconds", "At impact: real seconds after a slow motion before the next one (0 to 30)." },
            { "rearmPredictSeconds", "Before impact: the same (0 to 30)." },
            { "contactBand", "Before impact: parts this close (m, 0 to 20) to the craft's front count as hitting first." },
            { "rampGuard", "True: no break-ups from KSP's collision damage while slow motion starts before a predicted hit." },
            { "jointScale", "True: joints are strengthened while the physics steps are shorter." },
            { "hullDamage", "True: full damage in slow motion for parts with more than one collider, such as engines." },
            { "windowX", "Position of the settings window in pixels; -1 in both centres it." },
            { "windowY", "See windowX." }
        };

        // ----- Main switches -----

        /// <summary>The mod is on. On by default, so a player who never finds the toolbar button still sees it work.</summary>
        internal static bool Enabled = true;

        /// <summary>
        /// The trigger mode. True: "Before impact", slow motion starts when a hit is predicted. False: "At impact", it starts
        /// when something is hit. (The log and some names call the second one "contact".)
        /// </summary>
        internal static bool TriggerBeforeImpact = false;

        /// <summary>The one-time message of the first flight has been shown.</summary>
        internal static bool WelcomeShown = false;

        // ----- What may start slow motion (the "Watch" buttons). The window makes sure at least one stays on. -----

        /// <summary>Terrain, runway and buildings.</summary>
        internal static bool WatchGround = true;

        /// <summary>The sea.</summary>
        internal static bool WatchWater = true;

        /// <summary>Other craft.</summary>
        internal static bool WatchCraft = false;

        /// <summary>Kerbals on EVA; also decides whether anything is watched while the player flies one.</summary>
        internal static bool WatchKerbals = false;

        /// <summary>Losing a part of your own craft.</summary>
        internal static bool WatchPartLoss = false;

        // ----- Game speeds during slow motion, as shares of normal speed. Each is slower than the one before. -----

        /// <summary>Default of step 1.</summary>
        internal const float DefaultRate1 = 0.5f;

        /// <summary>Default of step 2.</summary>
        internal const float DefaultRate2 = 0.25f;

        /// <summary>Default of step 3.</summary>
        internal const float DefaultRate3 = 0.1f;

        /// <summary>
        /// The lowest speed a step may have. At 0.01x craft broke up at the start and controls had no visible effect.
        /// </summary>
        internal const float MinRate = 0.05f;

        /// <summary>Step 1, reached with the warp keys.</summary>
        internal static float Rate1 = DefaultRate1;

        /// <summary>Step 2, reached with the warp keys.</summary>
        internal static float Rate2 = DefaultRate2;

        /// <summary>Step 3: the speed an impact goes to.</summary>
        internal static float Rate3 = DefaultRate3;

        // ----- Times. "Game seconds" pass slower in slow motion; "real seconds" are those on your clock. -----

        /// <summary>Default of <see cref="LookAheadSeconds"/>.</summary>
        internal const float DefaultLookAhead = 2f;

        /// <summary>Lowest allowed <see cref="LookAheadSeconds"/>.</summary>
        internal const float MinLookAhead = 0.2f;

        /// <summary>Highest allowed <see cref="LookAheadSeconds"/>.</summary>
        internal const float MaxLookAhead = 10f;

        /// <summary>How far ahead the prediction looks, in game seconds.</summary>
        internal static float LookAheadSeconds = DefaultLookAhead;

        /// <summary>Default of <see cref="AutoEndSeconds"/>.</summary>
        internal const float DefaultAutoEndSeconds = 1f;

        /// <summary>Lowest allowed <see cref="AutoEndSeconds"/>.</summary>
        internal const float MinAutoEndSeconds = 0.2f;

        /// <summary>Highest allowed <see cref="AutoEndSeconds"/>.</summary>
        internal const float MaxAutoEndSeconds = 30f;

        /// <summary>The mod ends its slow motion itself when the danger is over.</summary>
        internal static bool AutoEnd = true;

        /// <summary>For how many game seconds there must have been no danger before that.</summary>
        internal static float AutoEndSeconds = DefaultAutoEndSeconds;

        /// <summary>
        /// Real seconds without triggers after a scene start or a switch to another craft, while the craft settles.
        /// </summary>
        internal static float ArmDelaySeconds = 3f;

        /// <summary>Real seconds without danger before a new crash can trigger, in the mode "At impact".</summary>
        internal static float RearmContactSeconds = 3f;

        /// <summary>The same in the mode "Before impact".</summary>
        internal static float RearmPredictSeconds = 1f;

        // ----- Speeds and distances -----

        /// <summary>
        /// The lowest speed in m/s at which a normal part can trigger, however fragile it is. The threshold itself is worked out
        /// per part (see <see cref="Thresholds"/>).
        /// </summary>
        internal static float MinNormalSpeed = 5f;

        /// <summary>The same for solar panels, radiators and antennas, which snap off at 2 m/s in stock KSP.</summary>
        internal static float MinDeployableSpeed = 1f;

        /// <summary>
        /// Parts within this many metres of the craft's furthest point count as "can touch first" (see
        /// <see cref="CraftShape"/>).
        /// </summary>
        internal static float ContactBand = 1f;

        // ----- Extras -----

        /// <summary>Post an impact report to KSP's message list after each crash.</summary>
        internal static bool ReportMessages = true;

        /// <summary>See <see cref="RampGuard"/>. Settings file only.</summary>
        internal static bool RampGuardOn = true;

        /// <summary>See <see cref="PushLimit"/>.</summary>
        internal static bool PushLimitOn = true;

        /// <summary>See <see cref="JointScale"/>. Settings file only.</summary>
        internal static bool JointScaleOn = true;

        /// <summary>See <see cref="SecondaryHit"/>. Settings file only.</summary>
        internal static bool HullDamageOn = true;

        /// <summary>See <see cref="Diag"/>.</summary>
        internal static bool DiagnosticsOn = false;

        /// <summary>Position of the settings window in pixels; -1 in both means "not moved yet, centre it".</summary>
        internal static float WindowX = -1f;

        /// <summary>See <see cref="WindowX"/>.</summary>
        internal static float WindowY = -1f;

        /// <summary>The mod's folder in GameData.</summary>
        internal static string ModFolder
        {
            get { return Path.Combine(KSPUtil.ApplicationRootPath, "GameData", "SlowMoImpacts"); }
        }

        /// <summary>The settings file.</summary>
        private static string FilePath
        {
            get { return Path.Combine(ModFolder, "PluginData", "settings.cfg"); }
        }

        /// <summary>At least one Watch button is on.</summary>
        internal static bool AnyWatch
        {
            get { return WatchGround || WatchWater || WatchCraft || WatchKerbals || WatchPartLoss; }
        }

        // ----- Texts for the log -----

        /// <summary>The trigger mode: "predict" or "contact".</summary>
        internal static string ModeText
        {
            get { return TriggerBeforeImpact ? "predict" : "contact"; }
        }

        /// <summary>The Watch buttons that are on, for example "ground,water".</summary>
        internal static string WatchText
        {
            get
            {
                string text = (WatchGround ? ",ground" : "") + (WatchWater ? ",water" : "") + (WatchCraft ? ",craft" : "")
                    + (WatchKerbals ? ",kerbals" : "") + (WatchPartLoss ? ",partloss" : "");
                return text.Length > 0 ? text.Substring(1) : "none";
            }
        }

        /// <summary>The three speeds: "0.5;0.25;0.1".</summary>
        internal static string StepsText
        {
            get { return StepsToText(Rate1, Rate2, Rate3); }
        }

        /// <summary>The times that can be set in the window.</summary>
        internal static string TimingText
        {
            get { return "lookAhead=" + Fmt.Short(LookAheadSeconds) + " autoEnd=" + AutoEnd + " after=" + Fmt.Short(AutoEndSeconds); }
        }

        /// <summary>The protections against break-ups, and the diagnostics.</summary>
        private static string GuardText
        {
            get { return "rampGuard=" + RampGuardOn + " pushLimit=" + PushLimitOn + " jointScale=" + JointScaleOn + " diagnostics=" + DiagnosticsOn + " hullDamage=" + HullDamageOn; }
        }

        /// <summary>Three speeds as one text, separated by semicolons.</summary>
        private static string StepsToText(float r1, float r2, float r3)
        {
            return Fmt.Short(r1) + ";" + Fmt.Short(r2) + ";" + Fmt.Short(r3);
        }

        // ----- File -----

        /// <summary>
        /// Reads the settings file. Called once, at game start, while every field still holds its default: a missing file, a
        /// missing key or a bad value therefore leaves the default in place.
        /// </summary>
        internal static void Load()
        {
            string source = "default";
            try
            {
                if (File.Exists(FilePath))
                {
                    ConfigNode root = ConfigNode.Load(FilePath);
                    ConfigNode node = root != null ? root.GetNode(NodeName) : null;
                    if (node != null)
                    {
                        source = "file";
                        Read(node);
                    }
                    else
                    {
                        source = "file without " + NodeName + " node, defaults used";
                    }
                }
            }
            catch (Exception e)
            {
                Log.Error("Settings.Load", e);
                source = "default (read error)";
            }
            Log.Info("settings: loaded enabled=" + Enabled + " mode=" + ModeText + " steps=" + StepsText + " source=" + source
                + " watch=" + WatchText + " report=" + ReportMessages + " band=" + Fmt.Short(ContactBand) + " " + TimingText + " " + GuardText);
            if (source == "file" && LacksNotes())
            {
                Save("comments added"); // a file from an earlier version
            }
        }

        /// <summary>The settings file has no comment line at all.</summary>
        private static bool LacksNotes()
        {
            try
            {
                return !File.ReadAllText(FilePath).Contains("//");
            }
            catch (Exception e)
            {
                Log.Error("Settings.LacksNotes", e);
                return false;
            }
        }

        /// <summary>Takes the values from the file's node. The numbers after a field are the allowed range.</summary>
        private static void Read(ConfigNode node)
        {
            ReadBool(node, "enabled", ref Enabled);
            ReadBool(node, "triggerBeforeImpact", ref TriggerBeforeImpact);
            ReadBool(node, "welcomeShown", ref WelcomeShown);
            ReadFloat(node, "minNormalSpeed", ref MinNormalSpeed, 0.5f, 100f);
            ReadFloat(node, "minDeployableSpeed", ref MinDeployableSpeed, 0.2f, 100f);
            ReadFloat(node, "lookAheadSeconds", ref LookAheadSeconds, MinLookAhead, MaxLookAhead);
            ReadBool(node, "autoEnd", ref AutoEnd);
            ReadFloat(node, "autoEndSeconds", ref AutoEndSeconds, MinAutoEndSeconds, MaxAutoEndSeconds);
            ReadFloat(node, "armDelaySeconds", ref ArmDelaySeconds, 0f, 30f);
            ReadFloat(node, "rearmContactSeconds", ref RearmContactSeconds, 0f, 30f);
            ReadFloat(node, "rearmPredictSeconds", ref RearmPredictSeconds, 0f, 30f);

            ReadFloat(node, "rate1", ref Rate1, MinRate, 0.999f);
            ReadFloat(node, "rate2", ref Rate2, MinRate, 0.999f);
            ReadFloat(node, "rate3", ref Rate3, MinRate, 0.999f);
            if (WhyStepsAreBad(Rate1, Rate2, Rate3).Length > 0)
            {
                // Each may be fine alone but not together; mixing them with defaults could be just as wrong.
                Log.Warn("settings: bad value '" + StepsText + "' for rate1;rate2;rate3, using "
                    + StepsToText(DefaultRate1, DefaultRate2, DefaultRate3));
                Rate1 = DefaultRate1;
                Rate2 = DefaultRate2;
                Rate3 = DefaultRate3;
            }

            ReadBool(node, "watchGround", ref WatchGround);
            ReadBool(node, "watchWater", ref WatchWater);
            ReadBool(node, "watchCraft", ref WatchCraft);
            ReadBool(node, "watchKerbals", ref WatchKerbals);
            ReadBool(node, "watchPartLoss", ref WatchPartLoss);
            if (!AnyWatch)
            {
                Log.Warn("settings: bad value 'none' for watch, using ground");
                WatchGround = true;
            }

            ReadBool(node, "reportMessage", ref ReportMessages);
            ReadFloat(node, "contactBand", ref ContactBand, 0f, 20f);
            ReadBool(node, "rampGuard", ref RampGuardOn);
            ReadBool(node, "pushLimit", ref PushLimitOn);
            ReadBool(node, "jointScale", ref JointScaleOn);
            ReadBool(node, "diagnostics", ref DiagnosticsOn);
            ReadBool(node, "hullDamage", ref HullDamageOn);
            ReadFloat(node, "windowX", ref WindowX, -100000f, 100000f);
            ReadFloat(node, "windowY", ref WindowY, -100000f, 100000f);
        }

        /// <summary>Writes the settings file.</summary>
        /// <param name="why">What changed, for the log.</param>
        internal static void Save(string why)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                ConfigNode root = new ConfigNode();
                ConfigNode node = root.AddNode(NodeName);
                node.AddValue("enabled", Enabled.ToString()); // "True" or "False" in every language
                node.AddValue("triggerBeforeImpact", TriggerBeforeImpact.ToString());
                node.AddValue("welcomeShown", WelcomeShown.ToString());
                node.AddValue("minNormalSpeed", Fmt.Short(MinNormalSpeed));
                node.AddValue("minDeployableSpeed", Fmt.Short(MinDeployableSpeed));
                node.AddValue("lookAheadSeconds", Fmt.Short(LookAheadSeconds));
                node.AddValue("autoEnd", AutoEnd.ToString());
                node.AddValue("autoEndSeconds", Fmt.Short(AutoEndSeconds));
                node.AddValue("armDelaySeconds", Fmt.Short(ArmDelaySeconds));
                node.AddValue("rearmContactSeconds", Fmt.Short(RearmContactSeconds));
                node.AddValue("rearmPredictSeconds", Fmt.Short(RearmPredictSeconds));
                node.AddValue("rate1", Fmt.Short(Rate1));
                node.AddValue("rate2", Fmt.Short(Rate2));
                node.AddValue("rate3", Fmt.Short(Rate3));
                node.AddValue("watchGround", WatchGround.ToString());
                node.AddValue("watchWater", WatchWater.ToString());
                node.AddValue("watchCraft", WatchCraft.ToString());
                node.AddValue("watchKerbals", WatchKerbals.ToString());
                node.AddValue("watchPartLoss", WatchPartLoss.ToString());
                node.AddValue("reportMessage", ReportMessages.ToString());
                node.AddValue("contactBand", Fmt.Short(ContactBand));
                node.AddValue("rampGuard", RampGuardOn.ToString());
                node.AddValue("pushLimit", PushLimitOn.ToString());
                node.AddValue("jointScale", JointScaleOn.ToString());
                node.AddValue("diagnostics", DiagnosticsOn.ToString());
                node.AddValue("hullDamage", HullDamageOn.ToString());
                node.AddValue("windowX", Fmt.F0(WindowX));
                node.AddValue("windowY", Fmt.F0(WindowY));
                root.Save(FilePath);
                AddNotes();
                Log.Info("settings: saved (" + why + ") enabled=" + Enabled + " mode=" + ModeText + " steps=" + StepsText
                    + " watch=" + WatchText + " report=" + ReportMessages + " " + TimingText + " " + GuardText);
            }
            catch (Exception e)
            {
                Log.Error("Settings.Save", e);
            }
        }

        /// <summary>
        /// Puts the comments of <see cref="FileNotes"/> into the file KSP has just written, each on a line of its own above its
        /// key. KSP skips such lines when it reads the file.
        /// </summary>
        private static void AddNotes()
        {
            List<string> lines = new List<string>();
            foreach (string line in File.ReadAllLines(FilePath))
            {
                int equals = line.IndexOf('=');
                string key = equals > 0 ? line.Substring(0, equals).Trim() : "";
                for (int i = 0; i < FileNotes.GetLength(0); i++)
                {
                    if (FileNotes[i, 0] == key)
                    {
                        string indent = line.Substring(0, line.Length - line.TrimStart().Length);
                        lines.Add(indent + "// " + FileNotes[i, 1]);
                    }
                }
                lines.Add(line);
            }
            File.WriteAllLines(FilePath, lines.ToArray());
        }

        /// <summary>
        /// Why three speeds cannot be used as the slow-motion steps, as a text for the player, or "" when they are fine.
        /// </summary>
        internal static string WhyStepsAreBad(float r1, float r2, float r3)
        {
            if (r1 < MinRate || r2 < MinRate || r3 < MinRate)
            {
                return "each step must be at least " + Fmt.Short(MinRate);
            }
            if (r1 >= 1f || r2 >= 1f || r3 >= 1f)
            {
                return "each step must be below 1";
            }
            if (r2 >= r1)
            {
                return "step 2 must be slower (smaller) than step 1";
            }
            if (r3 >= r2)
            {
                return "step 3 must be slower (smaller) than step 2";
            }
            return "";
        }

        /// <summary>Reads True or False. A missing key leaves the field as it is; so does a bad value, with a warning.</summary>
        private static void ReadBool(ConfigNode node, string key, ref bool field)
        {
            string text = node.GetValue(key);
            if (string.IsNullOrEmpty(text))
            {
                return;
            }
            bool value;
            if (bool.TryParse(text.Trim(), out value))
            {
                field = value;
                return;
            }
            Log.Warn("settings: bad value '" + text + "' for " + key + ", using " + field);
        }

        /// <summary>
        /// Reads a number between min and max. A missing key leaves the field as it is; so does a bad value, with a warning.
        /// </summary>
        private static void ReadFloat(ConfigNode node, string key, ref float field, float min, float max)
        {
            string text = node.GetValue(key);
            if (string.IsNullOrEmpty(text))
            {
                return;
            }
            float value;
            if (float.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                && value >= min && value <= max) // both comparisons are false for "not a number"
            {
                field = value;
                return;
            }
            Log.Warn("settings: bad value '" + text + "' for " + key + ", using " + Fmt.Short(field));
        }
    }
}
