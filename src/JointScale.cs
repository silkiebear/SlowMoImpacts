using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using UnityEngine;

namespace SlowMoImpacts
{
    // Joint scale (spec S4.12, NEW 0.3.7.1, tier 3g; owner 19 Dec 2026 after 3f2 chose option A10b1: "this one"). K from 3f2: with the
    // ramp of factor 0.8 the joints of a resting debris pile still snapped under a kerbal's slow motion (78 joints at 0.067 to
    // 0.071 game s, while the game speed went from 0.134x to 0.086x; push limit on), and a tumbling rover lost 4 light parts by
    // joint breaks at 0.067 to 0.074 game s (0.134x to 0.055x) before its own loose pieces hit it. Hypothesis H4 (I 75): KSP makes the
    // physics step 0.02 s times the game speed (K: TimeWarp.updateRate, Time.fixedDeltaTime = 0.02f * Time.timeScale), and Unity reads
    // a joint's force as the push of one step divided by the step length; a collision or an overlap correction hands about the same
    // push to a joint in one step at any speed, so the force Unity compares with Joint.breakForce grows as 1 / game speed (12 times at
    // 0.086x), while a steady load such as gravity does not. So joints break once the game is slow enough, whatever the ramp.
    // DESIGN: from every session start until the physics step is back to its normal 0.02 s (also through KSP's own blend back to 1x
    // after "x" or "/", which ends the session at once but takes about 3 real s), the break force and break torque of every Unity
    // joint (UnityEngine.Joint: KSP's part joints, struts and other mods' extra joints alike) on every part of every loaded, unpacked
    // vessel are multiplied by Factor = 0.02 / Time.fixedDeltaTime (1 at 1x, 20 at 0.05x, at most MaxFactor), so a hit or an overlap
    // pushes a joint as hard, compared with its strength, as at normal speed. Every value it changes is remembered and put back
    // when the step is normal again or the scene ends. A value someone else changed in the meantime (KSP, another mod) becomes the
    // new original and is scaled from then on; at the end it is left as that other code set it ("others=" counts these). It does not
    // touch KSP's crash tolerance, so a part that hits something too fast still breaks as before. Settings-file key jointScale
    // (Settings.JointScaleOn, default True) is the escape hatch, like rampGuard. Lines L53, L54.
    internal static class JointScale
    {
        internal const float BaseStep = 0.02f;   // s; KSP's physics step at 1x (K, TimeWarp.updateRate)
        internal const float MaxFactor = 25f;    // the slowest step is 0.05x (factor 20); a little room above it
        private const int RescanSteps = 10;      // physics steps between two searches for new joints
        private const float Epsilon = 0.001f;

        private struct Saved
        {
            internal float Force;      // the original break force (or the value another code set since)
            internal float Torque;
            internal float SetForce;   // what this class wrote last
            internal float SetTorque;
            internal bool Written;
        }

        private static bool active;
        private static int steps;
        private static int others;
        private static int vesselsSeen;
        private static float applied = 1f;       // the factor the joints hold now
        private static float lastRaw = 1f;       // the factor of the previous physics step
        private static float maxFactor = 1f;
        private static int sinceScan;
        private static long ticks;
        private static long maxTicks;
        private static readonly Dictionary<Joint, Saved> saved = new Dictionary<Joint, Saved>();
        private static readonly List<Joint> found = new List<Joint>();
        private static readonly List<Joint> keys = new List<Joint>();

        internal static bool Active
        {
            get { return active; }
        }

        // The factor the joints hold now (1 when not active); diagnostic lines (spec S11) log it as jscale=.
        internal static float Applied
        {
            get { return active ? applied : 1f; }
        }

        // A session started (spec S4.1). One line L53 per session start.
        internal static void Begin()
        {
            if (!Settings.JointScaleOn)
            {
                Log.Info("jointscale: skipped reason=off");
                return;
            }
            if (active)
            {
                // Still active from the session before (the step is not normal yet): keep every remembered value.
                Scan();
                Apply(Current());
                Log.Info("jointscale: continued factor=" + F2(applied) + " count=" + saved.Count + " vessels=" + vesselsSeen);
                return;
            }
            active = true;
            steps = 0;
            others = 0;
            maxFactor = 1f;
            applied = 1f;
            lastRaw = Raw();
            sinceScan = 0;
            ticks = 0;
            maxTicks = 0;
            saved.Clear();
            Scan();
            Apply(Current());
            Log.Info("jointscale: on factor=" + F2(applied) + " count=" + saved.Count + " vessels=" + vesselsSeen);
        }

