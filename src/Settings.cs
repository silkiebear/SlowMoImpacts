using System;
using System.Globalization;
using System.IO;

namespace SlowMoImpacts
{
    // Settings file (spec S8): GameData/SlowMoImpacts/PluginData/settings.cfg. KSP's GameDatabase and
    // ModuleManager do not read PluginData folders. Created on the first save; a release zip never contains it.
    internal static class Settings
    {
        internal const string NodeName = "SLOWMO_IMPACTS";

        // Slow-motion steps (spec S3): defaults as Better Time Warp's own Slow-Mo set; each step above
        // MinRate and below 1, each slower than the one before. Step 3 is the rate used at an impact.
        internal const float DefaultRate1 = 0.5f;
        internal const float DefaultRate2 = 0.25f;
        internal const float DefaultRate3 = 0.1f;
        // Lowest allowed step (spec S3.2, owner 12 Dec 2026): 0.05. At 0.01 a craft broke up at the start of slow motion even
        // with the ramp (2e2 T5) and controls had no visible effect; if 0.05 shows the same, the next step is 0.1.
        internal const float MinRate = 0.05f;

        // CHANGED 0.3.2.1 (owner, 14 Dec 2026): ON on a new install, in the "At contact" mode, so a player who never finds the
        // toolbar button still sees the mod work; a one-time message in the first flight names the button (spec S6.7).
        // The player picks "Before impact" in the window.
        internal static bool Enabled = true;
        internal static bool TriggerBeforeImpact = false;
        // NEW 0.3.2.1: the one-time first-flight message (spec S6.7) was shown. Key welcomeShown.
        internal static bool WelcomeShown = false;
        // Floor of every impact threshold in m/s (spec S2.2, 9 Dec 2026): the threshold itself is 80 percent of the lower
        // break speed of the parts involved (Thresholds.cs), never below this value. Settings key minNormalSpeed.
        internal static float MinNormalSpeed = 5f;
        // Floor for fragile deployable parts (spec S2.6, 11 Dec 2026): solar panels, radiators and antennas break at
        // their impactResistance (stock 2 m/s), far below the floor above. Settings key minDeployableSpeed, file only.
        internal static float MinDeployableSpeed = 1f;
        // Look-ahead of the prediction in game seconds (spec S2.4; NEW 0.3.1.1: also in the window). Key lookAheadSeconds.
        internal const float DefaultLookAhead = 2f;
        internal const float MinLookAhead = 0.2f;
        internal const float MaxLookAhead = 10f;
        internal static float LookAheadSeconds = DefaultLookAhead;
        // Auto-end (spec S4.7, NEW 0.3.1.1, owner 12 Dec 2026): the mod ends its own slow motion after this many GAME seconds
        // without danger, easing back to 1x. Keys autoEnd and autoEndSeconds; on by default.
        internal const float DefaultAutoEndSeconds = 1f;
        internal const float MinAutoEndSeconds = 0.2f;
        internal const float MaxAutoEndSeconds = 30f;
        internal static bool AutoEnd = true;
        internal static float AutoEndSeconds = DefaultAutoEndSeconds;
        internal static float ArmDelaySeconds = 3f;
        internal static float RearmContactSeconds = 3f;
        internal static float RearmPredictSeconds = 1f;
        internal static float Rate1 = DefaultRate1;
        internal static float Rate2 = DefaultRate2;
        internal static float Rate3 = DefaultRate3;
        internal static float WindowX = -1f;
        internal static float WindowY = -1f;

