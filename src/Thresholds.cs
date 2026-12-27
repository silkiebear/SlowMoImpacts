using System.Collections.Generic;
using UnityEngine;

namespace SlowMoImpacts
{
    /// <summary>The part that breaks first, out of some group of parts.</summary>
    internal struct WeakPart
    {
        /// <summary>
        /// The impact speed in m/s it survives; <see cref="Thresholds.NoBreak"/> when there is no such part.
        /// </summary>
        internal float Tolerance;

        /// <summary>KSP's internal part name, for the log.</summary>
        internal string Name;

        /// <summary>The part name a player sees, for the report.</summary>
        internal string Title;

        /// <summary>"No part at all": the starting value of a search for the weakest one.</summary>
        internal static WeakPart None
        {
            get { return new WeakPart { Tolerance = Thresholds.NoBreak, Name = "", Title = "" }; }
        }
    }

    /// <summary>
    /// What the mod knows about one craft as a whole. Made and kept up to date by <see cref="Thresholds.Info"/>.
    /// </summary>
    internal sealed class CraftInfo
    {
        /// <summary>The craft's weakest part. Tolerance 0 when the craft has no parts, so the floor decides.</summary>
        internal WeakPart Weakest = WeakPart.None;

        /// <summary>
        /// The largest mass of a single part's Rigidbody, in tonnes (see <see cref="Thresholds.BreakSpeed"/>).
        /// </summary>
        internal float HeaviestBody;

        /// <summary>Mass of the whole craft with its resources, in tonnes. Only for the log.</summary>
        internal float Mass;

        /// <summary>Number of parts when this was filled in.</summary>
        internal int PartCount = -1;

        /// <summary>Real time in seconds when this was filled in.</summary>
        internal float Refreshed = -1000f;

        /// <summary>
        /// The craft is a kerbal on EVA; the three fields below are only set then. They are only used in the log.
        /// </summary>
        internal bool IsEva;

        /// <summary>The kerbal's own crash tolerance in m/s.</summary>
        internal float EvaCrashTolerance;

        /// <summary>KSP's KerbalEVA.splatSpeed in m/s.</summary>
        internal float EvaSplatSpeed;

        /// <summary>KSP's KerbalEVA.splatEnabled.</summary>
        internal bool EvaSplatEnabled;
    }

    /// <summary>
    /// Decides which impact speeds matter: the speed at which something breaks, and the speed at which slow motion starts.
    ///
    /// KSP's own rule (from Part.HandleCollision): every part has a crashTolerance in m/s. A part survives a hit when the
    /// relative speed is at most its crashTolerance. When the other object has a Rigidbody, it also survives when the relative
    /// speed times that body's mass in tonnes is at most its crashTolerance, so light objects do less harm. Contacts on a wheel's
    /// suspension collider never count.
    ///
    /// The mod starts slow motion at 80 percent of the speed that would break something on either side, and never below a floor.
    /// Ground, water and buildings have no Rigidbody and do not break here, so for them only your own craft's side counts.
    /// </summary>
    internal static class Thresholds
    {
        /// <summary>Slow motion starts at this share of the break speed, so near misses and hard bumps are seen too.</summary>
        internal const float Factor = 0.8f;

        /// <summary>Unity tag of a wheel's suspension collider. KSP ignores contacts on it.</summary>
        internal const string WheelTag = "Wheel_Piston_Collider";

        /// <summary>The break speed of something that cannot break.</summary>
        internal const float NoBreak = float.MaxValue;

        /// <summary>
        /// A craft's data is refreshed after this many real seconds even when its part count is the same, because fuel use
        /// changes masses.
        /// </summary>
        private const float RefreshSeconds = 2f;

        /// <summary>The cache is emptied beyond this many craft, so destroyed ones do not pile up in it.</summary>
        private const int MaxCached = 64;

        /// <summary>The data of every craft asked about in this scene.</summary>
        private static readonly Dictionary<Vessel, CraftInfo> cache = new Dictionary<Vessel, CraftInfo>();

        /// <summary>Forgets every craft (at the start and end of a flight scene).</summary>
        internal static void Clear()
        {
            cache.Clear();
        }

        /// <summary>The lowest threshold for normal parts in m/s, from the settings file.</summary>
        internal static float Floor
        {
            get { return Settings.MinNormalSpeed; }
        }

        /// <summary>The lowest speed at which any rule can start slow motion. Slower contacts need no further checks.</summary>
        internal static float LowestFloor
        {
            get { return Mathf.Min(Floor, Settings.MinDeployableSpeed); }
        }

        /// <summary>
        /// The speed at which slow motion starts, for a normal part that breaks at <paramref name="breakSpeed"/>.
        /// </summary>
        internal static float Trigger(float breakSpeed)
        {
            return Mathf.Max(Floor, Factor * breakSpeed);
        }

        /// <summary>The same for a fragile deployable part, which has a lower floor of its own.</summary>
        internal static float DeployableTrigger(float breakSpeed)
        {
            return Mathf.Max(Settings.MinDeployableSpeed, Factor * breakSpeed);
        }