        // Every physics step, after the ramp step, the ramp guard and the push limit; also after the session has ended, until the
        // step is normal again.
        internal static void Step()
        {
            if (!active)
            {
                return;
            }
            long t0 = Stopwatch.GetTimestamp();
            float raw = Raw();
            if (!WarpControl.InSession && raw <= 1f + Epsilon && lastRaw <= 1f + Epsilon)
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
            Apply(Current());
            long dt = Stopwatch.GetTimestamp() - t0;
            ticks += dt;
            if (dt > maxTicks)
            {
                maxTicks = dt;
            }
        }

        // Line L54. Puts back every value it wrote that nobody changed since.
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
                Joint j = pair.Key;
                Saved s = pair.Value;
                if (j == null || !s.Written)
                {
                    continue;
                }
                if (j.breakForce == s.SetForce && j.breakTorque == s.SetTorque)
                {
                    j.breakForce = s.Force;
                    j.breakTorque = s.Torque;
                    restored++;
                }
                else
                {
                    others++;
                }
            }
            int count = saved.Count;
            saved.Clear();
            double tickMs = 1000.0 / Stopwatch.Frequency;
            double avg = steps > 0 ? ticks * tickMs / steps : 0.0;
            Log.Info("jointscale: off reason=" + reason + " steps=" + steps + " count=" + count + " restored=" + restored + " others=" + others
                + " maxFactor=" + F2(maxFactor) + " avgMs=" + Ms(avg) + " maxMs=" + Ms(maxTicks * tickMs));
            applied = 1f;
        }

        // 0.02 / the physics step, 1 to MaxFactor.
        private static float Raw()
        {
            float dt = Time.fixedDeltaTime;
            if (dt <= 0f)
            {
                return 1f;
            }
            return Mathf.Clamp(BaseStep / dt, 1f, MaxFactor);
        }

        // The larger of this step's and the previous step's factor: whether Unity uses the step length set during this
        // FixedUpdate or the one before is not known (I 50), so the joints are never weaker than at normal speed.
        private static float Current()
        {
            float raw = Raw();
            float f = Mathf.Max(raw, lastRaw);
            lastRaw = raw;
            if (f > maxFactor)
            {
                maxFactor = f;
            }
            return f;
        }

        // Every Unity joint on the parts of loaded, unpacked vessels that is not remembered yet.
        private static void Scan()
        {
            List<Vessel> loaded = FlightGlobals.VesselsLoaded;
            if (loaded == null)
            {
                return;
            }
            int vessels = 0;
            for (int i = 0; i < loaded.Count; i++)
            {
                Vessel v = loaded[i];
                if (v == null || !v.loaded || v.packed || v.parts == null)
                {
                    continue;
                }
                vessels++;
                for (int k = 0; k < v.parts.Count; k++)
                {
                    Part p = v.parts[k];
                    if (p == null || p.gameObject == null)
                    {
                        continue;
                    }
                    found.Clear();
                    p.gameObject.GetComponents<Joint>(found);
                    for (int n = 0; n < found.Count; n++)
                    {
                        Joint j = found[n];
                        if (j == null || saved.ContainsKey(j))
                        {
                            continue;
                        }
                        Saved s;
                        s.Force = j.breakForce;
                        s.Torque = j.breakTorque;
                        s.SetForce = s.Force;
                        s.SetTorque = s.Torque;
                        s.Written = false;
                        saved[j] = s;
                    }
                }
            }
            found.Clear();
            if (vessels > vesselsSeen)
            {
                vesselsSeen = vessels;
            }
        }

        // Writes factor x original to every remembered joint whose value is not that already.
        private static void Apply(float factor)
        {
            bool changed = Mathf.Abs(factor - applied) > Epsilon * applied;
            applied = factor;
            keys.Clear();
            keys.AddRange(saved.Keys);
            for (int i = 0; i < keys.Count; i++)
            {
                Joint j = keys[i];
                if (j == null)
                {
                    continue; // broken or destroyed; Unity removed it
                }
                Saved s = saved[j];
                if (s.Written && (j.breakForce != s.SetForce || j.breakTorque != s.SetTorque))
                {
                    // Someone else changed it: that value is the new original.
                    s.Force = j.breakForce;
                    s.Torque = j.breakTorque;
                    others++;
                }
                else if (s.Written && !changed)
                {
                    continue;
                }
                s.SetForce = s.Force * factor;
                s.SetTorque = s.Torque * factor;
                j.breakForce = s.SetForce;
                j.breakTorque = s.SetTorque;
                s.Written = true;
                saved[j] = s;
            }
            keys.Clear();
        }

        private static string F2(float v)
        {
            return v.ToString("0.00", CultureInfo.InvariantCulture);
        }

        private static string Ms(double v)
        {
            return v.ToString("0.000", CultureInfo.InvariantCulture);
        }
    }
}