        // "Watch:" row of the window (spec S2.7, decided 11 Dec 2026): what may start slow motion. Buildings and the runway
        // count as ground. At least one stays on. Part loss is off on a new install (owner, 11 Dec 2026). CHANGED 0.3.2.1
        // (owner, 14 Dec 2026, provisional): Craft and Kerbals (which also covers a kerbal on EVA you fly) are off on a new
        // install until they have been tested in game.
        internal static bool WatchGround = true;
        internal static bool WatchWater = true;
        internal static bool WatchCraft = false;
        internal static bool WatchKerbals = false;
        internal static bool WatchPartLoss = false;
        // Impact report in KSP's message list at the end of every session (spec S6.5); window checkbox and key reportMessage.
        internal static bool ReportMessages = true;
        // Parts within this many metres of the craft's furthest point towards a surface set the own break speed
        // (spec S2.2f, 11 Dec 2026). Settings-file key contactBand only.
        internal static float ContactBand = 1f;
        // Ramp guard (spec S4.9, CHANGED 0.3.5.1, owner 19 Dec 2026): part of the mod, always on; the settings-file key rampGuard (RampGuardOn) is
        // the escape hatch if it ever clashes with another mod. File only, no window control.
        internal static bool RampGuardOn = true;
        // Push limit (spec S4.10, CHANGED 0.3.5.1, owner 19 Dec 2026): a player setting, window checkbox " Limit overlap push",
        // key pushLimit (PushLimitOn), on by default.
        internal static bool PushLimitOn = true;
        // Joint scale (spec S4.12, NEW 0.3.7.1, owner 19 Dec 2026): part of the mod, always on; the settings-file key jointScale
        // (JointScaleOn) is the escape hatch should it ever clash with another mod (for example one that sets joint strengths
        // every physics step). File only, no window control.
        internal static bool JointScaleOn = true;
        // NEW 0.3.8.1 (owner, 23 Dec 2026): detailed "diag:" lines in KSP.log (spec S11). Window checkbox " Diagnostics in log",
        // key diagnostics, off by default.
        internal static bool DiagnosticsOn = false;

        private static bool loaded;

        internal static string FilePath
        {
            get
            {
                return Path.Combine(Path.Combine(Path.Combine(KSPUtil.ApplicationRootPath, "GameData"), "SlowMoImpacts"),
                    Path.Combine("PluginData", "settings.cfg"));
            }
        }

        internal static string ModeText
        {
            get { return TriggerBeforeImpact ? "predict" : "contact"; }
        }

        // Short text of the Watch row for the log, for example "ground,water,craft,kerbals".
        internal static string WatchText
        {
            get
            {
                string t = "";
                if (WatchGround) { t += ",ground"; }
                if (WatchWater) { t += ",water"; }
                if (WatchCraft) { t += ",craft"; }
                if (WatchKerbals) { t += ",kerbals"; }
                if (WatchPartLoss) { t += ",partloss"; }
                return t.Length > 0 ? t.Substring(1) : "none";
            }
        }

        internal static bool AnyWatch
        {
            get { return WatchGround || WatchWater || WatchCraft || WatchKerbals || WatchPartLoss; }
        }

        internal static string StepsText
        {
            get { return FormatRate(Rate1) + ";" + FormatRate(Rate2) + ";" + FormatRate(Rate3); }
        }

        // "lookAhead=2 autoEnd=True after=1" (lines L2 and L3, NEW 0.3.1.1).
        internal static string TimingText
        {
            get { return "lookAhead=" + Num(LookAheadSeconds) + " autoEnd=" + AutoEnd + " after=" + Num(AutoEndSeconds); }
        }

        // "rampGuard=True pushLimit=True jointScale=True diagnostics=False" (lines L2 and L3; diagnostics= NEW 0.3.8.1).
        internal static string GuardText
        {
            get { return "rampGuard=" + RampGuardOn + " pushLimit=" + PushLimitOn + " jointScale=" + JointScaleOn + " diagnostics=" + DiagnosticsOn; }
        }

        internal static string FormatRate(float rate)
        {
            return rate.ToString("0.###", CultureInfo.InvariantCulture);
        }

