using System.Reflection;
using KSP.Localization;
using UnityEngine;

namespace SlowMoImpacts
{
    /// <summary>
    /// Corrects KSP's own warp message during slow motion. KSP shows a speed below 1x with one decimal, so 0.05x reads "0.1x"
    /// and 0.25x reads "0.3x". This class looks for exactly that text in KSP's message and puts the true speed there. When the
    /// text is not there, nothing happens.
    /// </summary>
    internal static class KspMessage
    {
        /// <summary>KSP's text "Time Warp: &lt;speed&gt;x".</summary>
        private const string WarpText = "#autoLOC_7003002";

        /// <summary>TimeWarp's private message object, or null when not found.</summary>
        private static FieldInfo field;

        /// <summary>The field has been looked for.</summary>
        private static bool lookedUp;

        /// <summary>The correction has been written to the log for the slow motion that is running.</summary>
        private static bool logged;

        /// <summary>Call once per frame.</summary>
        internal static void Step()
        {
            TimeWarp warp = TimeWarp.fetch;
            float rate = Time.timeScale;
            if (!WarpControl.InSession)
            {
                logged = false;
            }
            if (warp == null || !WarpControl.OwnRatesInPlace || rate <= 0f || rate >= 1f || KspHelpers.IsPaused)
            {
                return;
            }
            if (!lookedUp)
            {
                lookedUp = true;
                field = typeof(TimeWarp).GetField("screenText", BindingFlags.NonPublic | BindingFlags.Instance);
                if (field == null || field.FieldType != typeof(ScreenMessage))
                {
                    field = null;
                    Log.Warn("warp message: field not found, KSP's one-decimal text stays");
                }
            }
            ScreenMessage message = field != null ? (ScreenMessage)field.GetValue(warp) : null;
            if (message == null || string.IsNullOrEmpty(message.message))
            {
                return;
            }
            string shown = Localizer.Format(WarpText, rate.ToString("0.0"));
            string right = Localizer.Format(WarpText, rate.ToString("0.0#"));
            if (shown != right && message.message == shown)
            {
                message.message = right;
                ScreenMessages.PostScreenMessage(message);
                // KSP writes its text again and again, so this happens many times in one slow motion. One log line is enough.
                if (!logged)
                {
                    logged = true;
                    Log.Info("warp message: corrected rate=" + Fmt.Short(rate));
                }
            }
        }
    }
}
