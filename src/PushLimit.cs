using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace SlowMoImpacts
{
    // Push limit (spec S4.10, NEW 0.3.4.1, a fix candidate under test in tier 3d; a player setting since 0.3.5.1). K from 3c2: pieces of a crash remnant that
    // overlap each other touched at 40 to 200 m/s at 1 ms steps (0.05x) while the craft moved at 12 to 15 m/s, and then broke up
    // in the air; resting debris on the launch pad (overlapping by up to 0.35 m) started exploding right after another craft's
    // slow motion began (17:19:44), although it had been still for 12 s. I 55: Unity resolves an overlap by pushing the two
    // bodies apart, and the shorter the physics step, the harder that push can be, up to Rigidbody.maxDepenetrationVelocity.
    // During every session (any start: predicted, contact, part loss) this class lowers that limit to Limit for the Rigidbody
    // of every part of every loaded, unpacked vessel (bystanders too: physics warp slows them all), adds new bodies each physics
    // step (a split makes new vessels, not new bodies), and puts every remembered value back when the session ends.
    // It does not touch KSP's collision damage: a real hit is judged on the speed before the solver, so it still breaks parts.
    // K from 3d2 (19 Dec 2026): before the change KSP's bodies held 1E+32 (Unity's "no limit"), so the limit does act; with the
    // ramp guard off, remnants with the push limit lost no part in the air (2 runs) but still split, without it 4 parts. CHANGED
    // 0.3.5.1 (owner, 19 Dec 2026: "keep it, with its button in settings; I can test over time how it affects other craft"):
    // a saved window checkbox " Limit overlap push" (Settings.PushLimitOn, key pushLimit, default True) replaces the test switch.
    internal static class PushLimit
    {
        internal const float Limit = 3f;    // m/s; below the crash tolerance of almost every part (6 and more), so a push apart
                                            // alone cannot break a part

        private static bool active;
        private static int steps;
        private static string before = "";
        private static readonly Dictionary<Rigidbody, float> saved = new Dictionary<Rigidbody, float>();

        internal static bool Active
        {
            get { return active; }
        }

        // A session started (spec S4.1). Line L44.
        internal static void Begin()
        {
            if (active)
            {
                Stop("new session");
            }
            if (!Settings.PushLimitOn)
            {
                Log.Info("push: skipped reason=off");
                return;
            }
            active = true;
            steps = 0;
            before = "";
            saved.Clear();
            Apply();
            Log.Info("push: on limit=" + Num(Limit) + " bodies=" + saved.Count + " before=" + (before.Length > 0 ? before : "none"));
        }

        // Every physics step, after the ramp step and the ramp guard.
        internal static void Step()
        {
            if (!active)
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

        // Line L45. Puts back every value it changed, for the bodies that still exist.
        internal static void Stop(string reason)
        {
            if (!active)
            {
                return;
            }
            active = false;
            int restored = 0;
            foreach (KeyValuePair<Rigidbody, float> pair in saved)
            {
                if (pair.Key != null)
                {
                    pair.Key.maxDepenetrationVelocity = pair.Value;
                    restored++;
                }
            }
            int bodies = saved.Count;
            saved.Clear();
            Log.Info("push: off reason=" + reason + " steps=" + steps + " bodies=" + bodies + " restored=" + restored);
        }

        private static void Apply()
        {
            List<Vessel> loaded = FlightGlobals.VesselsLoaded;
            if (loaded == null)
            {
                return;
            }
            for (int i = 0; i < loaded.Count; i++)
            {
                Vessel v = loaded[i];
                if (v == null || !v.loaded || v.packed || v.parts == null)
                {
                    continue;
                }
                for (int j = 0; j < v.parts.Count; j++)
                {
                    Part p = v.parts[j];
                    if (p == null)
                    {
                        continue;
                    }
                    Rigidbody body = p.rb;
                    if (body == null || saved.ContainsKey(body))
                    {
                        continue;
                    }
                    float old = body.maxDepenetrationVelocity;
                    string text = Num(old);
                    if (before.Length == 0)
                    {
                        before = text;
                    }
                    else if (before != "mixed" && before != text)
                    {
                        before = "mixed";
                    }
                    saved[body] = old;
                    if (old > Limit)
                    {
                        body.maxDepenetrationVelocity = Limit;
                    }
                }
            }
        }

        // 3 -> "3", 10 -> "10", 1E+32 -> "1E+32".
        internal static string Num(float v)
        {
            if (v >= 1000000f)
            {
                return v.ToString("0.###E+0", CultureInfo.InvariantCulture);
            }
            return v.ToString("0.###", CultureInfo.InvariantCulture);
        }
    }
}
