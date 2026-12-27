using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

namespace SlowMoImpacts
{
    /// <summary>
    /// Keeps the joints between parts as strong in slow motion as they are at normal speed.
    ///
    /// The problem: KSP makes the physics step 0.02 s times the game speed, so at 0.05x a step is 20 times shorter. A collision
    /// gives a joint about the same push in one step whatever the speed, and Unity reads the joint's force as push divided by
    /// step length. The same bump therefore looks 20 times stronger to Unity, and joints snap that would have held at normal
    /// speed. In tests, joints started to break once the game was slower than about 0.13x, even in debris that only lay there;
    /// with this class none broke in the first moments of 19 sessions.
    ///
    /// How: while the physics step is short, the break force and break torque of every joint are multiplied by "normal step /
    /// current step" (1 at normal speed, 20 at 0.05x). This covers KSP's part joints, struts and joints added by other mods, on
    /// every craft nearby. Unlike the other helpers it runs on after the session, until the step is normal again: when a player
    /// ends slow motion, KSP takes about 3 real seconds to return to 1x.
    ///
    /// KSP's crash tolerance is not touched, so parts that hit something too fast break as always. It can be switched off with
    /// the settings-file key jointScale in case another mod clashes with it.
    /// </summary>
    internal static class JointScale
    {
        /// <summary>KSP's physics step at normal speed, in seconds.</summary>
        internal const float BaseStep = 0.02f;

        /// <summary>The slowest game speed is 0.05x (factor 20); this leaves a little room above it.</summary>
        internal const float MaxFactor = 25f;

        /// <summary>Physics steps between two searches for new joints.</summary>
        private const int RescanSteps = 10;

        /// <summary>Relative changes of the factor smaller than this are not written to the joints.</summary>
        private const float Epsilon = 0.001f;

        /// <summary>What is remembered about one joint.</summary>
        private struct Saved
        {
            /// <summary>The joint's own break force: the one it had first, or one that other code has set since.</summary>
            internal float Force;

            /// <summary>The joint's own break torque.</summary>
            internal float Torque;

            /// <summary>
            /// The break force this class wrote last. A different value on the joint means that other code changed it.
            /// </summary>
            internal float SetForce;

            /// <summary>The break torque this class wrote last.</summary>
            internal float SetTorque;

            /// <summary>This class has written to the joint at least once.</summary>
            internal bool Written;
        }

        /// <summary>The scaling is running.</summary>
        private static bool active;

        /// <summary>The factor the joints hold now.</summary>
        private static float applied = 1f;

        /// <summary>The factor that fitted the previous physics step.</summary>
        private static float lastFactor = 1f;

        /// <summary>Physics steps since the last search for new joints.</summary>
        private static int sinceScan;

        /// <summary>Every joint found since the start.</summary>
        private static readonly Dictionary<Joint, Saved> saved = new Dictionary<Joint, Saved>();

        /// <summary>Reused list for the joints of one part.</summary>
        private static readonly List<Joint> found = new List<Joint>();

        /// <summary>Reused list of the keys of <see cref="saved"/>.</summary>
        private static readonly List<Joint> keys = new List<Joint>();

        // The rest is only for the log.

        /// <summary>Physics steps since the start.</summary>
        private static int steps;

        /// <summary>How often other code had changed a joint.</summary>
        private static int others;

        /// <summary>The largest number of craft seen in one search.</summary>
        private static int maxVessels;

        /// <summary>The largest factor used.</summary>
        private static float maxFactor = 1f;

        /// <summary>Time spent, in Stopwatch ticks.</summary>
        private static long ticks;

        /// <summary>The slowest step, in Stopwatch ticks.</summary>
        private static long maxTicks;

        /// <summary>The factor the joints hold now, 1 when not running (for the diagnostic log lines).</summary>
        internal static float Applied
        {
            get { return active ? applied : 1f; }
        }

        /// <summary>
        /// A slow-motion session has started. When the step is still short from the session before, the values remembered then
        /// stay: the joints hold scaled values now, which must not be mistaken for their own.
        /// </summary>
        internal static void Begin()
        {
            if (!Settings.JointScaleOn)
            {
                Log.Info("jointscale: skipped reason=off");
                return;
            }
            bool goesOn = active;
            if (!goesOn)
            {
                active = true;
                applied = 1f;
                lastFactor = FactorNow();
                sinceScan = 0;
                saved.Clear();
                steps = 0;
                others = 0;
                maxVessels = 0;
                maxFactor = 1f;
                ticks = 0;
                maxTicks = 0;
            }
            Scan();
            Apply(NextFactor());
            Log.Info("jointscale: " + (goesOn ? "continued" : "on") + " factor=" + Fmt.F2(applied) + " count=" + saved.Count
                + " vessels=" + maxVessels);
        }

