using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace SlowMoImpacts
{
    // What the mod knows about one craft for the break-speed thresholds (spec S2.2). Refreshed when the part count
    // changes and at most every RefreshSeconds.
    internal sealed class CraftInfo
    {
        internal float MinTolerance;          // lowest break speed (m/s) among the craft's parts (wheel parts count since 0.2.3)
        internal string Weakest = "";         // the part that has it
        internal float HeaviestBody;          // largest Rigidbody mass among the craft's parts (tonnes)
        internal float Mass;                  // whole craft: part mass plus resources (tonnes)
        internal int PartCount = -1;
        internal float Refreshed = -1000f;
        internal bool IsEva;                  // the craft is a kerbal on EVA
        internal float EvaCrashTolerance;
        internal float EvaSplatSpeed;
        internal bool EvaSplatEnabled;
    }

    // Break-speed thresholds (spec S2.2, decided 9 Dec 2026).
    // KSP's own rule, read in the decompiled Part.HandleCollision (tier 1a, Part.cs lines 10445 to 10482): a part is
    // NOT destroyed when the relative speed is at most its crashTolerance; when the other collider has a Rigidbody it is
    // also not destroyed when relative speed x that Rigidbody's mass (tonnes) is at most crashTolerance; contacts on a
    // collider tagged Wheel_Piston_Collider are skipped. So a part breaks above max(tolerance, tolerance / other mass).
    // The mod triggers at Factor (80 percent) of the lower break speed of the two sides, never below
    // Settings.MinNormalSpeed (the floor, default 5 m/s). Ground, water and buildings have no Rigidbody: own side only.
    internal static class Thresholds
    {
        internal const float Factor = 0.8f;
        internal const string WheelTag = "Wheel_Piston_Collider";
        private const float RefreshSeconds = 2f;
        internal const float NoBreak = float.MaxValue;

        private static readonly Dictionary<Vessel, CraftInfo> cache = new Dictionary<Vessel, CraftInfo>();

        internal static void Clear()
        {
            cache.Clear();
        }

        internal static float Floor
        {
            get { return Settings.MinNormalSpeed; }
        }

        // Threshold for a break speed (spec S2.2): 80 percent of it, never below the floor.
        internal static float Trigger(float breakSpeed)
        {
            return Mathf.Max(Floor, Factor * breakSpeed);
        }

        // Break speed of a part with this tolerance, hit by a body of this Rigidbody mass (tonnes; 0 or less = no Rigidbody).
        internal static float BreakSpeed(float tolerance, float otherBody)
        {
            if (otherBody > 0f)
            {
                return Mathf.Max(tolerance, tolerance / otherBody);
            }
            return tolerance;
        }

        // Fragile deployable parts (spec S2.6, read in ModuleDeployablePart, 2c1 decompile): OnCollisionEnter breaks the
        // panels when collision.relativeVelocity.magnitude > impactResistance, or > impactResistanceRetracted when isTracking
        // is set and the part is RETRACTED; breakPanels does nothing when the part is packed, already BROKEN, or has
        // neither a pivot nor a panelBreakTransform. Returns that break speed, or NoBreak when the part cannot break this way.
        // Compared with the FULL relative speed, as KSP does.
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
                return NoBreak;
            }
            if (module.isTracking && module.deployState == ModuleDeployablePart.DeployState.RETRACTED)
            {
                return module.impactResistanceRetracted;
            }
            return module.impactResistance;
        }

        // Threshold for a deployable break speed: 80 percent of it, never below its own floor (Settings.MinDeployableSpeed).
        internal static float DeployableTrigger(float breakSpeed)
        {
            return Mathf.Max(Settings.MinDeployableSpeed, Factor * breakSpeed);
        }

        // The lowest speed any rule can trigger at: below it the sweep and the contact check do nothing.
        internal static float LowestFloor
        {
            get { return Mathf.Min(Floor, Settings.MinDeployableSpeed); }
        }

        // Own side only (ground, water, buildings, radar estimate).
        internal static float OwnOnly(CraftInfo own)
        {
            return Trigger(own.MinTolerance);
        }

        // The tolerance of one part. For a kerbal on EVA the lower of crashTolerance and KerbalEVA.splatSpeed
        // (spec S2.5; splatSpeed's use was not found in the decompiled KerbalEVA, so this only matters if it is lower).
        internal static float PartTolerance(Part part)
        {
            if (part == null)
            {
                return NoBreak;
            }
            float tolerance = part.crashTolerance;
            KerbalEVA eva = part.FindModuleImplementing<KerbalEVA>();
            if (eva != null && eva.splatEnabled && eva.splatSpeed > 0f && eva.splatSpeed < tolerance)
            {
                tolerance = eva.splatSpeed;
            }
            // Landing gear (spec S2.2f, NEW 0.3.1.1): ModuleWheelDamage damages the gear when the normal speed on its damage
            // collider reaches impactDamageVelocity (0 = off, the default; K from the 2e1 decompile, HandleCollisionVelocity).
            // A damaged gear counts as a broken part (owner, 11 Dec 2026), so the lower value wins. Read by name like isDamaged.
            float gear = GearImpactVelocity(part);
            if (gear > 0f && gear < tolerance)
            {
                tolerance = gear;
            }
            return tolerance;
        }

        private static Type gearType;
        private static FieldInfo gearVelocityField;

        // ModuleWheelDamage.impactDamageVelocity of the part, or 0 when it has none or the field is not found.
        internal static float GearImpactVelocity(Part part)
        {
            if (part.Modules == null)
            {
                return 0f;
            }
            for (int m = 0; m < part.Modules.Count; m++)
            {
                PartModule module = part.Modules[m];
                if (module == null || module.moduleName != "ModuleWheelDamage")
                {
                    continue;
                }
                Type type = module.GetType();
                if (type != gearType)
                {
                    gearType = type;
                    gearVelocityField = type.GetField("impactDamageVelocity", BindingFlags.Public | BindingFlags.Instance);
                    if (gearVelocityField != null && gearVelocityField.FieldType != typeof(float))
                    {
                        gearVelocityField = null;
                    }
                }
                if (gearVelocityField == null)
                {
                    return 0f;
                }
                return (float)gearVelocityField.GetValue(module);
            }
            return 0f;
        }

        // Rigidbody mass of a part in tonnes, or 0 when it has none (physicsless parts use their parent's Rigidbody).
        internal static float BodyMass(Part part)
        {
            if (part == null || part.rb == null)
            {
                return 0f;
            }
            return part.rb.mass;
        }

        internal static bool IsWheel(Part part)
        {
            return part != null && part.FindModuleImplementing<ModuleWheelBase>() != null;
        }

        // A kerbal on EVA (for the Watch row: Kerbals, spec S2.7).
        internal static bool IsKerbal(Part part)
        {
            return part != null && part.FindModuleImplementing<KerbalEVA>() != null;
        }

        internal static CraftInfo Info(Vessel vessel)
        {
            CraftInfo info;
            if (!cache.TryGetValue(vessel, out info))
            {
                if (cache.Count > 64)
                {
                    cache.Clear();
                }
                info = new CraftInfo();
                cache[vessel] = info;
            }
            List<Part> parts = vessel.parts;
            int count = parts == null ? 0 : parts.Count;
            float now = Time.realtimeSinceStartup;
            if (count != info.PartCount || now - info.Refreshed > RefreshSeconds)
            {
                Fill(vessel, info, count, now);
            }
            return info;
        }

        private static void Fill(Vessel vessel, CraftInfo info, int count, float now)
        {
            info.PartCount = count;
            info.Refreshed = now;
            float minTolerance = NoBreak;
            string weakest = "";
            float minAll = NoBreak;
            string weakestAll = "";
            float heaviest = 0f;
            float mass = 0f;
            bool isEva = false;
            List<Part> parts = vessel.parts;
            for (int i = 0; i < count; i++)
            {
                Part p = parts[i];
                if (p == null)
                {
                    continue;
                }
                mass += p.mass + p.GetResourceMass();
                float body = BodyMass(p);
                if (body > heaviest)
                {
                    heaviest = body;
                }
                float tolerance = PartTolerance(p);
                if (tolerance < minAll)
                {
                    minAll = tolerance;
                    weakestAll = ImpactPredictor.PartName(p);
                }
                KerbalEVA eva = p.FindModuleImplementing<KerbalEVA>();
                if (eva != null)
                {
                    isEva = true;
                    info.EvaCrashTolerance = p.crashTolerance;
                    info.EvaSplatSpeed = eva.splatSpeed;
                    info.EvaSplatEnabled = eva.splatEnabled;
                }
                // Landing gear count since 0.2.3 (owner, 11 Dec 2026): a gear leg can break too. KSP still skips contacts on
                // the wheel collider itself; the contact rule (SlowMoController.OnContact) keeps that.
                if (tolerance < minTolerance)
                {
                    minTolerance = tolerance;
                    weakest = ImpactPredictor.PartName(p);
                }
            }
            if (minTolerance >= NoBreak)
            {
                // A craft made of wheel parts only.
                minTolerance = minAll;
                weakest = weakestAll;
            }
            if (minTolerance >= NoBreak)
            {
                minTolerance = 0f; // no parts: the floor applies
            }
            if (heaviest <= 0f)
            {
                heaviest = mass;
            }
            info.MinTolerance = minTolerance;
            info.Weakest = weakest;
            info.HeaviestBody = heaviest;
            info.Mass = mass;
            info.IsEva = isEva;
        }
    }
}
