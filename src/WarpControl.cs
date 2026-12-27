using System;
using System.Reflection;
using UnityEngine;

namespace SlowMoImpacts
{
    /// <summary>Why a slow-motion session ended. The texts appear in the log.</summary>
    internal static class EndReason
    {
        /// <summary>The player went back to normal speed (warp keys or KSP's stop-warp key).</summary>
        internal const string BackToNormal = "warp 1x";

        /// <summary>The player started normal time warp.</summary>
        internal const string RailsWarp = "rails";

        /// <summary>
        /// Other code put its own warp rates in place, for example when a set is clicked in Better Time Warp's window.
        /// </summary>
        internal const string SetChanged = "set changed";

        /// <summary>The mod ended the session itself, because the danger was over.</summary>
        internal const string Auto = "auto";

        /// <summary>The mod was switched off.</summary>
        internal const string Disabled = "disabled";

        /// <summary>The flight scene is being left (also a revert or a quickload).</summary>
        internal const string Scene = "scene";

        /// <summary>The controller was destroyed; normally the scene change ended the session before that.</summary>
        internal const string Destroyed = "destroy";

        /// <summary>The player chose to end it, so the same crash must not start slow motion again.</summary>
        internal static bool IsPlayersChoice(string reason)
        {
            return reason == BackToNormal || reason == RailsWarp || reason == SetChanged;
        }
    }

    /// <summary>
    /// Changes the game speed. A "session" is one stretch of slow motion, from <see cref="TryStart"/> to <see cref="End"/>.
    ///
    /// KSP's physics warp works with an array of four speeds, TimeWarp.fetch.physicsWarpRates (stock: 1, 2, 3 and 4), and an
    /// index into it that the warp keys move. For a session the mod puts an array of its own in place ({1, step 1, step 2, step
    /// 3}) and selects the last entry; at the end it puts the previous array object back. That way the warp keys still work
    /// during slow motion, and mods such as Better Time Warp, which change the same array, get back exactly what they had set.
    ///
    /// The speed is never changed in one jump. At the start it ramps down once per physics step (<see cref="Ramp"/>); when the
    /// mod ends the session itself, the speed eases back to normal once per frame (<see cref="StepEase"/>). Both work by
    /// changing the entry of the array that is selected at the moment and telling KSP to apply it again.
    /// </summary>
    internal static class WarpControl
    {
        /// <summary>
        /// Each step of the ramp down is this share of the one before: about 14 physics steps and 0.08 game seconds from 1x to
        /// 0.05x. Smaller jumps are gentler: with 0.5, joints snapped during the ramp in 10 of 22 test sessions, with 0.8 in none
        /// of 29.
        /// </summary>
        internal const float RampFactor = 0.8f;

        /// <summary>Length of the ease back to normal speed in real seconds (game time would crawl at 0.05x).</summary>
        internal const float EaseSeconds = 1.5f;

        /// <summary>A speed below this counts as slow motion that the player has set.</summary>
        private const float NormalSpeed = 0.999f;

        /// <summary>The mod's array while a session runs, else null.</summary>
        private static float[] ownRates;

        /// <summary>The array object that was in place before.</summary>
        private static float[] savedRates;

        /// <summary>KSP's TimeWarp object of the session. Every flight scene has a new one.</summary>
        private static TimeWarp sessionWarp;

        /// <summary>The entry of the array the ramp changes.</summary>
        private static int rampIndex;

        /// <summary>The speed the ramp ends at (step 3 of the settings).</summary>
        private static float rampTarget;

        /// <summary>Ramp steps so far (for the log).</summary>
        private static int rampSteps;

        /// <summary>The entry of the array the ease changes: the one that was selected when it started.</summary>
        private static int easeIndex;

        /// <summary>The speed the ease started from, which is that entry's proper value.</summary>
        private static float easeFrom;

        /// <summary>Real seconds the ease has run, pauses not counted.</summary>
        private static float easeElapsed;

