using System;
using UnityEngine;

namespace SlowMoImpacts
{
    // Loaded once at game start: logs the version (spec S9, line L1) and loads the settings file (spec S8).
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class Startup : MonoBehaviour
    {
        private void Awake()
        {
            try
            {
                Log.Info("loaded, version " + typeof(Startup).Assembly.GetName().Version);
                Settings.Load();
            }
            catch (Exception e)
            {
                Log.Error("Startup.Awake", e);
            }
        }
    }
}
