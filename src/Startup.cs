using System;
using UnityEngine;

namespace SlowMoImpacts
{
    /// <summary>
    /// Runs once when the game starts: writes the version to the log and loads the settings. The KSPAddon attribute is what makes
    /// KSP create this object; "Instantly" means at game start, "true" means only once.
    /// </summary>
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class Startup : MonoBehaviour
    {
        /// <summary>Called by Unity when the object is created.</summary>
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