        /// <summary>Real time of the last ease step.</summary>
        private static float easeLastStep;

        /// <summary>TimeWarp's private field showPhyWarpWarning, or null when not found.</summary>
        private static FieldInfo warningField;

        /// <summary>The field has been searched for.</summary>
        private static bool warningLookedUp;

        /// <summary>The TimeWarp object the warning setting was last applied to.</summary>
        private static TimeWarp warningWarp;

        /// <summary>What was applied to it: true = no warning. Null means "apply again".</summary>
        private static bool? warningSuppressed;

        /// <summary>Slow motion started by the mod is running (including its ramp and its ease).</summary>
        internal static bool InSession
        {
            get { return ownRates != null; }
        }

        /// <summary>The speed is still going down at the start of a session.</summary>
        internal static bool Ramping { get; private set; }

        /// <summary>The speed is going back to normal at the end of a session.</summary>
        internal static bool Easing { get; private set; }

        /// <summary>The mod's array is the one KSP uses at the moment.</summary>
        internal static bool OwnRatesInPlace
        {
            get
            {
                return ownRates != null && TimeWarp.fetch != null && TimeWarp.fetch == sessionWarp
                    && ReferenceEquals(TimeWarp.fetch.physicsWarpRates, ownRates);
            }
        }

        /// <summary>The mod's array is in use and this entry of it is selected.</summary>
        private static bool IsSelected(int index)
        {
            return OwnRatesInPlace && TimeWarp.fetch.Mode == TimeWarp.Modes.LOW && TimeWarp.fetch.current_rate_index == index;
        }

        /// <summary>Puts a speed into the array and makes KSP use it at once, without KSP's on-screen warp message.</summary>
        private static void SetSpeed(int index, float speed)
        {
            ownRates[index] = speed;
            TimeWarp.SetRate(index, true, false);
        }

        /// <summary>Starts slow motion. Returns "" on success, otherwise the reason why not.</summary>
        internal static string TryStart()
        {
            TimeWarp warp = TimeWarp.fetch;
            if (warp == null)
            {
                return "no TimeWarp";
            }
            if (InSession)
            {
                return "already in session";
            }
            if (KspHelpers.IsRailsWarp(warp))
            {
                return "on rails";
            }
            float[] before = warp.physicsWarpRates;
            if (before == null || before.Length < 2)
            {
                return "unexpected physics rate array";
            }
            if (IsPlayersSlowMotion(warp))
            {
                return "already slow";
            }

            float[] rates = OwnRates(before.Length);
            int index = Mathf.Min(3, rates.Length - 1);
            float target = rates[index];
            // First step of the ramp, from the speed the game has now (it may still be returning from an earlier session).
            float now = Time.timeScale > 0f ? Mathf.Min(1f, Time.timeScale) : 1f;
            float first = Mathf.Max(target, now * RampFactor);

            string modeBefore = warp.Mode.ToString();
            int indexBefore = warp.current_rate_index;
            savedRates = before;
            ownRates = rates;
            sessionWarp = warp;
            Ramping = first > target;
            rampTarget = target;
            rampIndex = index;
            rampSteps = 1;
            warp.physicsWarpRates = rates;
            // LOW is KSP's name for physics warp. The field is public, and KSP allows this change at normal speed.
            warp.Mode = TimeWarp.Modes.LOW;
            SetSpeed(index, first);
            Log.Info("session: start rate=" + Fmt.Short(target) + " index=" + index + " first=" + Fmt.Short(first) + " modeBefore=" + modeBefore
                + " indexBefore=" + indexBefore + " ratesBefore=" + RatesText(before));
            return "";
        }

