using UnityEngine;

namespace SlowMoImpacts
{
    /// <summary>
    /// The Unity layer numbers KSP uses for the things this mod looks for. A layer is a number from 0 to 31 on every GameObject;
    /// physics queries take a bit mask that says which layers to test. The numbers were read from the running game.
    /// </summary>
    internal static class Layers
    {
        /// <summary>Unity's default layer: craft parts, and some buildings.</summary>
        internal const int Default = 0;

        /// <summary>Water surfaces.</summary>
        internal const int Water = 4;

        /// <summary>"Local Scenery": terrain close to the craft, the runway, buildings.</summary>
        internal const int LocalScenery = 15;

        /// <summary>Kerbals.</summary>
        internal const int Kerbals = 16;

        /// <summary>Kerbals on EVA (outside a craft).</summary>
        internal const int Eva = 17;

        /// <summary>Loose physical objects.</summary>
        internal const int PhysicalObjects = 19;

        /// <summary>Extra terrain colliders.</summary>
        internal const int TerrainColliders = 28;
    }

    /// <summary>
    /// Small questions about KSP's own objects that several classes ask.
    ///
    /// Note on "== null": Unity's objects compare equal to null once the game has destroyed them, even while a C# reference still
    /// exists. Every "== null" test on a Part, Vessel, Joint or Rigidbody in this mod therefore also means "or already
    /// destroyed".
    /// </summary>
    internal static class KspHelpers
    {
        /// <summary>
        /// True when the game simulates this vessel's parts physically at the moment. KSP only loads vessels near the active one,
        /// and "packs" a loaded vessel (moves it on rails, without physics) during time warp and just after a scene starts.
        /// </summary>
        internal static bool IsInPhysics(Vessel vessel)
        {
            return vessel != null && vessel.loaded && !vessel.packed && vessel.parts != null;
        }

        /// <summary>True when the vessel exists and has at least one part. A craft whose last part exploded has none.</summary>
        internal static bool HasParts(Vessel vessel)
        {
            return vessel != null && vessel.parts != null && vessel.parts.Count > 0;
        }

        /// <summary>
        /// True during KSP's normal time warp (5x and faster), which moves craft "on rails". Physics warp, the kind this mod
        /// uses, has the mode LOW.
        /// </summary>
        internal static bool IsRailsWarp(TimeWarp warp)
        {
            return warp != null && warp.Mode == TimeWarp.Modes.HIGH && warp.current_rate_index > 0;
        }

        /// <summary>
        /// True while the game is paused. Unity still calls Update during a pause (but not FixedUpdate), so code in Update that
        /// changes the game speed has to ask this first: setting a speed would let the game run on behind the pause menu.
        /// </summary>
        internal static bool IsPaused
        {
            get { return FlightDriver.Pause || Time.timeScale <= 0f; }
        }

        /// <summary>The direction away from the centre of the planet or moon, at the vessel's centre of mass.</summary>
        internal static Vector3 LocalUp(Vessel vessel)
        {
            return vessel.mainBody != null ? (vessel.CoM - ToV3(vessel.mainBody.position)).normalized : Vector3.up;
        }

        /// <summary>True for a kerbal on EVA: KSP makes the kerbal a vessel with a single part.</summary>
        internal static bool IsKerbal(Part part)
        {
            return part != null && part.FindModuleImplementing<KerbalEVA>() != null;
        }

        /// <summary>KSP's internal name of a part, for example "landingLeg1-2". Used in the log.</summary>
        internal static string PartName(Part part)
        {
            if (part == null)
            {
                return "";
            }
            if (part.partInfo != null && !string.IsNullOrEmpty(part.partInfo.name))
            {
                return part.partInfo.name;
            }
            return part.name;
        }

        /// <summary>
        /// The name a player sees in the editor, for example "LT-1 Landing Struts". Used in messages and the report.
        /// </summary>
        internal static string PartTitle(Part part)
        {
            if (part == null)
            {
                return "";
            }
            if (part.partInfo != null && !string.IsNullOrEmpty(part.partInfo.title))
            {
                return part.partInfo.title;
            }
            return PartName(part);
        }

        /// <summary>KSP's double-precision vector as Unity's single-precision one.</summary>
        internal static Vector3 ToV3(Vector3d v)
        {
            return new Vector3((float)v.x, (float)v.y, (float)v.z);
        }
    }
}