        /// <summary>
        /// KSP's rule turned into one speed: above it, a part with this tolerance breaks when it meets an object of this mass.
        /// </summary>
        /// <param name="tolerance">The part's tolerance in m/s.</param>
        /// <param name="otherMass">
        /// Mass of the other object's Rigidbody in tonnes; 0 when it has none (ground, buildings).
        /// </param>
        internal static float BreakSpeed(float tolerance, float otherMass)
        {
            return otherMass > 0f ? Mathf.Max(tolerance, tolerance / otherMass) : tolerance;
        }

        /// <summary>The impact speed in m/s one part survives.</summary>
        internal static float PartTolerance(Part part)
        {
            if (part == null)
            {
                return NoBreak;
            }
            float tolerance = part.crashTolerance;

            // A kerbal on EVA has a second limit, the "splat" speed. It is 50 m/s by default, so crashTolerance usually decides.
            KerbalEVA eva = part.FindModuleImplementing<KerbalEVA>();
            if (eva != null && eva.splatEnabled && eva.splatSpeed > 0f)
            {
                tolerance = Mathf.Min(tolerance, eva.splatSpeed);
            }

            // Some landing gear is damaged at a lower speed than the one that destroys it, and damaged gear counts as broken.
            float gear = GearDamage.ImpactVelocity(part);
            if (gear > 0f)
            {
                tolerance = Mathf.Min(tolerance, gear);
            }
            return tolerance;
        }

        /// <summary>
        /// The speed in m/s at which the part's solar panel, radiator or antenna snaps off, or <see cref="NoBreak"/> when it
        /// has none that can. These break long before the part itself (stock: 2 m/s). The conditions are those of KSP's
        /// ModuleDeployablePart, which compares the full relative speed, not only the speed into the surface.
        /// </summary>
        internal static float DeployableBreak(Part part)
        {
            if (part == null || part.packed)
            {
                return NoBreak;
            }
            ModuleDeployablePart module = part.FindModuleImplementing<ModuleDeployablePart>();
            if (module == null || module.deployState == ModuleDeployablePart.DeployState.BROKEN)
            {
                return NoBreak;
            }
            if (!module.hasPivot && module.panelBreakTransform == null)
            {
                return NoBreak; // KSP finds nothing to break off
            }
            bool foldedAway = module.isTracking && module.deployState == ModuleDeployablePart.DeployState.RETRACTED;
            return foldedAway ? module.impactResistanceRetracted : module.impactResistance;
        }

        /// <summary>
        /// Mass in tonnes of the part's own Rigidbody, or 0 when it has none (KSP merges small parts into their parent).
        /// </summary>
        internal static float BodyMass(Part part)
        {
            return part != null && part.rb != null ? part.rb.mass : 0f;
        }

        /// <summary>The craft's data, taken from the cache unless a part was lost or added or the data is too old.</summary>
        internal static CraftInfo Info(Vessel vessel)
        {
            CraftInfo info;
            if (!cache.TryGetValue(vessel, out info))
            {
                if (cache.Count >= MaxCached)
                {
                    cache.Clear();
                }
                info = new CraftInfo();
                cache[vessel] = info;
            }
            int count = vessel.parts != null ? vessel.parts.Count : 0;
            float now = Time.realtimeSinceStartup;
            if (count != info.PartCount || now - info.Refreshed > RefreshSeconds)
            {
                info.PartCount = count;
                info.Refreshed = now;
                Measure(vessel, info);
            }
            return info;
        }

        /// <summary>
        /// Goes through the craft's parts and fills in everything in <paramref name="info"/> that depends on them.
        /// </summary>
        private static void Measure(Vessel vessel, CraftInfo info)
        {
            WeakPart weakest = WeakPart.None;
            float heaviest = 0f;
            float mass = 0f;
            bool isEva = false;
            for (int i = 0; i < info.PartCount; i++)
            {
                Part part = vessel.parts[i];
                if (part == null)
                {
                    continue;
                }
                mass += part.mass + part.GetResourceMass();
                heaviest = Mathf.Max(heaviest, BodyMass(part));
                float tolerance = PartTolerance(part);
                if (tolerance < weakest.Tolerance)
                {
                    weakest.Tolerance = tolerance;
                    weakest.Name = KspHelpers.PartName(part);
                    weakest.Title = KspHelpers.PartTitle(part);
                }
                KerbalEVA eva = part.FindModuleImplementing<KerbalEVA>();
                if (eva != null)
                {
                    isEva = true;
                    info.EvaCrashTolerance = part.crashTolerance;
                    info.EvaSplatSpeed = eva.splatSpeed;
                    info.EvaSplatEnabled = eva.splatEnabled;
                }
            }
            if (weakest.Tolerance >= NoBreak)
            {
                weakest.Tolerance = 0f; // no parts: let the floor decide
            }
            info.Weakest = weakest;
            info.HeaviestBody = heaviest > 0f ? heaviest : mass;
            info.Mass = mass;
            info.IsEva = isEva;
        }
    }
}
