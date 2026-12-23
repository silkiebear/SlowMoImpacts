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
    // part in that time goes into the same report. CHANGED 0.3.3.1 (owner, 16 Dec 2026, after 3b2 T10): after the re-arm the
    // report stays open for SlowMoController.ReportMergeSeconds; a new session of the same craft or a remnant of it in that
    // time is added to it, so one crash gives one report; CHANGED 0.3.4.1: it stays open until every piece rests (at most 60 s).
    // Switched by Settings.ReportMessages. CHANGED 0.3.5.1 (owner, 19 Dec 2026, after 3d2: "runway_collider", "airplaneTailB",
    // "Breaks at", "Slow motion from" and "Then" were not clear): three short sections with bold headings (Impact, Damage, Slow
    // motion), part titles instead of internal part names, plain surface names, every later slow motion numbered with the craft it
    // was for ("2nd slow motion" lines); TextMeshPro rich text, as in KSP's own contract messages. CHANGED 0.3.6.1 (owner, 19 Dec
    // 2026, after 3e2 T4: "too much text on each single line, they continue on the next line and then there's nothing to
    // differentiate the continuation of one line from the next line"; the owner chose option R3 of three): one fact per line, each
    // starting with a yellow label ("First:", "Parts destroyed:"), so a wrapped line is told apart by its missing label; "2nd
    // impact" instead of "2nd slow motion"; NEW a "Kerbals lost:" line for a craft that carried crew or a kerbal on EVA. CHANGED
    // 0.3.7.1 (owner 19 Dec 2026, after 3f2 T4: "put an empty line before Damage and Slow motion categories start, to be visible as
    // distinct from the lines of the categories above"): an empty line before the Damage heading (when an Impact section is above
    // it) and before the Slow motion heading. The hardest hit is the bounded contact speed (spec S2.3e, SlowMoController).
    internal sealed class ImpactReport
    {
        private const string Yellow = "#ffd24a";   // the window's highlight colour (spec S6.3c)
        private const int MaxLaterTriggers = 3;
        private const string Indent = "   ";
        private const int MaxCrewNames = 6;          // names on the "Kerbals lost:" line; more give "and <n> more"

        // A later session of the same incident (NEW 0.3.5.1): its trigger, the craft it was for and the display names.
        private struct Later
        {
            internal ImpactEvent Trigger;
            internal string Craft;
            internal string Own;
            internal string What;
        }

        internal ImpactEvent Trigger;      // the trigger of the first session
        internal string VesselName = "";
        internal int PartsAtStart;
        internal readonly HashSet<uint> Parts = new HashSet<uint>(); // flightID of every part of the craft at the first start
        internal int PartsLost;
        internal int JointsBroken;
        internal int GearDamaged;
        internal float StrongestContact;   // largest relative speed of a contact of one of those parts during the incident
        internal string StrongestWhat = "";
        private string ownTitle = "";      // title of the trigger's own part (NEW 0.3.5.1)
        private string whatTitle = "";     // what the trigger hit or will hit, as a player reads it (NEW 0.3.5.1)
        // NEW 0.3.6.1 (spec S6.5): the crew of the incident craft at the first start and of every vessel a later session was for
        // (a kerbal on EVA is the crew of his own part). At the close, a member whose roster status is Dead or Missing (Missing when
        // the game respawns lost crew) counts as lost. K from the Part.cs decompile: Part.protoModuleCrew (public list), Part.Die
        // calls ProtoCrewMember.Die() for each member; I 85 Die() sets the status at once.
        private readonly List<ProtoCrewMember> crew = new List<ProtoCrewMember>();

        private readonly List<Later> later = new List<Later>(); // the second and later sessions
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

        // NEW 0.3.3.1: the vessel holds at least one part of the incident craft (the craft itself, a remnant or a piece of it).
        // Used by the report merge (spec S6.5) and the ramp guard (spec S4.9).
        internal bool OwnsAny(Vessel vessel)
        {
            if (vessel == null || vessel.parts == null)
            {
                return false;
            }
            for (int i = 0; i < vessel.parts.Count; i++)
            {
                if (Owns(vessel.parts[i]))
                {
                    return true;
                }
            }
            return false;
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
            crew.Clear();
            AddCrew(vessel);
            PartsLost = 0;
            JointsBroken = 0;
            GearDamaged = 0;
            StrongestContact = 0f;
            StrongestWhat = "";
            later.Clear();
            ownTitle = OwnTitle(vessel, trigger);
            whatTitle = WhatTitle(trigger);
            sessions = 0;
            gameSeconds = 0f;
            realSeconds = 0f;
            lastEnd = "";
            SessionStarted();
        }

        // A further session in the same incident: through the re-arm bypass (spec S5.2) or, NEW 0.3.3.1, a new trigger of the
        // same craft or one of its remnants within the merge window after the re-arm (spec S6.5).
        // CHANGED 0.3.5.1: with the craft the session was for (the remnant's own name in the report).
        internal void Add(ImpactEvent trigger, Vessel vessel)
        {
            Later l;
            l.Trigger = trigger;
            l.Craft = vessel != null ? vessel.vesselName : "";
            l.Own = OwnTitle(vessel, trigger);
            l.What = WhatTitle(trigger);
            later.Add(l);
            AddCrew(vessel);
            SessionStarted();
        }

        private void SessionStarted()
        {
            sessions++;
            inSession = true;
            sessionStartGame = Time.time;
            sessionStartReal = Time.realtimeSinceStartup;
        }

        // NEW 0.3.6.1: every crew member of the vessel's parts, once each.
        private void AddCrew(Vessel vessel)
        {
            if (vessel == null || vessel.parts == null)
            {
                return;
            }
            for (int i = 0; i < vessel.parts.Count; i++)
            {
                Part p = vessel.parts[i];
                if (p == null || p.protoModuleCrew == null)
                {
                    continue;
                }
                for (int j = 0; j < p.protoModuleCrew.Count; j++)
                {
                    ProtoCrewMember m = p.protoModuleCrew[j];
                    if (m != null && !crew.Contains(m))
                    {
                        crew.Add(m);
                    }
                }
            }
        }

        // NEW 0.3.6.1: the names of the crew members who died (or went missing) in the incident, in boarding order.
        private List<string> CrewLost()
        {
            List<string> names = new List<string>();
            for (int i = 0; i < crew.Count; i++)
            {
                ProtoCrewMember m = crew[i];
                if (m != null && (m.rosterStatus == ProtoCrewMember.RosterStatus.Dead || m.rosterStatus == ProtoCrewMember.RosterStatus.Missing))
                {
                    names.Add(m.name);
                }
            }
            return names;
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
        // closed: rearm | scene | disabled | destroy. CHANGED 0.3.6.1: L25 ends with crew=<n> crewLost=<n>.
        internal void Close(string closed)
        {
            SessionEnded(closed);
            List<string> lostCrew = CrewLost();
            string text = Text(lostCrew);
            string posted = "off";
            if (Settings.ReportMessages)
            {
                posted = Post(text) ? "True" : "False";
            }
            Log.Info("report: source=" + Trigger.Source + " what=" + Trigger.What + " speed=" + F1(Trigger.Compared) + " threshold=" + F1(Trigger.Threshold)
                + " break=" + F1(Trigger.BreakSpeed) + " contact=" + F1(StrongestContact) + " lost=" + PartsLost + " joints=" + JointsBroken
                + " gear=" + GearDamaged + " parts=" + PartsAtStart + " sessions=" + sessions + " game=" + F1(gameSeconds) + " real=" + F1(realSeconds)
                + " end=" + lastEnd + " closed=" + closed + " posted=" + posted + " crew=" + crew.Count + " crewLost=" + lostCrew.Count);
        }

        // The message text (spec S6.5; CHANGED 0.3.6.1, option R3 chosen by the owner on 19 Dec 2026). Every fact on its own line
        // with a yellow label, so a line that wraps is told from the next fact by the label. Example (numbers from 3e2):
        //   - Gull v1a1a
        //   Ground hit predicted in 2.0 s (runway)
        //
        //   Impact
        //      First: Tail Connector B at 20.8 m/s
        //      Breaks above: 8.0 m/s
        //      2nd impact: - Gull v1a1a Probe, heading for the runway at 10.7 m/s
        //
        //   Damage
        //      Parts destroyed: 35 of 64
        //      Hardest hit: 149.8 m/s (runway)
        //      Kerbals lost: none
        //
        //   Slow motion
        //      Game time: 1.7 s in 2 slow motions
        //      Real time: 32 s, ended by you
        internal string Text(List<string> lostCrew)
        {
            ImpactEvent t = Trigger;
            List<string> lines = new List<string>();
            lines.Add("<b>" + VesselName + "</b>");
            lines.Add(Headline(t));
            lines.Add("");
            List<string> impact = new List<string>();
            if (t.Source != "partloss")
            {
                string own = ownTitle.Length > 0 ? ownTitle : "your craft";
                impact.Add(Label("First:") + own + " at " + F1(t.Compared) + " m/s");
                // When the other side set the threshold, its part is named (spec S2.2).
                string whose = t.Side == "own" ? "" : " (" + whatTitle + ")";
                impact.Add(Label("Breaks above:") + F1(t.BreakSpeed) + " m/s" + whose);
            }
            for (int i = 0; i < later.Count && i < MaxLaterTriggers; i++)
            {
                impact.Add(Label(Ordinal(i + 2) + " impact:") + LaterText(later[i]));
            }
            if (later.Count > MaxLaterTriggers)
            {
                impact.Add(Label("More impacts:") + (later.Count - MaxLaterTriggers).ToString(CultureInfo.InvariantCulture));
            }
            if (impact.Count > 0)
            {
                lines.Add("<b>Impact</b>");
                for (int i = 0; i < impact.Count; i++)
                {
                    lines.Add(Indent + impact[i]);
                }
                lines.Add(""); // NEW 0.3.7.1: an empty line between the sections (the headline is already followed by one)
            }
            lines.Add("<b>Damage</b>");
            lines.Add(Indent + Label("Parts destroyed:") + PartsLost + " of " + PartsAtStart);
            if (JointsBroken > 0)
            {
                lines.Add(Indent + Label("Joints broken:") + JointsBroken.ToString(CultureInfo.InvariantCulture));
            }
            if (GearDamaged > 0)
            {
                lines.Add(Indent + Label("Gear broken:") + GearDamaged.ToString(CultureInfo.InvariantCulture));
            }
            if (StrongestContact > 0f)
            {
                lines.Add(Indent + Label("Hardest hit:") + F1(StrongestContact) + " m/s (" + StrongestWhat + ")");
            }
            if (crew.Count > 0)
            {
                lines.Add(Indent + Label("Kerbals lost:") + CrewText(lostCrew));
            }
            lines.Add(""); // NEW 0.3.7.1
            lines.Add("<b>Slow motion</b>");
            string times = sessions > 1 ? " in " + sessions + " slow motions" : "";
            lines.Add(Indent + Label("Game time:") + F1(gameSeconds) + " s" + times);
            lines.Add(Indent + Label("Real time:") + F0(realSeconds) + " s, " + EndText(lastEnd));
            return string.Join("\n", lines.ToArray());
        }

        // A yellow label followed by one space (spec S6.5, R3).
        private static string Label(string text)
        {
            return "<color=" + Yellow + ">" + text + "</color> ";
        }

        // "none", or the names, comma-separated, at most MaxCrewNames of them.
        private static string CrewText(List<string> names)
        {
            if (names == null || names.Count == 0)
            {
                return "none";
            }
            int shown = Mathf.Min(names.Count, MaxCrewNames);
            string text = string.Join(", ", names.GetRange(0, shown).ToArray());
            if (names.Count > shown)
            {
                text += " and " + (names.Count - shown) + " more";
            }
            return text;
        }

        private string Headline(ImpactEvent t)
        {
            if (t.Source == "partloss")
            {
                return "<color=" + Yellow + "><b>Part lost:</b></color> " + whatTitle;
            }
            if (t.Predicted)
            {
                return "<color=" + Yellow + "><b>" + Capital(Describe(t)) + " hit predicted</b></color> in " + F1(t.Tti) + " s (" + whatTitle + ")";
            }
            // CHANGED 0.3.4.1 (owner, 18 Dec 2026): "Impact" instead of "Contact", as the mode is now called At impact.
            return "<color=" + Yellow + "><b>Impact</b></color> with " + whatTitle;
        }

        // What happened in a later session, for example "- Gull v1a1a Probe, heading for the runway at 14.1 m/s" (after "2nd impact:").
        private static string LaterText(Later l)
        {
            ImpactEvent t = l.Trigger;
            string craft = l.Craft.Length > 0 ? l.Craft + ", " : "";
            if (t.Source == "partloss")
            {
                return craft + "lost " + l.What;
            }
            if (t.Predicted)
            {
                return craft + "heading for " + The(l.What) + " at " + F1(t.Compared) + " m/s";
            }
            return craft + "hit " + The(l.What) + " at " + F1(t.Compared) + " m/s";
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

        // CHANGED 0.3.5.1: who or what ended the last session, in plain words (after "Real time: <s> s, ").
        private static string EndText(string reason)
        {
            switch (reason)
            {
                case "warp 1x": return "ended by you";
                case "rails": return "ended by time warp";
                case "set changed": return "ended by a warp set change";
                case "scene": return "ended by a scene change";
                case "destroy": return "ended by a scene change";
                case "disabled": return "ended when the mod was switched off";
                case "auto": return "ended by itself";
                default: return "ended (" + reason + ")";
            }
        }

        // NEW 0.3.5.1 (spec S6.5): a surface name as a player reads it. K from 3d2: Unity collider names such as runway_collider,
        // Section2_Mesh and Section3_Mesh (the runway's pieces, I 70), model_launchpad_ground_collider_v46, KKGrass (Kerbal
        // Konstructs), and KSP's crash-event texts "Runway", "Launch Pad", "Terrain", "Kerbin^N", "the surface".
        internal static string Surface(string raw, bool water)
        {
            string n = (raw ?? "").ToLowerInvariant();
            if (water || n.Contains("water") || n.Contains("ocean"))
            {
                return "water";
            }
            if (n.Contains("runway") || (n.StartsWith("section") && n.EndsWith("_mesh")))
            {
                return "runway";
            }
            if (n.Contains("launchpad") || n.Contains("launch pad"))
            {
                return "launch pad";
            }
            return "ground";
        }

        // Title of the trigger's own part on that craft; the internal name when the part is not found.
        private static string OwnTitle(Vessel vessel, ImpactEvent t)
        {
            if (t.Source == "partloss")
            {
                return t.What; // already the title (SlowMoController.PartLost)
            }
            string name = t.OwnPart ?? "";
            if (vessel != null && vessel.parts != null)
            {
                for (int i = 0; i < vessel.parts.Count; i++)
                {
                    Part p = vessel.parts[i];
                    if (p != null && ImpactPredictor.PartName(p) == name)
                    {
                        return ImpactPredictor.PartTitle(p);
                    }
                }
            }
            return name;
        }

        // What the trigger hit or will hit: a part title of another loaded craft (craft, kerbals), a surface name, or the text as it is.
        private static string WhatTitle(ImpactEvent t)
        {
            string what = t.What ?? "";
            if (t.Source == "partloss")
            {
                return what;
            }
            if (t.Category == "craft" || t.Category == "kerbals")
            {
                List<Vessel> loaded = FlightGlobals.VesselsLoaded;
                if (loaded != null)
                {
                    for (int i = 0; i < loaded.Count; i++)
                    {
                        Vessel v = loaded[i];
                        if (v == null || v.parts == null)
                        {
                            continue;
                        }
                        for (int j = 0; j < v.parts.Count; j++)
                        {
                            Part p = v.parts[j];
                            if (p != null && (ImpactPredictor.PartName(p) == what || ImpactPredictor.PartTitle(p) == what))
                            {
                                return ImpactPredictor.PartTitle(p);
                            }
                        }
                    }
                }
                return what;
            }
            return Surface(what, t.Category == "water" || t.Layer == 4);
        }

        // "the runway", "the ground", "water"; a part title stays as it is.
        private static string The(string what)
        {
            if (what == "runway" || what == "ground" || what == "launch pad")
            {
                return "the " + what;
            }
            return what;
        }

        private static string Capital(string s)
        {
            return string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s.Substring(1);
        }

        private static string Ordinal(int n)
        {
            switch (n)
            {
                case 2: return "2nd";
                case 3: return "3rd";
                default: return n + "th";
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

        private static string F0(float v)
        {
            return v.ToString("0", CultureInfo.InvariantCulture);
        }
    }
}
