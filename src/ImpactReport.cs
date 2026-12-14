using System;
using System.Collections.Generic;
using System.Globalization;
using KSP.UI.Screens;
using UnityEngine;

namespace SlowMoImpacts
{
    // Impact report (spec S6.5; CHANGED 0.3.1.1, owner 12 Dec 2026): ONE message per incident in KSP's stock message list (the
    // toolbar message button where "contract complete" arrives), not on screen. An incident starts with the first slow-motion
    // session and lasts until the mod re-arms, the scene changes or the mod is switched off; every session, contact and lost
    // part in that time goes into the same report. Switched by Settings.ReportMessages. Laid out as short "label: value" lines
    // with bold labels (TextMeshPro rich text, as in KSP's own contract messages).
    internal sealed class ImpactReport
    {
        private const string Yellow = "#ffd24a";   // the window's highlight colour (spec S6.3c)
        private const int MaxLaterTriggers = 3;

        internal ImpactEvent Trigger;      // the trigger of the first session
        internal string VesselName = "";
        internal int PartsAtStart;
        internal readonly HashSet<uint> Parts = new HashSet<uint>(); // flightID of every part of the craft at the first start
        internal int PartsLost;
        internal int JointsBroken;
        internal int GearDamaged;
        internal float StrongestContact;   // largest relative speed of a contact of one of those parts during the incident
        internal string StrongestWhat = "";

        private readonly List<ImpactEvent> later = new List<ImpactEvent>(); // triggers of the second and later sessions
        private int sessions;
        private bool inSession;
        private float sessionStartGame;
        private float sessionStartReal;
        private float gameSeconds;         // slow motion, summed over the sessions
        private float realSeconds;
        private string lastEnd = "";

        internal bool Owns(Part part)
        {
            return part != null && Parts.Contains(part.flightID);
        }

        internal int Sessions
        {
            get { return sessions; }
        }

        // First session of the incident.
        internal void Begin(Vessel vessel, ImpactEvent trigger)
        {
            Trigger = trigger;
            VesselName = vessel != null ? vessel.vesselName : "";
            Parts.Clear();
            if (vessel != null && vessel.parts != null)
            {
                for (int i = 0; i < vessel.parts.Count; i++)
                {
                    Part p = vessel.parts[i];
                    if (p != null)
                    {
                        Parts.Add(p.flightID);
                    }
                }
            }
            PartsAtStart = Parts.Count;
            PartsLost = 0;
            JointsBroken = 0;
            GearDamaged = 0;
            StrongestContact = 0f;
            StrongestWhat = "";
            later.Clear();
            sessions = 0;
            gameSeconds = 0f;
            realSeconds = 0f;
            lastEnd = "";
            SessionStarted();
        }

        // A further session in the same incident (possible only through the re-arm bypass, spec S5.2).
        internal void Add(ImpactEvent trigger)
        {
            later.Add(trigger);
            SessionStarted();
        }

        private void SessionStarted()
        {
            sessions++;
            inSession = true;
            sessionStartGame = Time.time;
            sessionStartReal = Time.realtimeSinceStartup;
        }

        internal void SessionEnded(string endReason)
        {
            if (!inSession)
            {
                return;
            }
            inSession = false;
            gameSeconds += Mathf.Max(0f, Time.time - sessionStartGame);
            realSeconds += Mathf.Max(0f, Time.realtimeSinceStartup - sessionStartReal);
            lastEnd = endReason;
        }

        internal void Contact(float speed, string what)
        {
            if (speed > StrongestContact)
            {
                StrongestContact = speed;
                StrongestWhat = what ?? "";
            }
        }

        // Ends the incident: posts the message (when switched on) and always writes line L25 to the log.
        // closed: rearm | scene | disabled | destroy.
        internal void Close(string closed)
        {
            SessionEnded(closed);
            string text = Text();
            string posted = "off";
            if (Settings.ReportMessages)
            {
                posted = Post(text) ? "True" : "False";
            }
            Log.Info("report: source=" + Trigger.Source + " what=" + Trigger.What + " speed=" + F1(Trigger.Compared) + " threshold=" + F1(Trigger.Threshold)
                + " break=" + F1(Trigger.BreakSpeed) + " contact=" + F1(StrongestContact) + " lost=" + PartsLost + " joints=" + JointsBroken
                + " gear=" + GearDamaged + " parts=" + PartsAtStart + " sessions=" + sessions + " game=" + F1(gameSeconds) + " real=" + F1(realSeconds)
                + " end=" + lastEnd + " closed=" + closed + " posted=" + posted);
        }

