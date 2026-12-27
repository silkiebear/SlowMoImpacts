using System;
using System.Collections.Generic;
using UnityEngine;

namespace SlowMoImpacts
{
    /// <summary>
    /// Writes the mod's lines to KSP.log. The line texts are read by the author's test script, so treat them as an interface:
    /// when you change one, whatever reads it has to change too.
    /// </summary>
    internal static class Log
    {
        /// <summary>Start of every line, so the mod's lines can be found among those of KSP and other mods.</summary>
        internal const string Prefix = "[SlowMoImpacts] ";

        /// <summary>Places that have already reported an error in this scene.</summary>
        private static readonly HashSet<string> reportedErrors = new HashSet<string>();

        /// <summary>An ordinary line.</summary>
        internal static void Info(string message)
        {
            Debug.Log(Prefix + message);
        }

        /// <summary>A warning, for example about a bad value in the settings file.</summary>
        internal static void Warn(string message)
        {
            Debug.LogWarning(Prefix + message);
        }

        /// <summary>
        /// An exception that was caught, with its stack trace. Only the first error of each place is written per scene: much of
        /// this mod runs on every physics step, and a repeating error would otherwise write 50 entries a second.
        /// </summary>
        /// <param name="where">Class and method, for example "SlowMoController.Update".</param>
        /// <param name="e">The exception.</param>
        internal static void Error(string where, Exception e)
        {
            try
            {
                if (reportedErrors.Add(where))
                {
                    // Exception.ToString() gives the type, the message and the stack trace.
                    Debug.LogError(Prefix + "ERROR " + where + ": " + e);
                }
            }
            catch
            {
                // Logging must never throw into the game loop.
            }
        }

        /// <summary>A new scene: every place may report an error again.</summary>
        internal static void ResetScene()
        {
            reportedErrors.Clear();
        }
    }
}