        /// <summary>Call on every physics step, after the ramp step, also between sessions.</summary>
        internal static void Step()
        {
            if (!active)
            {
                return;
            }
            long started = Stopwatch.GetTimestamp();
            if (!WarpControl.InSession && FactorNow() <= 1f + Epsilon && lastFactor <= 1f + Epsilon)
            {
                Stop("normal step");
                return;
            }
            steps++;
            sinceScan++;
            if (sinceScan >= RescanSteps)
            {
                sinceScan = 0;
                Scan();
            }
            Apply(NextFactor());
            long spent = Stopwatch.GetTimestamp() - started;
            ticks += spent;
            maxTicks = Math.Max(maxTicks, spent);
        }

        /// <summary>
        /// Gives every joint its own values back, except where other code has changed them since: that change stays.
        /// </summary>
        internal static void Stop(string reason)
        {
            if (!active)
            {
                return;
            }
            active = false;
            int restored = 0;
            foreach (KeyValuePair<Joint, Saved> pair in saved)
            {
                Joint joint = pair.Key;
                Saved s = pair.Value;
                if (joint == null || !s.Written)
                {
                    continue;
                }
                if (ChangedByOthers(joint, s))
                {
                    others++;
                    continue;
                }
                joint.breakForce = s.Force;
                joint.breakTorque = s.Torque;
                restored++;
            }
            double tickMs = 1000.0 / Stopwatch.Frequency;
            double average = steps > 0 ? ticks * tickMs / steps : 0.0;
            Log.Info("jointscale: off reason=" + reason + " steps=" + steps + " count=" + saved.Count + " restored=" + restored
                + " others=" + others + " maxFactor=" + Fmt.F2(maxFactor) + " avgMs=" + Fmt.F3(average) + " maxMs=" + Fmt.F3(maxTicks * tickMs));
            saved.Clear();
        }

        /// <summary>Normal step divided by the current step, from 1 to <see cref="MaxFactor"/>.</summary>
        private static float FactorNow()
        {
            float step = Time.fixedDeltaTime;
            return step > 0f ? Mathf.Clamp(BaseStep / step, 1f, MaxFactor) : 1f;
        }

        /// <summary>
        /// The factor for this step: the larger of the current and the previous one. It is not known whether Unity already uses a
        /// step length that was set during this step, and this way the joints are never too weak.
        /// </summary>
        private static float NextFactor()
        {
            float now = FactorNow();
            float factor = Mathf.Max(now, lastFactor);
            lastFactor = now;
            maxFactor = Mathf.Max(maxFactor, factor);
            return factor;
        }

        /// <summary>Looks for joints that are not remembered yet, on the parts of every craft nearby.</summary>
        private static void Scan()
        {
            List<Vessel> loaded = FlightGlobals.VesselsLoaded;
            int vessels = 0;
            for (int i = 0; loaded != null && i < loaded.Count; i++)
            {
                if (!KspHelpers.IsInPhysics(loaded[i]))
                {
                    continue;
                }
                vessels++;
                List<Part> parts = loaded[i].parts;
                for (int k = 0; k < parts.Count; k++)
                {
                    if (parts[k] == null || parts[k].gameObject == null)
                    {
                        continue;
                    }
                    found.Clear();
                    parts[k].gameObject.GetComponents<Joint>(found);
                    for (int n = 0; n < found.Count; n++)
                    {
                        Joint joint = found[n];
                        if (joint != null && !saved.ContainsKey(joint))
                        {
                            saved[joint] = new Saved { Force = joint.breakForce, Torque = joint.breakTorque };
                        }
                    }
                }
            }
            found.Clear();
            maxVessels = Mathf.Max(maxVessels, vessels);
        }

        /// <summary>Writes "own value x factor" to every remembered joint that does not hold it yet.</summary>
        private static void Apply(float factor)
        {
            bool newFactor = Mathf.Abs(factor - applied) > Epsilon * applied;
            if (newFactor)
            {
                applied = factor;
            }
            // A Dictionary must not be written to while it is being enumerated, so the loop goes over a copy of its keys.
            keys.Clear();
            keys.AddRange(saved.Keys);
            for (int i = 0; i < keys.Count; i++)
            {
                Joint joint = keys[i];
                if (joint == null)
                {
                    continue; // broken or destroyed
                }
                Saved s = saved[joint];
                if (s.Written && ChangedByOthers(joint, s))
                {
                    // KSP or another mod wants another strength: take that as the joint's own from now on.
                    s.Force = joint.breakForce;
                    s.Torque = joint.breakTorque;
                    others++;
                }
                else if (s.Written && !newFactor)
                {
                    continue;
                }
                s.SetForce = s.Force * applied;
                s.SetTorque = s.Torque * applied;
                s.Written = true;
                joint.breakForce = s.SetForce;
                joint.breakTorque = s.SetTorque;
                saved[joint] = s;
            }
            keys.Clear();
        }

        /// <summary>The joint no longer holds what this class wrote.</summary>
        private static bool ChangedByOthers(Joint joint, Saved s)
        {
            return joint.breakForce != s.SetForce || joint.breakTorque != s.SetTorque;
        }
    }
}
