using System;
using System.Collections.Generic;
using KSP.UI.Screens;
using UnityEngine;

namespace SlowMoImpacts
{
    /// <summary>
    /// The record of one crash (an "incident"), and the message made from it. A crash can have several slow-motion sessions, for
    /// example when a piece flies on and hits the ground again; they all go into the same report. <see cref="ReportTracker"/>
    /// decides when a report starts and ends.
    ///
    /// The message goes into KSP's message list (the button where "contract complete" appears). It looks like this, with the
    /// labels in yellow, so a long line that wraps can be told from the next fact:
    /// <code>
    ///   - Gull v1a1a
    ///   Impact predicted in 2.0 s: Tail Connector B (heading for the runway)
    ///
    ///   Impact
    ///      First: Tail Connector B at 20.8 m/s
    ///      Breaks above: 8.0 m/s
    ///      2nd impact: - Gull v1a1a Probe, Small Nose Cone at 10.7 m/s (heading for the runway)
    ///
    ///   Damage
    ///      Parts destroyed: 35 of 64
    ///      Hardest hit: 149.8 m/s (runway)
    ///      Kerbals lost: none
    ///
    ///   Slow motion
    ///      Game time: 1.7 s in 2 slow motions
    ///      Real time: 32 s, ended by you
    /// </code>
    /// </summary>
    internal sealed class ImpactReport
    {
        /// <summary>Title of the message in KSP's list.</summary>
        private const string MessageTitle = "Slow-motion Impacts report";

        /// <summary>Colour of the labels.</summary>
        private const string Yellow = "#ffd24a";

        /// <summary>Put before every line under a heading.</summary>
        private const string Indent = "   ";

        /// <summary>This many later impacts get a line of their own; the rest are counted.</summary>
        private const int MaxLaterImpacts = 3;

        /// <summary>The reason shown for a part that was destroyed by hitting the water.</summary>
        internal const string WaterReason = "hit the water";

        /// <summary>This many lost kerbals are named; the rest are counted.</summary>
        private const int MaxCrewNames = 6;

        /// <summary>A later slow-motion session of the same crash.</summary>
        private struct LaterImpact
        {
            /// <summary>What started it.</summary>
            internal ImpactEvent Trigger;

            /// <summary>The piece of the craft it was for.</summary>
            internal string Craft;
        }

        /// <summary>The impact that started the first session.</summary>
        private ImpactEvent trigger;

        /// <summary>Name of the craft.</summary>
        private readonly string craftName;

        /// <summary>
        /// The parts of the craft at the start, by KSP's flightID. The ID stays with a part when the craft breaks into several
        /// vessels, so it tells which pieces and contacts belong to this crash.
        /// </summary>
        private readonly HashSet<uint> parts = new HashSet<uint>();

        /// <summary>Everybody who was on board at the start or on a piece that had a session later, once each.</summary>
        private readonly List<ProtoCrewMember> crew = new List<ProtoCrewMember>();

        /// <summary>The second and later sessions.</summary>
        private readonly List<LaterImpact> later = new List<LaterImpact>();

        /// <summary>Parts destroyed so far.</summary>
        private int partsLost;

        /// <summary>Joints broken so far.</summary>
        private int jointsBroken;

        /// <summary>Landing gear and wheels broken so far.</summary>
        private int gearBroken;

        /// <summary>The fastest contact so far, in m/s.</summary>
        private float hardestHit;

        /// <summary>What that contact was with, as a player reads it.</summary>
        private string hardestHitWith = "";

        /// <summary>A session is running.</summary>
        private bool inSession;

        /// <summary>Game time when it started.</summary>
        private float sessionStartGame;

        /// <summary>Game seconds in slow motion, all sessions together.</summary>
        private float gameSeconds;

        /// <summary>Real seconds in slow motion, all sessions together, without pauses.</summary>
        private float realSeconds;

        /// <summary>Why the last session ended (see <see cref="EndReason"/>).</summary>
        private string lastEnd = "";

        /// <summary>Number of sessions so far.</summary>
        internal int Sessions { get; private set; }

