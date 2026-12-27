using System.Collections.Generic;
using UnityEngine;

namespace SlowMoImpacts
{
    /// <summary>
    /// Keeps overlapping pieces from being thrown apart during slow motion ("Limit overlap push" in the settings window).
    ///
    /// The problem: in slow motion each physics step covers much less game time (1 ms at 0.05x instead of 20 ms). When two bodies
    /// overlap, which is common in wreckage, Unity pushes them apart within a few steps, and the shorter the step, the higher the
    /// speed that takes. Unity caps that speed per body with Rigidbody.maxDepenetrationVelocity, but KSP leaves the cap at "none"
    /// (1E+32). In tests, debris resting 170 m away exploded (about 80 parts) when slow motion started for something else; with
    /// this limit 0 to 20 parts did.
    ///
    /// During a session this class lowers the cap on every part of every craft nearby, because slow motion slows them all. The
    /// old values are put back afterwards. Real hits are not affected: KSP judges those by the speed before Unity separates the
    /// bodies.
    /// </summary>
    internal static class PushLimit
    {
        /// <summary>
        /// The cap in m/s. It is below the crash tolerance of almost every part (6 and more), so the push alone cannot break one.
        /// </summary>
        internal const float Limit = 3f;

        /// <summary>The limit is in force.</summary>
        internal static bool Active { get; private set; }

        /// <summary>Physics steps since it started (for the log).</summary>
        private static int steps;

        /// <summary>The value the bodies had before, "mixed" when they differed (for the log).</summary>
        private static string before = "";

        /// <summary>Every body seen since the start, with its own value.</summary>
        private static readonly Dictionary<Rigidbody, float> saved = new Dictionary<Rigidbody, float>();

        /// <summary>A slow-motion session has started.</summary>
        internal static void Begin()
        {
            Stop("new session");
            if (!Settings.PushLimitOn)
            {
                Log.Info("push: skipped reason=off");
                return;
            }
            Active = true;
            steps = 0;
            before = "";
            Apply();
            Log.Info("push: on limit=" + Fmt.Short(Limit) + " bodies=" + saved.Count + " before=" + (before.Length > 0 ? before : "none"));
        }

        /// <summary>
        /// Call on every physics step. Includes craft that came into range and ends the limit with the session.
        /// </summary>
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
            Apply();
        }

        /// <summary>Puts back every value, on the bodies that still exist. Does nothing when the limit is not in force.</summary>
        internal static void Stop(string reason)
        {
            if (!Active)
            {
                return;
            }
            Active = false;
            int restored = 0;
            foreach (KeyValuePair<Rigidbody, float> pair in saved)
            {
                if (pair.Key != null)
                {
                    pair.Key.maxDepenetrationVelocity = pair.Value;
                    restored++;
                }
            }
            Log.Info("push: off reason=" + reason + " steps=" + steps + " bodies=" + saved.Count + " restored=" + restored);
            saved.Clear();
        }

        /// <summary>Limits every body that has not been seen yet.</summary>
        private static void Apply()
        {
            List<Vessel> loaded = FlightGlobals.VesselsLoaded;
            for (int i = 0; loaded != null && i < loaded.Count; i++)
            {
                if (!KspHelpers.IsInPhysics(loaded[i]))
                {
                    continue;
                }
                List<Part> parts = loaded[i].parts;
                for (int j = 0; j < parts.Count; j++)
                {
                    Rigidbody body = parts[j] != null ? parts[j].rb : null;
                    if (body == null || saved.ContainsKey(body))
                    {
                        continue;
                    }
                    float old = body.maxDepenetrationVelocity;
                    saved[body] = old;
                    NoteBefore(Fmt.ShortOrExponent(old));
                    if (old > Limit)
                    {
                        body.maxDepenetrationVelocity = Limit;
                    }
                }
            }
        }

        /// <summary>Keeps <see cref="before"/> up to date with one more old value.</summary>
        private static void NoteBefore(string value)
        {
            if (before.Length == 0)
            {
                before = value;
            }
            else if (before != value)
            {
                before = "mixed";
            }
        }
    }
}
