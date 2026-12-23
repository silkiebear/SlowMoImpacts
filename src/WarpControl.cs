using System;
using System.Reflection;
using UnityEngine;

namespace SlowMoImpacts
{
    // Physics warp control (spec S4; "already slow" rule CHANGED and the ease of S4.7 NEW in 0.3.1.1). No other mod is used: the session puts the mod's own rate array into
    // TimeWarp.fetch.physicsWarpRates (a public field) and puts the previous array object back at the end.
    // Better Time Warp, if installed, replaces that array only at scene start and when you click a set in its
    // window (interop finding Q12), so it is never written to or saved during a session.
    internal static class WarpControl
    {
        private static float[] ownRates;      // the array put in place at session start (identity = "our array is active")
        private static float[] savedRates;    // the array object that was active before
        private static TimeWarp sessionFetch; // the TimeWarp the session belongs to (one per flight scene)

        // Ramp into the slowest step (spec S4.1a, 11 Dec 2026). A jump from 1x straight to 0.01x tore a plane apart in the
        // first physics steps, with and without this mod (2c2), because KSP makes the physics step 100 times shorter at once
        // (TimeWarp.updateRate: Time.fixedDeltaTime = 0.02 x rate). The ramp lowers the rate once per physics step instead
        // (until 0.3.5.1 it halved it: about 7 steps and 0.02 game seconds from 1x to 0.01x), so the look-ahead time is not used up.
        // CHANGED 0.3.6.1 (spec S4.1a, owner 19 Dec 2026 after 3e2): the gentle ramp of the 0.3.5.1 test build is the only ramp; each
        // step is 0.8 of the one before, about 13 steps and 0.08 game s from 1x to 0.05x. K from 3e2: with the factor 0.5, joints
        // snapped inside the ramp (0.010 to 0.020 game s) in 6 of 13 rover sessions and in the resting debris of 3 of 5 kerbal
        // sessions; with 0.8, in 0 of 29 sessions (7 rover, 22 plane). I 60: the solver starts each step from the push of the step
        // before, and Unity reads a joint's force as that push divided by the step, so a step that shrinks to half reads twice the
        // force and a step that shrinks to 0.8 reads 1.25 times. The window checkbox " Gentle ramp (test build)" is gone.
        internal const float RampFactor = 0.8f;
        private static bool ramping;
        private static float rampTarget;
        private static int rampIndex;
        private static int rampSteps;

        private static FieldInfo warningField;
        private static bool warningLookupDone;
        private static TimeWarp warningFetch;
        private static int warningApplied = -1; // -1 unknown, 0 restored, 1 suppressed

        // Ease back to 1x when the mod ends its own slow motion (spec S4.7, NEW 0.3.1.1): the slowest place of the mod's array
        // goes geometrically from its rate to 1 over EaseSeconds of REAL time (game time would crawl at 0.05x), then the session
        // ends with reason "auto" and the previous array is put back. A warp key during the ease: the ease stops, your key wins.
        internal const float EaseSeconds = 1.5f;
        private static bool easing;
        private static float easeFrom;
        private static float easeStart;
        private static int easeIndex;

        internal static bool InSession
        {
            get { return ownRates != null; }
        }

        internal static bool Ramping
        {
            get { return ramping; }
        }

        internal static bool Easing
        {
            get { return easing; }
        }

        // Starts the ease (only in a session, after the ramp, at the session's own slowest place).
        internal static void StartEase()
        {
            TimeWarp fetch = TimeWarp.fetch;
            if (ownRates == null || ramping || easing || fetch == null || fetch != sessionFetch || !ReferenceEquals(fetch.physicsWarpRates, ownRates))
            {
                return;
            }
            int index = fetch.current_rate_index;
            if (index <= 0 || index >= ownRates.Length)
            {
                return;
            }
            easing = true;
            easeIndex = index;
            easeFrom = Mathf.Max(0.001f, ownRates[index]);
            easeStart = Time.realtimeSinceStartup;
            Log.Info("session: ease start from=" + Settings.FormatRate(easeFrom) + " seconds=" + Settings.FormatRate(EaseSeconds));
        }

        // One ease step per frame (called first in CheckEnd). Returns true when the ease has reached 1x.
        private static bool StepEase()
        {
            TimeWarp fetch = TimeWarp.fetch;
            if (fetch == null || fetch != sessionFetch || !ReferenceEquals(fetch.physicsWarpRates, ownRates)
                || fetch.Mode != TimeWarp.Modes.LOW || fetch.current_rate_index != easeIndex)
            {
                easing = false;
                if (ownRates != null && easeIndex < ownRates.Length)
                {
                    ownRates[easeIndex] = Settings.Rate3;
                }
                Log.Info("session: ease stopped");
                return false;
            }
            float t = (Time.realtimeSinceStartup - easeStart) / EaseSeconds;
            if (t >= 1f)
            {
                easing = false;
                return true;
            }
            ownRates[easeIndex] = easeFrom * Mathf.Pow(1f / easeFrom, t);
            TimeWarp.SetRate(easeIndex, true, false);
            return false;
        }

