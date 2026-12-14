using System;
using System.Collections.Generic;
using UnityEngine;

namespace SlowMoImpacts
{
    // Log wrapper. Every line starts with Prefix (spec S9); errors are logged once per "where"
    // until ResetScene() is called (AGENTS.md C6).
    internal static class Log
    {
        internal const string Prefix = "[SlowMoImpacts] ";

        private static readonly HashSet<string> reportedErrors = new HashSet<string>();

        internal static void Info(string message)
        {
            Debug.Log(Prefix + message);
        }

        internal static void Warn(string message)
        {
            Debug.LogWarning(Prefix + message);
        }

        internal static void Error(string where, Exception e)
        {
            try
            {
                if (string.IsNullOrEmpty(where))
                {
                    where = "unknown";
                }
                if (!reportedErrors.Add(where))
                {
                    return;
                }
                string detail = e == null ? "null exception" : e.Message;
                Debug.LogError(Prefix + "ERROR " + where + ": " + detail);
            }
            catch
            {
                // Logging must never throw into the game loop (AGENTS.md C6).
            }
        }

        internal static void ResetScene()
        {
            reportedErrors.Clear();
        }
    }
}
