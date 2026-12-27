using System.Collections.Generic;
using System.Reflection;

namespace SlowMoImpacts
{
    /// <summary>
    /// Protects the craft for the short moment in which slow motion starts before a predicted hit.
    ///
    /// The problem: while the game speed ramps down, the physics steps get up to 20 times shorter, and overlapping pieces of an
    /// already damaged craft can be pushed into each other at speeds KSP takes for a crash. Without this guard, 3 of 3 crash
    /// remnants broke up in the air within 0.02 game seconds; with it, 5 of 5 stayed whole until they reached the ground.
    ///
    /// How: KSP ignores its own collision damage for a vessel while the private counter Vessel.ignoreCollisionsFrames is above 0
    /// (it uses this itself after placing a vessel on the ground) and lowers it by one per physics step. The guard keeps the
    /// counter above 0 for every piece of the crashing craft, during the ramp and a few steps after it.
    ///
    /// It only runs for predicted hits that are far enough away, so it can never hide a real one. It can be switched off with the
    /// settings-file key rampGuard in case another mod clashes with it.
    /// </summary>
    internal static class RampGuard
    {
        /// <summary>
        /// The predicted hit must be at least this many game seconds away. The guard ends about 0.09 game seconds after the
        /// start, so this leaves a margin of two.
        /// </summary>
        internal const float MinTti = 0.2f;

        /// <summary>Physics steps the guard goes on after the ramp has reached the slowest speed.</summary>
        internal const int ExtraSteps = 10;

        /// <summary>
        /// The value the counter is held at. KSP counts it down, so after the guard ends it lasts this many steps at most.
        /// </summary>
        private const int Hold = 3;

        /// <summary>KSP's counter, or null when not found.</summary>
        private static FieldInfo field;

        /// <summary>The field has been searched for (once per game run).</summary>
        private static bool lookedUp;

        /// <summary>The report of the crash, which knows the parts that belong to it.</summary>
        private static ImpactReport incident;

        /// <summary>Physics steps guarded so far (for the log).</summary>
        private static int steps;

        /// <summary>Steps left after the end of the ramp.</summary>
        private static int extraLeft;

        /// <summary>The largest number of vessels guarded at once (for the log).</summary>
        private static int maxVessels;

        /// <summary>The guard is running.</summary>
        internal static bool Active { get; private set; }

        /// <summary>A slow-motion session has started: guard its craft, or log why not.</summary>
        internal static void Begin(ImpactEvent impact, ImpactReport report)
        {
            Stop("new session");
            string skip = ReasonToSkip(impact);
            if (skip.Length > 0)
            {
                Log.Info("guard: skipped reason=" + skip + " tti=" + Fmt.F2(impact.Tti));
                return;
            }
            Active = true;
            steps = 0;
            extraLeft = ExtraSteps;
            incident = report;
            maxVessels = Apply();
            Log.Info("guard: on tti=" + Fmt.F2(impact.Tti) + " vessels=" + maxVessels + " extraSteps=" + ExtraSteps);
        }

        /// <summary>Why this session is not guarded, or "" when it is.</summary>
        private static string ReasonToSkip(ImpactEvent impact)
        {
            if (!Settings.RampGuardOn)
            {
                return "off";
            }
            if (!impact.Predicted)
            {
                // The crash is already happening: KSP's damage is real.
                return impact.Source == HitSource.PartLoss ? "partloss" : "contact";
            }
            if (impact.Tti < MinTti)
            {
                return "tti";
            }
            return FindField() ? "" : "field";
        }

        /// <summary>Call on every physics step, right after the ramp step.</summary>
        internal static void Step()
        {
            if (!Active)
            {
                return;
            }
            if (!WarpControl.InSession)
            {
                Stop("session ended");
                return;
            }
            steps++;
            if (!WarpControl.Ramping)
            {
                extraLeft--;
                if (extraLeft < 0)
                {
                    Stop("done");
                    return;
                }
            }
            int vessels = Apply();
            if (vessels > maxVessels)
            {
                maxVessels = vessels;
            }
        }

        /// <summary>Ends the guard. Nothing has to be put back: KSP counts the counter down to 0 by itself.</summary>
        internal static void Stop(string reason)
        {
            if (!Active)
            {
                return;
            }
            Active = false;
            incident = null;
            Log.Info("guard: off reason=" + reason + " steps=" + steps + " vessels=" + maxVessels);
            Diag.Spin(FlightGlobals.ActiveVessel, "guard off");
        }

        /// <summary>Finds KSP's private counter by name (reflection). False when this KSP version has no such field.</summary>
        private static bool FindField()
        {
            if (!lookedUp)
            {
                lookedUp = true;
                field = typeof(Vessel).GetField("ignoreCollisionsFrames", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (field == null || field.FieldType != typeof(int))
                {
                    field = null;
                    Log.Info("guard: field ignoreCollisionsFrames not found in Vessel");
                }
            }
            return field != null;
        }

        /// <summary>Holds the counter for every loaded piece of the crashing craft. Returns the number of pieces.</summary>
        private static int Apply()
        {
            List<Vessel> loaded = FlightGlobals.VesselsLoaded;
            int count = 0;
            for (int i = 0; loaded != null && i < loaded.Count; i++)
            {
                Vessel vessel = loaded[i];
                if (!KspHelpers.IsInPhysics(vessel) || !incident.OwnsAny(vessel))
                {
                    continue;
                }
                if ((int)field.GetValue(vessel) < Hold)
                {
                    field.SetValue(vessel, Hold);
                }
                count++;
            }
            return count;
        }
    }
}