        internal static string RatesText(float[] rates)
        {
            if (rates == null)
            {
                return "null";
            }
            string[] parts = new string[rates.Length];
            for (int i = 0; i < rates.Length; i++)
            {
                parts[i] = Settings.FormatRate(rates[i]);
            }
            return string.Join(";", parts);
        }

        // Returns "" when a session started, otherwise the reason it did not (spec S4.1).
        internal static string TryStart(out float rate, out int index)
        {
            rate = 1f;
            index = 0;
            TimeWarp fetch = TimeWarp.fetch;
            if (fetch == null)
            {
                return "no TimeWarp";
            }
            if (ownRates != null)
            {
                return "already in session";
            }
            if (fetch.Mode == TimeWarp.Modes.HIGH && fetch.current_rate_index > 0)
            {
                return "on rails";
            }
            float[] before = fetch.physicsWarpRates;
            if (before == null || before.Length < 2)
            {
                return "unexpected physics rate array";
            }
            // Your own slow motion is left alone (spec S4.1, CHANGED 0.3.1.1 and 0.3.2.1): any physics rate below 1x, not only
            // rates at or below step 3. K from 2e2 T14: at Better Time Warp's 0.1x the game speed was still 0.208 while KSP
            // blended towards it, so the target is checked, not the current speed. CHANGED 0.3.2.1: the target is KSP's own
            // TimeWarp.tgt_rate instead of Time.timeScale. K from 3a2 (20:16:44): after "x" at 0.05x KSP blends back to 1x over
            // game time (TimeWarp: Lerp(last_rate, tgt_rate, Time.time - LerpStartTime)), about 3 real seconds, and four real
            // contacts in that time were skipped as "already slow".
            if (fetch.Mode == TimeWarp.Modes.LOW)
            {
                int current = fetch.current_rate_index;
                bool slowTarget = current > 0 && current < before.Length && before[current] < 0.999f;
                float target = fetch.tgt_rate;
                if (slowTarget || (target > 0f && target < 0.999f))
                {
                    return "already slow";
                }
            }

            // Same length as the array in use (4 in stock KSP and Better Time Warp): 1, step 1, step 2, step 3,
            // and step 3 again in any further places.
            float[] rates = new float[before.Length];
            rates[0] = 1f;
            for (int i = 1; i < rates.Length; i++)
            {
                rates[i] = i == 1 ? Settings.Rate1 : (i == 2 ? Settings.Rate2 : Settings.Rate3);
            }
            if (rates.Length == 2)
            {
                rates[1] = Settings.Rate3;
            }
            index = Mathf.Min(3, rates.Length - 1);
            rate = rates[index];
            // First ramp step: RampFactor of the current speed (at most 1x), never slower than the target.
            float now = Time.timeScale > 0f ? Mathf.Min(1f, Time.timeScale) : 1f;
            float first = Mathf.Max(rate, now * RampFactor);
            rates[index] = first;
            ramping = first > rate;
            rampTarget = rate;
            rampIndex = index;
            rampSteps = 1;

            string modeBefore = fetch.Mode.ToString();
            int indexBefore = fetch.current_rate_index;
            savedRates = before;
            ownRates = rates;
            sessionFetch = fetch;
            fetch.physicsWarpRates = rates;
            if (fetch.Mode != TimeWarp.Modes.LOW)
            {
                // Public field; KSP's own private setMode refuses a switch only above index 0 (finding Q2), and
                // TimeWarp.SetRate below fires onTimeWarpRateChanged itself.
                fetch.Mode = TimeWarp.Modes.LOW;
            }
            TimeWarp.SetRate(index, true, false);
            Log.Info("session: start rate=" + Settings.FormatRate(rate) + " index=" + index + " first=" + Settings.FormatRate(first)
                + " modeBefore=" + modeBefore
                + " indexBefore=" + indexBefore + " ratesBefore=" + RatesText(before));
            return "";
        }

