using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using UnityEngine;

namespace SlowMoImpacts
{
    // Ramp guard (spec S4.9, NEW 0.3.3.1, a fix candidate under test in tiers 3c and 3d; part of the mod since 0.3.5.1). KSP sets the physics step to 0.02 s times the
    // game speed (K: TimeWarp.updateRate), so the ramp into slow motion makes each step up to 20 times shorter. In 3b2 (T8.2) a
    // crash remnant broke up 24 ms after a predicted session started, during the ramp, with a contact of 88.9 m/s recorded for
    // a craft moving at 14.8 m/s (I 60: overlapping colliders pushed apart much faster when the step is short, and KSP's crash
    // check then destroys the parts). KSP skips its own collision damage for a vessel while Vessel.ignoreCollisionsFrames is
    // above 0 (K: Part.OnCollisionEnter returns before HandleCollision; KSP uses this after decoupling and vessel loads).
    // The guard holds that counter above 0 for every loaded vessel that has parts of the incident craft, from the session
    // start through the ramp and ExtraSteps physics steps after it, and only when the predicted hit is at least MinTti game
    // seconds away, so no real impact can fall inside it. Contact and part-loss starts are never guarded (the own-pieces guard of
    // the 0.3.5.1 test build tried to cover those and was removed in 0.3.6.1: no effect in 3e2, spec S4.11).
    // The field is private in KSP and written by reflection (spec S7.1). Until 0.3.4.1 a window checkbox of the test builds
    // switched it; since 0.3.5.1 only the settings-file key rampGuard does.
    // K from 3c2 (18 Dec 2026): with the guard 4 of 4 remnant runs kept every part until the ground; without it 2 of 2 split
    // within 0.2 real s and lost 13 and 14 parts at 28 and 36 m. The owner saw two of three guarded remnants spin improbably fast
    // (I 55: the guard stops KSP's damage, not the push apart). K from the Vessel.cs decompile the owner supplied: KSP itself
    // only sets the counter to 60 after placing a vessel on the ground, and lowers it by one in Vessel.FixedUpdate (per physics
    // step); Part.OnCollisionEnter skips CheckCollision while it runs (wheel damage and HandleCollision, the explode path).
    // Tier 3d compared it with the push limit (PushLimit.cs, spec S4.10). K from 3d2 (19 Dec 2026): with the guard 5 of 5 remnants
    // kept every part and every joint until the ground (push limit on or off); without it 3 of 3 split in the air at 0.017 game s,
    // inside the ramp (push limit on or off), and no guarded remnant spun up. CHANGED 0.3.5.1 (owner, 19 Dec 2026): the guard is
    // part of the mod, no window checkbox; the settings-file key rampGuard (Settings.RampGuardOn, default True) is the escape hatch.
    // MinTti lowered from 1 to 0.2 game s (K from 3d2: a rover piece predicted 0.86 s ahead was not guarded and broke up in the
    // air). CHANGED 0.3.6.1: with the gentler ramp (WarpControl.RampFactor 0.8, spec S4.1a) the guard ends about 0.09 game s
    // after the start (ramp of about 14 steps plus ExtraSteps), so 0.2 s keeps a twofold margin. K from 3e2: 22 guarded
    // predicted plane starts with that ramp kept every joint through the ramp.
    internal static class RampGuard
    {
        internal const float MinTti = 0.2f;
        internal const int ExtraSteps = 10;
        private const int Hold = 3;

        private static FieldInfo field;
        private static bool lookedUp;
        private static bool active;
        private static int steps;
        private static int extraLeft;
        private static int maxVessels;
        private static ImpactReport incident;

        internal static bool Active
        {
            get { return active; }
        }

        // A session started (spec S4.1). Line L34.
        internal static void Begin(ImpactEvent impact, ImpactReport report)
        {
            if (active)
            {
                Stop("new session");
            }
            string reason = "";
            if (!Settings.RampGuardOn)
            {
                reason = "off";
            }
            else if (!impact.Predicted)
            {
                reason = impact.Source == "partloss" ? "partloss" : "contact";
            }
            else if (impact.Tti < MinTti)
            {
                reason = "tti";
            }
            else if (report == null)
            {
                reason = "no report";
            }
            else if (!Lookup())
            {
                reason = "field";
            }
            if (reason.Length > 0)
            {
                Log.Info("guard: skipped reason=" + reason + " tti=" + F2(impact.Tti));
                return;
            }
            active = true;
            steps = 0;
            extraLeft = ExtraSteps;
            incident = report;
            maxVessels = Apply();
            Log.Info("guard: on tti=" + F2(impact.Tti) + " vessels=" + maxVessels + " extraSteps=" + ExtraSteps);
        }

        // Every physics step, right after WarpControl.Ramp().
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
            if (!WarpControl.Ramping)
            {
                extraLeft--;
                if (extraLeft < 0)
                {
                    Stop("done");
                    return;
                }
            }
            int n = Apply();
            if (n > maxVessels)
            {
                maxVessels = n;
            }
        }

        // Line L35. The counter then runs down by itself within Hold steps or frames.
        internal static void Stop(string reason)
        {
            if (!active)
            {
                return;
            }
            active = false;
            incident = null;
            Log.Info("guard: off reason=" + reason + " steps=" + steps + " vessels=" + maxVessels);
            // Test builds only (spec S11, NEW 0.3.4.1): how fast the craft turns when the guard ends (3c2 T4: improbable spinning).
            Diag.Spin(FlightGlobals.ActiveVessel, "guard off");
        }

        private static bool Lookup()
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

        private static int Apply()
        {
            List<Vessel> loaded = FlightGlobals.VesselsLoaded;
            if (loaded == null || field == null || incident == null)
            {
                return 0;
            }
            int n = 0;
            for (int i = 0; i < loaded.Count; i++)
            {
                Vessel v = loaded[i];
                if (v == null || !v.loaded || v.packed || !incident.OwnsAny(v))
                {
                    continue;
                }
                int current = (int)field.GetValue(v);
                if (current < Hold)
                {
                    field.SetValue(v, Hold);
                }
                n++;
            }
            return n;
        }

        private static string F2(float v)
        {
            return v.ToString("0.00", CultureInfo.InvariantCulture);
        }
    }
}