        /// <summary>Starts the report with the first session.</summary>
        /// <param name="vessel">The craft.</param>
        /// <param name="trigger">What started the session.</param>
        /// <param name="justDied">
        /// Parts the craft lost in the last moments before. When KSP reports a crash, the first part has already exploded and
        /// left the craft; it belongs to the damage all the same.
        /// </param>
        internal ImpactReport(Vessel vessel, ImpactEvent trigger, List<DeadPart> justDied)
        {
            this.trigger = trigger;
            craftName = vessel.vesselName;
            for (int i = 0; vessel.parts != null && i < vessel.parts.Count; i++)
            {
                if (vessel.parts[i] != null)
                {
                    parts.Add(vessel.parts[i].flightID);
                }
            }
            AddCrew(vessel);
            for (int i = 0; i < justDied.Count; i++)
            {
                parts.Add(justDied[i].FlightId); // adds nothing when the part is dying right now and still on the craft
                AddCrew(justDied[i].Crew);
                partsLost++;
            }
            if (trigger.Cause == LossCause.Joint || trigger.Cause == LossCause.Gear)
            {
                CountLoss(trigger.Cause); // the loss that started the session came before the report existed
            }
            SessionStarted();
        }

        /// <summary>Adds a further session of the same crash.</summary>
        /// <param name="vessel">The craft, or the piece of it, the session is for.</param>
        /// <param name="impact">What started the session.</param>
        internal void AddSession(Vessel vessel, ImpactEvent impact)
        {
            later.Add(new LaterImpact { Trigger = impact, Craft = vessel.vesselName });
            AddCrew(vessel);
            SessionStarted();
        }

        /// <summary>Starts the clocks of a session.</summary>
        private void SessionStarted()
        {
            Sessions++;
            inSession = true;
            sessionStartGame = Time.time;
        }

        /// <summary>Stops the clocks. Does nothing when no session runs.</summary>
        internal void SessionEnded(string reason)
        {
            if (!inSession)
            {
                return;
            }
            inSession = false;
            gameSeconds += Time.time - sessionStartGame;
            lastEnd = reason;
        }

        /// <summary>Counts a frame of a running session in which the game was not paused.</summary>
        internal void AddRealTime(float seconds)
        {
            if (inSession)
            {
                realSeconds += seconds;
            }
        }

        /// <summary>
        /// Says what a destroyed part hit, when the loss of that part started a session and no other reason is known.
        /// </summary>
        /// <param name="flightId">The part.</param>
        /// <param name="other">KSP's name for what it hit.</param>
        /// <param name="isPart">What it hit is another part, so the name is shown as it is.</param>
        internal void ExplainLoss(uint flightId, string other, bool isPart)
        {
            string name = isPart ? other : SurfaceName(other, false);
            SetReason(flightId, !isPart && name == "water" ? WaterReason : "hit " + (isPart ? "" : Article(name)) + name);
        }

        /// <summary>The same for a part that KSP says was destroyed by the water.</summary>
        /// <param name="flightId">The part.</param>
        internal void ExplainByWater(uint flightId)
        {
            SetReason(flightId, WaterReason);
        }

        /// <summary>Puts the reason into every session that was started by the loss of this part and lacks a better one.</summary>
        private void SetReason(uint flightId, string reason)
        {
            if (Explains(trigger, flightId))
            {
                trigger.Reason = reason;
            }
            for (int i = 0; i < later.Count; i++)
            {
                LaterImpact impact = later[i];
                if (Explains(impact.Trigger, flightId))
                {
                    impact.Trigger.Reason = reason;
                    later[i] = impact;
                }
            }
        }

        /// <summary>
        /// The impact is the loss of this part, without a reason or only with "the water", which may have been concluded from
        /// where the part was.
        /// </summary>
        private static bool Explains(ImpactEvent impact, uint flightId)
        {
            return impact.Source == HitSource.PartLoss && impact.OwnId == flightId
                && (impact.Reason == "destroyed" || impact.Reason == WaterReason);
        }

        /// <summary>The part was on the craft when it crashed.</summary>
        internal bool Owns(Part part)
        {
            return part != null && parts.Contains(part.flightID);
        }

        /// <summary>The part with this flightID was on the craft when it crashed.</summary>
        internal bool Owns(uint flightId)
        {
            return parts.Contains(flightId);
        }