        // Spec S4.1a: one ramp step per physics step until the slowest step is reached. Stops when the player picks another
        // warp index or another set, or the session ends.
        internal static void Ramp()
        {
            if (!ramping)
            {
                return;
            }
            try
            {
                TimeWarp fetch = TimeWarp.fetch;
                if (ownRates == null || fetch == null || fetch != sessionFetch || !ReferenceEquals(fetch.physicsWarpRates, ownRates)
                    || fetch.Mode != TimeWarp.Modes.LOW || fetch.current_rate_index != rampIndex)
                {
                    ramping = false; // the session's own end check (CheckEnd) handles the rest
                    if (ownRates != null && rampIndex < ownRates.Length)
                    {
                        ownRates[rampIndex] = rampTarget; // the slowest place holds the slowest step again
                    }
                    Log.Info("session: ramp stopped steps=" + rampSteps);
                    return;
                }
                float next = Mathf.Max(rampTarget, ownRates[rampIndex] * RampFactor);
                ownRates[rampIndex] = next;
                rampSteps++;
                TimeWarp.SetRate(rampIndex, true, false);
                if (next <= rampTarget)
                {
                    ramping = false;
                    Log.Info("session: ramp done rate=" + Settings.FormatRate(next) + " steps=" + rampSteps);
                }
            }
            catch (Exception e)
            {
                ramping = false;
                Log.Error("WarpControl.Ramp", e);
            }
        }

        // Spec S4.2: returns "" while the session goes on, otherwise the end reason (and ends the session).
        internal static string CheckEnd()
        {
            if (ownRates == null)
            {
                return "";
            }
            if (easing)
            {
                try
                {
                    if (StepEase())
                    {
                        End("auto");
                        return "auto";
                    }
                }
                catch (Exception e)
                {
                    easing = false;
                    Log.Error("WarpControl.StepEase", e);
                }
            }
            TimeWarp fetch = TimeWarp.fetch;
            if (fetch == null || fetch != sessionFetch)
            {
                End("scene");
                return "scene";
            }
            if (!ReferenceEquals(fetch.physicsWarpRates, ownRates))
            {
                End("set changed");
                return "set changed";
            }
            if (fetch.current_rate_index == 0)
            {
                End("warp 1x");
                return "warp 1x";
            }
            if (fetch.Mode == TimeWarp.Modes.HIGH)
            {
                End("rails");
                return "rails";
            }
            return "";
        }

        // Ends the session. Restores the previous array only while our array is still the active one
        // (if you picked another set yourself, your choice stays).
        internal static void End(string reason)
        {
            if (ownRates == null)
            {
                return;
            }
            bool restored = false;
            try
            {
                TimeWarp fetch = TimeWarp.fetch;
                if (fetch != null && fetch == sessionFetch && ReferenceEquals(fetch.physicsWarpRates, ownRates) && savedRates != null)
                {
                    fetch.physicsWarpRates = savedRates;
                    restored = true;
                    if (fetch.Mode == TimeWarp.Modes.LOW && fetch.current_rate_index != 0)
                    {
                        TimeWarp.SetRate(0, true, false);
                    }
                }
            }
            catch (Exception e)
            {
                Log.Error("WarpControl.End", e);
            }
            ownRates = null;
            savedRates = null;
            sessionFetch = null;
            ramping = false;
            easing = false;
            Log.Info("session: end reason=" + reason + " restored=" + restored);
        }

        // Makes the next UpdateWarningPopup call apply the value again (used once a few seconds after scene start).
        internal static void ForgetWarningState()
        {
            warningApplied = -1;
        }

        // Physics-warp warning popup (owner decision 8 Dec 2026): off while the mod is on; when the mod is off,
        // TimeWarp's private copy gets KSP's own setting back (GameSettings.SHOW_PWARP_WARNING, which Better Time Warp
        // sets to false at start, so the two never disagree). GameSettings itself is never changed, so nothing is saved.
        internal static void UpdateWarningPopup(bool modeOn)
        {
            try
            {
                TimeWarp fetch = TimeWarp.fetch;
                if (fetch == null)
                {
                    return;
                }
                int wanted = modeOn ? 1 : 0;
                if (fetch == warningFetch && wanted == warningApplied)
                {
                    return;
                }
                if (!warningLookupDone)
                {
                    warningLookupDone = true;
                    warningField = typeof(TimeWarp).GetField("showPhyWarpWarning", BindingFlags.NonPublic | BindingFlags.Instance);
                    if (warningField == null || warningField.FieldType != typeof(bool))
                    {
                        warningField = null;
                        Log.Info("warning popup: field not found");
                    }
                }
                warningFetch = fetch;
                warningApplied = wanted;
                if (warningField == null)
                {
                    return;
                }
                if (modeOn)
                {
                    warningField.SetValue(fetch, false);
                    Log.Info("warning popup: suppressed");
                }
                else
                {
                    bool own = GameSettings.SHOW_PWARP_WARNING;
                    warningField.SetValue(fetch, own);
                    Log.Info("warning popup: restored to " + own);
                }
            }
            catch (Exception e)
            {
                Log.Error("WarpControl.UpdateWarningPopup", e);
            }
        }
    }
}
