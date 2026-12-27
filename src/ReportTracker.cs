using System.Collections.Generic;
using UnityEngine;

namespace SlowMoImpacts
{
    /// <summary>How something was lost. The texts appear in the log.</summary>
    internal static class LossCause
    {
        /// <summary>A part was destroyed.</summary>
        internal const string Die = "die";

        /// <summary>A joint between two parts broke.</summary>
        internal const string Joint = "joint";

        /// <summary>A landing gear or wheel was damaged.</summary>
        internal const string Gear = "gear";
    }

    /// <summary>A part that was destroyed a moment ago.</summary>
    internal struct DeadPart
    {
        /// <summary>KSP's flightID of the part.</summary>
        internal uint FlightId;

        /// <summary>Who was in it; may be null.</summary>
        internal List<ProtoCrewMember> Crew;

        /// <summary>Real time when it was destroyed.</summary>
        internal float DiedAt;
    }

    /// <summary>
    /// Keeps the report of the crash that is going on, if there is one, and decides when it starts and ends. One per flight
    /// scene, owned by the controller.
    ///
    /// The life of a report:
    /// 1. It opens with the first slow-motion session of a crash.
    /// 2. It stays open while the mod waits to re-arm. A harder hit in that time adds a session to it.
    /// 3. When the mod has re-armed, the report is "pending": the pieces may still be flying. A new session for one of them joins
    /// it.
    /// 4. It closes, and the player gets the message, when all pieces have come to rest, or after
    /// <see cref="MaxPendingSeconds"/>. A scene change, switching the mod off or a session of another craft closes it earlier.
    /// </summary>
    internal sealed class ReportTracker
    {
        /// <summary>
        /// "Closed because the crash is over", for the log. The other reasons are those of <see cref="EndReason"/>.
        /// </summary>
        internal const string CrashOver = "rearm";

        /// <summary>A pending report waits at least this many real seconds, as a piece may bounce.</summary>
        private const float MinPendingSeconds = 5f;

        /// <summary>A pending report waits at most this many real seconds: a piece can roll or glide for a minute.</summary>
        private const float MaxPendingSeconds = 20f;

        /// <summary>Real seconds between two looks at the pieces.</summary>
        private const float RestCheckEvery = 0.25f;

        /// <summary>A piece slower than this many m/s is at rest.</summary>
        private const float RestSpeed = 1f;

        /// <summary>At most this many moving pieces are named in the log.</summary>
        private const int MaxMovingNames = 4;

        /// <summary>A destroyed part is remembered for this many real seconds.</summary>
        private const float DeadPartSeconds = 0.5f;

        /// <summary>Parts of the active craft that were destroyed in the last moments, oldest first.</summary>
        private readonly List<DeadPart> deadParts = new List<DeadPart>();

        /// <summary>Real time since when the open report is pending; -1 when it is not.</summary>
        private float pendingSince = -1f;

        /// <summary>Real time of the next look at the pieces.</summary>
        private float nextRestCheck;

        /// <summary>The open report, or null.</summary>
        internal ImpactReport Open { get; private set; }

        /// <summary>The open report waits for the pieces to come to rest.</summary>
        private bool IsPending
        {
            get { return Open != null && pendingSince >= 0f; }
        }

        /// <summary>The part belongs to the crash that is going on.</summary>
        internal bool Owns(Part part)
        {
            return Open != null && Open.Owns(part);
        }

        /// <summary>A crash is going on and none of its pieces moves (any more).</summary>
        internal bool PiecesAtRest
        {
            get
            {
                string ignored;
                return Open != null && MovingPieces(out ignored) == 0;
            }
        }

        // ----- Parts that were just destroyed -----

        /// <summary>
        /// Call when a part of the active craft is about to be destroyed. KSP reports a crash only after the part has exploded
        /// and left the craft; by then this memory is the only thing that still connects the two.
        /// </summary>
        internal void RememberDeadPart(Part part)
        {
            ForgetOldDeadParts();
            deadParts.Add(new DeadPart
            {
                FlightId = part.flightID,
                // A copy, because KSP may empty the part's own list. It can also be missing.
                Crew = part.protoModuleCrew != null ? new List<ProtoCrewMember>(part.protoModuleCrew) : null,
                DiedAt = Time.realtimeSinceStartup
            });
        }