        internal static void Load()
        {
            if (loaded)
            {
                return;
            }
            loaded = true;

            string source = "default";
            try
            {
                string path = FilePath;
                if (File.Exists(path))
                {
                    ConfigNode root = ConfigNode.Load(path);
                    ConfigNode node = root == null ? null : root.GetNode(NodeName);
                    if (node != null)
                    {
                        source = "file";
                        Enabled = ParseBool(node, "enabled", true);
                        TriggerBeforeImpact = ParseBool(node, "triggerBeforeImpact", false);
                        WelcomeShown = ParseBool(node, "welcomeShown", false);
                        MinNormalSpeed = ParseFloat(node, "minNormalSpeed", 5f, 0.5f, 100f);
                        MinDeployableSpeed = ParseFloat(node, "minDeployableSpeed", 1f, 0.2f, 100f);
                        LookAheadSeconds = ParseFloat(node, "lookAheadSeconds", DefaultLookAhead, MinLookAhead, MaxLookAhead);
                        AutoEnd = ParseBool(node, "autoEnd", true);
                        AutoEndSeconds = ParseFloat(node, "autoEndSeconds", DefaultAutoEndSeconds, MinAutoEndSeconds, MaxAutoEndSeconds);
                        ArmDelaySeconds = ParseFloat(node, "armDelaySeconds", 3f, 0f, 30f);
                        RearmContactSeconds = ParseFloat(node, "rearmContactSeconds", 3f, 0f, 30f);
                        RearmPredictSeconds = ParseFloat(node, "rearmPredictSeconds", 1f, 0f, 30f);
                        float r1 = ParseFloat(node, "rate1", DefaultRate1, MinRate, 0.999f);
                        float r2 = ParseFloat(node, "rate2", DefaultRate2, MinRate, 0.999f);
                        float r3 = ParseFloat(node, "rate3", DefaultRate3, MinRate, 0.999f);
                        string why;
                        if (ValidSteps(r1, r2, r3, out why))
                        {
                            Rate1 = r1;
                            Rate2 = r2;
                            Rate3 = r3;
                        }
                        else
                        {
                            Log.Warn("settings: bad value '" + FormatRate(r1) + ";" + FormatRate(r2) + ";" + FormatRate(r3)
                                + "' for rate1;rate2;rate3, using " + FormatRate(DefaultRate1) + ";" + FormatRate(DefaultRate2) + ";" + FormatRate(DefaultRate3));
                        }
                        WatchGround = ParseBool(node, "watchGround", true);
                        WatchWater = ParseBool(node, "watchWater", true);
                        WatchCraft = ParseBool(node, "watchCraft", false);
                        WatchKerbals = ParseBool(node, "watchKerbals", false);
                        WatchPartLoss = ParseBool(node, "watchPartLoss", false);
                        if (!AnyWatch)
                        {
                            Log.Warn("settings: bad value 'none' for watch, using ground");
                            WatchGround = true;
                        }
                        ReportMessages = ParseBool(node, "reportMessage", true);
                        ContactBand = ParseFloat(node, "contactBand", 1f, 0f, 20f);
                        RampGuardOn = ParseBool(node, "rampGuard", true);
                        PushLimitOn = ParseBool(node, "pushLimit", true);
                        JointScaleOn = ParseBool(node, "jointScale", true);
                        DiagnosticsOn = ParseBool(node, "diagnostics", false);
                        WindowX = ParseFloat(node, "windowX", -1f, -100000f, 100000f);
                        WindowY = ParseFloat(node, "windowY", -1f, -100000f, 100000f);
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
                + " watch=" + WatchText + " report=" + ReportMessages + " band=" + Num(ContactBand) + " " + TimingText + " " + GuardText);
        }

        internal static void Save(string why)
        {
            try
            {
                string path = FilePath;
                string dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                ConfigNode root = new ConfigNode();
                ConfigNode node = root.AddNode(NodeName);
                node.AddValue("enabled", Enabled ? "True" : "False");
                node.AddValue("triggerBeforeImpact", TriggerBeforeImpact ? "True" : "False");
                node.AddValue("welcomeShown", WelcomeShown ? "True" : "False");
                node.AddValue("minNormalSpeed", Num(MinNormalSpeed));
                node.AddValue("minDeployableSpeed", Num(MinDeployableSpeed));
                node.AddValue("lookAheadSeconds", Num(LookAheadSeconds));
                node.AddValue("autoEnd", AutoEnd ? "True" : "False");
                node.AddValue("autoEndSeconds", Num(AutoEndSeconds));
                node.AddValue("armDelaySeconds", Num(ArmDelaySeconds));
                node.AddValue("rearmContactSeconds", Num(RearmContactSeconds));
                node.AddValue("rearmPredictSeconds", Num(RearmPredictSeconds));
                node.AddValue("rate1", FormatRate(Rate1));
                node.AddValue("rate2", FormatRate(Rate2));
                node.AddValue("rate3", FormatRate(Rate3));
                node.AddValue("watchGround", WatchGround ? "True" : "False");
                node.AddValue("watchWater", WatchWater ? "True" : "False");
                node.AddValue("watchCraft", WatchCraft ? "True" : "False");
                node.AddValue("watchKerbals", WatchKerbals ? "True" : "False");
                node.AddValue("watchPartLoss", WatchPartLoss ? "True" : "False");
                node.AddValue("reportMessage", ReportMessages ? "True" : "False");
                node.AddValue("contactBand", Num(ContactBand));
                node.AddValue("rampGuard", RampGuardOn ? "True" : "False");
                node.AddValue("pushLimit", PushLimitOn ? "True" : "False");
                node.AddValue("jointScale", JointScaleOn ? "True" : "False");
                node.AddValue("diagnostics", DiagnosticsOn ? "True" : "False");
                node.AddValue("windowX", WindowX.ToString("0", CultureInfo.InvariantCulture));
                node.AddValue("windowY", WindowY.ToString("0", CultureInfo.InvariantCulture));
                root.Save(path);

                Log.Info("settings: saved (" + why + ") enabled=" + Enabled + " mode=" + ModeText + " steps=" + StepsText
                    + " watch=" + WatchText + " report=" + ReportMessages + " " + TimingText + " " + GuardText);
            }
            catch (Exception e)
            {
                Log.Error("Settings.Save", e);
            }
        }

        // Spec S3.2: every step at least MinRate and below 1, each slower than the one before.
        internal static bool ValidSteps(float r1, float r2, float r3, out string why)
        {
            if (r1 < MinRate || r2 < MinRate || r3 < MinRate)
            {
                why = "each step must be at least " + FormatRate(MinRate);
                return false;
            }
            if (r1 >= 1f || r2 >= 1f || r3 >= 1f)
            {
                why = "each step must be below 1";
                return false;
            }
            if (!(r2 < r1))
            {
                why = "step 2 must be slower (smaller) than step 1";
                return false;
            }
            if (!(r3 < r2))
            {
                why = "step 3 must be slower (smaller) than step 2";
                return false;
            }
            why = "";
            return true;
        }

        private static string Num(float value)
        {
            return value.ToString("0.###", CultureInfo.InvariantCulture);
        }

        private static bool ParseBool(ConfigNode node, string key, bool fallback)
        {
            string text = node.GetValue(key);
            if (string.IsNullOrEmpty(text))
            {
                return fallback;
            }
            bool value;
            if (bool.TryParse(text.Trim(), out value))
            {
                return value;
            }
            Log.Warn("settings: bad value '" + text + "' for " + key + ", using " + fallback);
            return fallback;
        }

        private static float ParseFloat(ConfigNode node, string key, float fallback, float min, float max)
        {
            string text = node.GetValue(key);
            if (string.IsNullOrEmpty(text))
            {
                return fallback;
            }
            float value;
            if (float.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                && !float.IsNaN(value) && value >= min && value <= max)
            {
                return value;
            }
            Log.Warn("settings: bad value '" + text + "' for " + key + ", using " + Num(fallback));
            return fallback;
        }
    }
}