        /// <summary>
        /// True when the player already runs the game below normal speed, for example with a slow-motion set of Better Time Warp.
        /// The mod leaves that alone. It looks at the speed KSP is heading for, not at the current one: after slow motion KSP
        /// takes about 3 real seconds to get back to 1x, and hits in that time should count.
        /// </summary>
        private static bool IsPlayersSlowMotion(TimeWarp warp)
        {
            if (warp.Mode != TimeWarp.Modes.LOW)
            {
                return false;
            }
            int index = warp.current_rate_index;
            float[] rates = warp.physicsWarpRates;
            bool slowSelected = index > 0 && index < rates.Length && rates[index] < NormalSpeed;
            return slowSelected || (warp.tgt_rate > 0f && warp.tgt_rate < NormalSpeed);
        }

        /// <summary>
        /// The mod's rates, in an array as long as the one KSP uses now (4 in stock KSP and Better Time Warp). A longer array
        /// repeats step 3; one of two entries holds only step 3.
        /// </summary>
        private static float[] OwnRates(int length)
        {
            float[] rates = new float[length];
            for (int i = 0; i < length; i++)
            {
                rates[i] = Settings.Rate3;
            }
            rates[0] = 1f;
            if (length > 2)
            {
                rates[1] = Settings.Rate1;
            }
            if (length > 3)
            {
                rates[2] = Settings.Rate2;
            }
            return rates;
        }

        /// <summary>
        /// Call on every physics step: one step of the ramp down. Stops early when the player picks another speed or the session
        /// ends.
        /// </summary>
        internal static void Ramp()
        {
            if (!Ramping)
            {
                return;
            }
            try
            {
                if (!IsSelected(rampIndex))
                {
                    Ramping = false;
                    if (ownRates != null)
                    {
                        ownRates[rampIndex] = rampTarget; // so the slowest step is right when the player comes back to it
                    }
                    Log.Info("session: ramp stopped steps=" + rampSteps);
                    return;
                }
                float next = Mathf.Max(rampTarget, ownRates[rampIndex] * RampFactor);
                SetSpeed(rampIndex, next);
                rampSteps++;
                if (next <= rampTarget)
                {
                    Ramping = false;
                    Log.Info("session: ramp done rate=" + Fmt.Short(next) + " steps=" + rampSteps);
                }
            }
            catch (Exception e)
            {
                Ramping = false;
                Log.Error("WarpControl.Ramp", e);
            }
        }

        /// <summary>
        /// Starts the smooth return to normal speed. Does nothing when no session runs, during the ramp, or when the player has
        /// already gone back to 1x.
        /// </summary>
        internal static void StartEase()
        {
            if (!OwnRatesInPlace || Ramping || Easing)
            {
                return;
            }
            int index = TimeWarp.fetch.current_rate_index;
            if (index <= 0 || index >= ownRates.Length)
            {
                return;
            }
            Easing = true;
            easeIndex = index;
            easeFrom = ownRates[index];
            easeElapsed = 0f;
            easeLastStep = Time.realtimeSinceStartup;
            Log.Info("session: ease start from=" + Fmt.Short(easeFrom) + " seconds=" + Fmt.Short(EaseSeconds));
        }

        /// <summary>
        /// One step of the ease per frame. Returns true when it has reached normal speed. When the player presses a warp key the
        /// ease stops and the player's choice stays.
        /// </summary>
        private static bool StepEase()
        {
            float now = Time.realtimeSinceStartup;
            float frame = now - easeLastStep;
            easeLastStep = now;
            if (KspHelpers.IsPaused)
            {
                return false; // wait: setting a speed now would make the game run on behind the pause menu
            }
            if (!IsSelected(easeIndex))
            {
                Easing = false;
                ownRates[easeIndex] = easeFrom; // the entry gets its proper speed back, whichever of the three steps it is
                Log.Info("session: ease stopped");
                return false;
            }
            easeElapsed += frame;
            if (easeElapsed >= EaseSeconds)
            {
                Easing = false;
                return true;
            }
            // Equal factors in equal times look even to the eye; a straight line would jump from 0.05x to 0.1x and then crawl.
            SetSpeed(easeIndex, easeFrom * Mathf.Pow(1f / easeFrom, easeElapsed / EaseSeconds));
            return false;
        }