        /// <summary>The vessel is the crashed craft or a piece of it.</summary>
        internal bool OwnsAny(Vessel vessel)
        {
            for (int i = 0; vessel != null && vessel.parts != null && i < vessel.parts.Count; i++)
            {
                if (Owns(vessel.parts[i]))
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>Counts one lost part, broken joint or broken gear of the craft.</summary>
        internal void CountLoss(string cause)
        {
            switch (cause)
            {
                case LossCause.Die: partsLost++; break;
                case LossCause.Joint: jointsBroken++; break;
                default: gearBroken++; break;
            }
        }

        /// <summary>A part of the craft has touched something. Only the fastest contact is remembered.</summary>
        /// <param name="speed">Speed of the contact in m/s.</param>
        /// <param name="otherPart">The part that was hit, or null for a surface.</param>
        /// <param name="other">The object that was hit.</param>
        internal void Contact(float speed, Part otherPart, GameObject other)
        {
            if (speed > hardestHit)
            {
                hardestHit = speed;
                hardestHitWith = otherPart != null ? KspHelpers.PartTitle(otherPart) : SurfaceName(other.name, other.layer == Layers.Water);
            }
        }

        /// <summary>Remembers everybody on board a vessel. (A kerbal on EVA is the crew of its own single part.)</summary>
        private void AddCrew(Vessel vessel)
        {
            for (int i = 0; vessel.parts != null && i < vessel.parts.Count; i++)
            {
                if (vessel.parts[i] != null)
                {
                    AddCrew(vessel.parts[i].protoModuleCrew);
                }
            }
        }

        /// <summary>Remembers these kerbals, each only once.</summary>
        private void AddCrew(List<ProtoCrewMember> members)
        {
            for (int i = 0; members != null && i < members.Count; i++)
            {
                if (members[i] != null && !crew.Contains(members[i]))
                {
                    crew.Add(members[i]);
                }
            }
        }

        /// <summary>
        /// The names of those who did not survive. KSP marks them as Missing instead of Dead when the game's difficulty setting
        /// lets lost kerbals come back later.
        /// </summary>
        private List<string> CrewLost()
        {
            List<string> names = new List<string>();
            for (int i = 0; i < crew.Count; i++)
            {
                if (crew[i].rosterStatus == ProtoCrewMember.RosterStatus.Dead || crew[i].rosterStatus == ProtoCrewMember.RosterStatus.Missing)
                {
                    names.Add(crew[i].name);
                }
            }
            return names;
        }

        /// <summary>
        /// Ends the report: posts the message, unless the player has switched that off, and writes the log line in any case.
        /// </summary>
        /// <param name="closed">Why the report ends: "rearm" (the crash is over) or an <see cref="EndReason"/>.</param>
        internal void Close(string closed)
        {
            SessionEnded(closed);
            List<string> lost = CrewLost();
            // Nothing broke and the player ended slow motion: there is nothing to report.
            bool harmless = partsLost + jointsBroken + gearBroken + lost.Count == 0 && EndReason.IsPlayersChoice(lastEnd);
            string posted = !Settings.ReportMessages ? "off" : (harmless ? "skipped" : Post(Text(lost)).ToString());
            Log.Info("report: source=" + trigger.Source + " what=" + trigger.What + " speed=" + Fmt.F1(trigger.Compared)
                + " threshold=" + Fmt.F1(trigger.Threshold) + " break=" + Fmt.F1(trigger.BreakSpeed) + " contact=" + Fmt.F1(hardestHit)
                + " lost=" + partsLost + " joints=" + jointsBroken + " gear=" + gearBroken + " parts=" + parts.Count + " sessions=" + Sessions
                + " game=" + Fmt.F1(gameSeconds) + " real=" + Fmt.F1(realSeconds) + " end=" + lastEnd + " closed=" + closed + " posted=" + posted
                + " crew=" + crew.Count + " crewLost=" + lost.Count);
        }

        /// <summary>Puts the message into KSP's list. False when that is not possible.</summary>
        private static bool Post(string text)
        {
            try
            {
                if (MessageSystem.Instance == null)
                {
                    return false;
                }
                MessageSystem.Instance.AddMessage(new MessageSystem.Message(MessageTitle, text, MessageSystemButton.MessageButtonColor.YELLOW,
                    MessageSystemButton.ButtonIcons.ALERT));
                return true;
            }
            catch (Exception e)
            {
                Log.Error("ImpactReport.Post", e);
                return false;
            }
        }

        // ----- The text -----

        /// <summary>The whole message, in the rich text KSP's messages use.</summary>
        private string Text(List<string> lostCrew)
        {
            List<string> lines = new List<string>();
            lines.Add("<b>" + craftName + "</b>");
            lines.Add(Headline());
            lines.Add("");

            if (trigger.Source != HitSource.PartLoss || later.Count > 0)
            {
                lines.Add("<b>Impact</b>");
                AddImpactLines(lines);
                lines.Add("");
            }

            lines.Add("<b>Damage</b>");
            AddFact(lines, "Parts destroyed:", partsLost + " of " + parts.Count);
            if (jointsBroken > 0)
            {
                AddFact(lines, "Joints broken:", jointsBroken.ToString());
            }
            if (gearBroken > 0)
            {
                AddFact(lines, "Gear broken:", gearBroken.ToString());
            }
            // Left out when it would be lower than a speed shown above: contacts of wheels and legs are not counted here.
            // (The margin covers rounding to one decimal.)
            if (hardestHit > 0f && hardestHit + 0.05f >= FastestMeasured())
            {
                AddFact(lines, "Hardest hit:", Fmt.F1(hardestHit) + " m/s (" + hardestHitWith + ")");
            }
            if (crew.Count > 0)
            {
                AddFact(lines, "Kerbals lost:", CrewText(lostCrew));
            }
            lines.Add("");

            lines.Add("<b>Slow motion</b>");
            AddFact(lines, "Game time:", Fmt.F1(gameSeconds) + " s" + (Sessions > 1 ? " in " + Sessions + " slow motions" : ""));
            AddFact(lines, "Real time:", Fmt.F0(realSeconds) + " s, " + EndText(lastEnd));
            return string.Join("\n", lines.ToArray());
        }

        /// <summary>The highest speed of a real hit that started a session, in m/s; 0 when there is none.</summary>
        private float FastestMeasured()
        {
            float fastest = Measured(trigger);
            for (int i = 0; i < later.Count; i++)
            {
                fastest = Mathf.Max(fastest, Measured(later[i].Trigger));
            }
            return fastest;
        }

        /// <summary>The speed of a hit in m/s; 0 for a predicted hit and for a lost part, which have no measured speed.</summary>
        private static float Measured(ImpactEvent impact)
        {
            return impact.Source == HitSource.PartLoss || impact.Predicted ? 0f : impact.Compared;
        }

        /// <summary>The lines under the heading "Impact".</summary>
        private void AddImpactLines(List<string> lines)
        {
            if (trigger.Source != HitSource.PartLoss)
            {
                AddFact(lines, "First:", OwnName(trigger) + " at " + Fmt.F1(trigger.Compared) + " m/s");
                // When the other side would break first, say so.
                AddFact(lines, "Breaks above:", Fmt.F1(trigger.BreakSpeed) + " m/s" + (trigger.Side == "own" ? "" : " (" + NameOfWhat(trigger) + ")"));
            }
            for (int i = 0; i < later.Count && i < MaxLaterImpacts; i++)
            {
                AddFact(lines, Ordinal(i + 2) + " impact:", LaterText(later[i]));
            }
            if (later.Count > MaxLaterImpacts)
            {
                AddFact(lines, "More impacts:", (later.Count - MaxLaterImpacts).ToString());
            }
        }

        /// <summary>One indented line: a yellow label and a value.</summary>
        private static void AddFact(List<string> lines, string label, string value)
        {
            lines.Add(Indent + "<color=" + Yellow + ">" + label + "</color> " + value);
        }

        /// <summary>
        /// The line under the craft's name: what started slow motion. It names the part of your craft and ends with what happened
        /// to it in parentheses.
        /// </summary>
        private string Headline()
        {
            string start = "<color=" + Yellow + "><b>";
            if (trigger.Source == HitSource.PartLoss)
            {
                return start + "Part lost:</b></color> " + NameOfWhat(trigger) + (trigger.Reason != null ? " (" + trigger.Reason + ")" : "");
            }
            if (trigger.Predicted)
            {
                return start + "Impact predicted</b></color> in " + Fmt.F1(trigger.Tti) + " s: " + OwnName(trigger) + HitText(trigger);
            }
            return start + "Impact:</b></color> " + OwnName(trigger) + HitText(trigger);
        }

        /// <summary>
        /// A later impact, for example "- Gull Probe, Small Nose Cone at 14.1 m/s (hit the runway)".
        /// </summary>
        private static string LaterText(LaterImpact impact)
        {
            string craft = impact.Craft.Length > 0 ? impact.Craft + ", " : "";
            if (impact.Trigger.Source == HitSource.PartLoss)
            {
                return craft + "lost " + NameOfWhat(impact.Trigger) + (impact.Trigger.Reason != null ? " (" + impact.Trigger.Reason + ")" : "");
            }
            return craft + OwnName(impact.Trigger) + " at " + Fmt.F1(impact.Trigger.Compared) + " m/s" + HitText(impact.Trigger);
        }

        /// <summary>The name of your craft's part in an impact, as a player reads it.</summary>
        private static string OwnName(ImpactEvent impact)
        {
            return impact.OwnTitle.Length > 0 ? impact.OwnTitle : "your craft";
        }

        /// <summary>
        /// What an impact hit or is going to hit, in parentheses with a space before it: " (hit the water)" or
        /// " (heading for the runway)".
        /// </summary>
        private static string HitText(ImpactEvent impact)
        {
            string what = NameOfWhat(impact);
            return " (" + (impact.Predicted ? "heading for " : "hit ") + Article(what) + what + ")";
        }

        /// <summary>"the " before the surfaces that need it, otherwise nothing.</summary>
        private static string Article(string what)
        {
            return what == "water" || what == "runway" || what == "ground" || what == "launch pad" ? "the " : "";
        }

        /// <summary>What was hit, as a player reads it.</summary>
        private static string NameOfWhat(ImpactEvent impact)
        {
            if (impact.WhatTitle.Length > 0)
            {
                return impact.WhatTitle;
            }
            // Another craft that has no part name here (rule "vessel", or KSP's crash event) is named as it is.
            bool isSurface = impact.Category == HitCategory.Ground || impact.Category == HitCategory.Water;
            return isSurface ? SurfaceName(impact.What, impact.Category == HitCategory.Water || impact.Layer == Layers.Water) : impact.What;
        }

        /// <summary>
        /// A plain word for a surface. KSP's own names are things like "runway_collider", "Section3_Mesh" (a piece of the
        /// runway), "model_launchpad_ground_collider_v46" and "Kerbin Zn1232223332" (a square of terrain).
        /// </summary>
        private static string SurfaceName(string raw, bool water)
        {
            string name = (raw ?? "").ToLowerInvariant();
            if (water || name.Contains("water") || name.Contains("ocean"))
            {
                return "water";
            }
            if (name.Contains("runway") || (name.StartsWith("section") && name.EndsWith("_mesh")))
            {
                return "runway";
            }
            return name.Contains("launchpad") || name.Contains("launch pad") ? "launch pad" : "ground";
        }

        /// <summary>"none", or the names.</summary>
        private static string CrewText(List<string> names)
        {
            if (names.Count == 0)
            {
                return "none";
            }
            int shown = Math.Min(names.Count, MaxCrewNames);
            string text = string.Join(", ", names.GetRange(0, shown).ToArray());
            return names.Count > shown ? text + " and " + (names.Count - shown) + " more" : text;
        }

        /// <summary>Who or what ended the last session, in plain words.</summary>
        private static string EndText(string reason)
        {
            switch (reason)
            {
                case EndReason.BackToNormal: return "ended by you";
                case EndReason.RailsWarp: return "ended by time warp";
                case EndReason.SetChanged: return "ended by a warp set change";
                case EndReason.Scene:
                case EndReason.Destroyed: return "ended by a scene change";
                case EndReason.Disabled: return "ended when the mod was switched off";
                case EndReason.Auto: return "ended by itself";
                default: return "ended (" + reason + ")";
            }
        }

        /// <summary>2 gives "2nd", 3 gives "3rd", 4 gives "4th". Never called with 1.</summary>
        private static string Ordinal(int n)
        {
            return n == 2 ? "2nd" : (n == 3 ? "3rd" : n + "th");
        }
    }
}