        /// <summary>The active craft has lost this part in the last moments.</summary>
        internal bool HasJustDied(Part part)
        {
            ForgetOldDeadParts();
            for (int i = 0; i < deadParts.Count; i++)
            {
                if (deadParts[i].FlightId == part.flightID)
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>The active craft has lost some part in the last moments.</summary>
        internal bool AnyJustDied
        {
            get
            {
                ForgetOldDeadParts();
                return deadParts.Count > 0;
            }
        }

        /// <summary>Drops the parts that were destroyed too long ago.</summary>
        private void ForgetOldDeadParts()
        {
            float oldest = Time.realtimeSinceStartup - DeadPartSeconds;
            int old = 0;
            while (old < deadParts.Count && deadParts[old].DiedAt < oldest)
            {
                old++;
            }
            deadParts.RemoveRange(0, old);
        }

        // ----- The life of a report -----

        /// <summary>
        /// A slow-motion session has started: opens a report, or adds the session to the open one when it is about the same
        /// crash.
        /// </summary>
        internal void SessionStarted(Vessel vessel, ImpactEvent impact)
        {
            ForgetOldDeadParts();
            if (IsPending && !IsPieceOfOpenReport(vessel))
            {
                Close(CrashOver); // another craft has crashed meanwhile
            }
            if (Open == null)
            {
                Open = new ImpactReport(vessel, impact, deadParts);
            }
            else
            {
                if (IsPending)
                {
                    Log.Info("report: merged sessions=" + (Open.Sessions + 1));
                }
                Open.AddSession(vessel, impact);
            }
            pendingSince = -1f;
        }

        /// <summary>The craft holds parts of the crash that is going on, or did until a moment ago.</summary>
        private bool IsPieceOfOpenReport(Vessel vessel)
        {
            for (int i = 0; i < deadParts.Count; i++)
            {
                if (Open.Owns(deadParts[i].FlightId))
                {
                    return true;
                }
            }
            return Open.OwnsAny(vessel);
        }

        /// <summary>The slow-motion session has ended. The report stays open.</summary>
        internal void SessionEnded(string reason)
        {
            if (Open != null)
            {
                Open.SessionEnded(reason);
            }
        }

        /// <summary>The mod has re-armed: from now on the report only waits for the pieces.</summary>
        internal void Rearmed()
        {
            if (Open == null || IsPending)
            {
                return; // already waiting: do not start its time again
            }
            pendingSince = Time.realtimeSinceStartup;
            nextRestCheck = pendingSince + MinPendingSeconds;
            Log.Info("report: pending until rest, at most " + Fmt.F1(MaxPendingSeconds) + " s");
        }

        /// <summary>Call once per frame between sessions: closes a pending report when its time has come.</summary>
        internal void Step()
        {
            if (!IsPending)
            {
                return;
            }
            float now = Time.realtimeSinceStartup;
            float waited = now - pendingSince;
            if (waited >= MaxPendingSeconds)
            {
                string names;
                int moving = MovingPieces(out names);
                Log.Info("report: rest cap reached moving=" + moving + " after=" + Fmt.F1(waited) + " s pieces=" + names);
                Close(CrashOver);
            }
            else if (now >= nextRestCheck)
            {
                nextRestCheck = now + RestCheckEvery;
                string ignored;
                if (MovingPieces(out ignored) == 0)
                {
                    Log.Info("report: rest after=" + Fmt.F1(waited) + " s");
                    Close(CrashOver);
                }
            }
        }

        /// <summary>Ends the open report, if there is one, and posts its message.</summary>
        internal void Close(string reason)
        {
            if (Open == null)
            {
                return;
            }
            if (IsPending && reason != CrashOver)
            {
                string names;
                int moving = MovingPieces(out names);
                if (moving > 0)
                {
                    Log.Info("report: still moving at close moving=" + moving + " after=" + Fmt.F1(Time.realtimeSinceStartup - pendingSince)
                        + " s pieces=" + names);
                }
            }
            // Forgotten first, so an error while closing cannot leave a report open for ever.
            ImpactReport report = Open;
            Open = null;
            pendingSince = -1f;
            report.Close(reason);
        }

        /// <summary>Counts the pieces of the crash that still move.</summary>
        /// <param name="names">
        /// Some of them as "name@speed", separated by semicolons, for the log; "none" when nothing moves.
        /// </param>
        private int MovingPieces(out string names)
        {
            names = "";
            int moving = 0;
            List<Vessel> loaded = FlightGlobals.VesselsLoaded;
            for (int i = 0; loaded != null && i < loaded.Count; i++)
            {
                Vessel vessel = loaded[i];
                if (!KspHelpers.IsInPhysics(vessel) || vessel.srfSpeed < RestSpeed || !Open.OwnsAny(vessel))
                {
                    continue;
                }
                moving++;
                if (moving <= MaxMovingNames)
                {
                    names += (moving > 1 ? ";" : "") + vessel.vesselName + "@" + Fmt.F1((float)vessel.srfSpeed);
                }
            }
            if (moving == 0)
            {
                names = "none";
            }
            else if (moving > MaxMovingNames)
            {
                names += ";+" + (moving - MaxMovingNames);
            }
            return moving;
        }
    }
}