        /// <summary>
        /// Call once per frame. Advances the ease and checks whether something has ended the session. Returns the
        /// <see cref="EndReason"/>, or "" when no session runs or it goes on.
        /// </summary>
        internal static string CheckEnd()
        {
            if (!InSession)
            {
                return "";
            }
            string reason = "";
            if (Easing)
            {
                try
                {
                    reason = StepEase() ? EndReason.Auto : "";
                }
                catch (Exception e)
                {
                    Easing = false;
                    Log.Error("WarpControl.StepEase", e);
                }
            }
            TimeWarp warp = TimeWarp.fetch;
            if (reason.Length > 0)
            {
                // The ease is finished.
            }
            else if (warp == null || warp != sessionWarp)
            {
                reason = EndReason.Scene;
            }
            else if (!OwnRatesInPlace)
            {
                reason = EndReason.SetChanged;
            }
            else if (warp.current_rate_index == 0)
            {
                reason = EndReason.BackToNormal;
            }
            else if (warp.Mode == TimeWarp.Modes.HIGH)
            {
                reason = EndReason.RailsWarp;
            }
            if (reason.Length > 0)
            {
                End(reason);
            }
            return reason;
        }

        /// <summary>
        /// Ends the session and returns to normal speed. The previous rates are put back only when the mod's are still in place;
        /// otherwise somebody has already chosen others.
        /// </summary>
        internal static void End(string reason)
        {
            if (!InSession)
            {
                return;
            }
            bool restored = false;
            try
            {
                if (OwnRatesInPlace)
                {
                    TimeWarp warp = TimeWarp.fetch;
                    warp.physicsWarpRates = savedRates;
                    restored = true;
                    if (warp.Mode == TimeWarp.Modes.LOW && warp.current_rate_index != 0)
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
            sessionWarp = null;
            Ramping = false;
            Easing = false;
            Log.Info("session: end reason=" + reason + " restored=" + restored);
        }

        /// <summary>Makes the next <see cref="UpdateWarningPopup"/> apply its value again.</summary>
        internal static void ForgetWarningState()
        {
            warningSuppressed = null;
        }

        /// <summary>
        /// Call once per frame. While the mod is on, KSP's "physics warp" warning dialog is suppressed, because it would pause
        /// the game at every start of slow motion. TimeWarp keeps its own private copy of KSP's setting, and only that copy is
        /// changed; when the mod is off, the copy gets the player's setting back.
        /// </summary>
        internal static void UpdateWarningPopup(bool suppress)
        {
            try
            {
                TimeWarp warp = TimeWarp.fetch;
                if (warp == null || (warp == warningWarp && warningSuppressed == suppress))
                {
                    return;
                }
                if (!warningLookedUp)
                {
                    warningLookedUp = true;
                    warningField = typeof(TimeWarp).GetField("showPhyWarpWarning", BindingFlags.NonPublic | BindingFlags.Instance);
                    if (warningField == null || warningField.FieldType != typeof(bool))
                    {
                        warningField = null;
                        Log.Info("warning popup: field not found");
                    }
                }
                warningWarp = warp;
                warningSuppressed = suppress;
                if (warningField == null)
                {
                    return;
                }
                bool show = !suppress && GameSettings.SHOW_PWARP_WARNING;
                warningField.SetValue(warp, show);
                Log.Info(suppress ? "warning popup: suppressed" : "warning popup: restored to " + show);
            }
            catch (Exception e)
            {
                Log.Error("WarpControl.UpdateWarningPopup", e);
            }
        }

        /// <summary>An array of rates for the log: "1;0.5;0.25;0.1".</summary>
        internal static string RatesText(float[] rates)
        {
            if (rates == null)
            {
                return "null";
            }
            string[] texts = new string[rates.Length];
            for (int i = 0; i < rates.Length; i++)
            {
                texts[i] = Fmt.Short(rates[i]);
            }
            return string.Join(";", texts);
        }
    }
}