        // The message text (spec S6.5, layout of 12 Dec 2026). Blank lines separate: the trigger, the speeds, the damage, the
        // slow motion. Lines with nothing to say (no joints broken, no gear broken) are left out.
        internal string Text()
        {
            ImpactEvent t = Trigger;
            List<string> lines = new List<string>();
            lines.Add("<b>" + VesselName + "</b>");
            lines.Add(Headline(t));
            if (t.Source != "partloss")
            {
                lines.Add("");
                lines.Add(Row("Speed", F1(t.Compared) + " m/s"));
                string who = t.Side == "own"
                    ? (string.IsNullOrEmpty(t.OwnPart) ? "own craft" : t.OwnPart)
                    : "the other side";
                lines.Add(Row("Breaks at", F1(t.BreakSpeed) + " m/s (" + who + ")"));
                lines.Add(Row("Slow motion from", F1(t.Threshold) + " m/s"));
            }
            for (int i = 0; i < later.Count && i < MaxLaterTriggers; i++)
            {
                lines.Add(Row("Then", Short(later[i])));
            }
            if (later.Count > MaxLaterTriggers)
            {
                lines.Add(Row("Then", (later.Count - MaxLaterTriggers) + " more"));
            }
            lines.Add("");
            lines.Add(StrongestContact > 0f
                ? Row("Hardest contact", F1(StrongestContact) + " m/s (" + StrongestWhat + ")")
                : Row("Hardest contact", "none"));
            lines.Add(Row("Parts lost", PartsLost + " of " + PartsAtStart));
            if (JointsBroken > 0)
            {
                lines.Add(Row("Joints broken", JointsBroken.ToString(CultureInfo.InvariantCulture)));
            }
            if (GearDamaged > 0)
            {
                lines.Add(Row("Gear broken", GearDamaged.ToString(CultureInfo.InvariantCulture)));
            }
            lines.Add("");
            string count = sessions > 1 ? sessions + " times, " : "";
            lines.Add(Row("Slow motion", count + F1(gameSeconds) + " game s (" + F1(realSeconds) + " real s)"));
            lines.Add(Row("Ended", EndText(lastEnd)));
            return string.Join("\n", lines.ToArray());
        }

        private static string Row(string label, string value)
        {
            return "<b>" + label + ":</b> " + value;
        }

        private static string Headline(ImpactEvent t)
        {
            if (t.Source == "partloss")
            {
                return "<color=" + Yellow + "><b>Part lost:</b></color> " + t.What;
            }
            if (t.Predicted)
            {
                return "<color=" + Yellow + "><b>Predicted " + Describe(t) + " hit</b></color> in " + F1(t.Tti) + " s (" + t.What + ")";
            }
            return "<color=" + Yellow + "><b>Contact</b></color> with " + t.What;
        }

        // One line for a later trigger, for example "contact with runway_collider at 103.8 m/s".
        private static string Short(ImpactEvent t)
        {
            if (t.Source == "partloss")
            {
                return "part lost (" + t.What + ")";
            }
            if (t.Predicted)
            {
                return "predicted " + Describe(t) + " hit at " + F1(t.Compared) + " m/s (" + t.What + ")";
            }
            return "contact with " + t.What + " at " + F1(t.Compared) + " m/s";
        }

        private static string Describe(ImpactEvent t)
        {
            switch (t.Source)
            {
                case "ground": return t.Category == "water" ? "water" : "ground";
                case "radar": return "ground";
                case "water": return "water";
                case "vessel": return t.Category == "kerbals" ? "kerbal" : "craft";
                case "part": return t.Category == "kerbals" ? "kerbal" : "craft";
                case "deployable": return "fragile part";
                default: return t.Source;
            }
        }

        private static string EndText(string reason)
        {
            switch (reason)
            {
                case "warp 1x": return "back to 1x";
                case "rails": return "time warp";
                case "set changed": return "warp set changed";
                case "scene": return "scene change";
                case "destroy": return "scene change";
                case "disabled": return "mod switched off";
                case "auto": return "by itself (no danger for " + F1(Settings.AutoEndSeconds) + " game s)";
                default: return reason;
            }
        }

        // KSP's message system (K, member check in tier 2e1: KSP.UI.Screens.MessageSystem, its nested class Message and
        // MessageSystemButton's two enums). Returns false when the message system is not there.
        private static bool Post(string text)
        {
            try
            {
                if (MessageSystem.Instance == null)
                {
                    return false;
                }
                MessageSystem.Instance.AddMessage(new MessageSystem.Message("Slow-motion Impacts report", text,
                    MessageSystemButton.MessageButtonColor.YELLOW, MessageSystemButton.ButtonIcons.ALERT));
                return true;
            }
            catch (Exception e)
            {
                Log.Error("ImpactReport.Post", e);
                return false;
            }
        }

        private static string F1(float v)
        {
            return v.ToString("0.0", CultureInfo.InvariantCulture);
        }
    }
}
