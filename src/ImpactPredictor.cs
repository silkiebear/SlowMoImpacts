using System;
using System.Collections.Generic;
using UnityEngine;

namespace SlowMoImpacts
{
    // One predicted or detected impact (spec S2).
    internal struct ImpactEvent
    {
        internal bool Hit;
        internal bool Predicted;      // true = predicted (S2.4), false = contact (S2.3) or part loss (S2.8)
        internal string Source;       // ground | part | deployable | water | radar | vessel | collision | splash | partloss
        internal float Tti;           // game seconds to impact; 0 for a contact
        internal float Speed;         // relative speed (KSP's rule for contacts and deployables); otherwise the same as NormalSpeed
        internal float NormalSpeed;   // m/s along the surface normal (S2.2)
        internal float Threshold;     // the threshold this impact was compared with (S2.2)
        internal float BreakSpeed;    // the lower break speed of the two sides that set the threshold (NEW 0.2.3, for the report)
        internal string Side;         // own | other: whose break speed set the threshold
        internal string OwnPart;      // own part whose break speed was used (the weakest part that can touch first, S2.2f)
        internal float Slope;         // degrees between the hit's normal and local up; -1 when there is no surface normal
        internal string NormalKind;   // face | sphere | none (S2.4a)
        internal string What;         // name of what is or will be hit
        internal int Layer;           // Unity layer of the hit collider, -1 when none
        internal float Radius;        // sweep sphere radius used, -1 when no sweep (S2.4e)
        internal string Category;     // ground | water | craft | kerbals | partloss (Watch row, S2.7)
        internal string Cause;        // part loss only: die | joint | gear (S2.8)
        // NEW 0.3.7.1 (spec S2.3e): for a contact, Unity's relative speed before the plausibility bound; -1 when not a contact.
        internal float RawSpeed;

        // The speed that was compared with the threshold: the full relative speed for contacts and deployables, else the
        // normal speed.
        internal float Compared
        {
            get { return (!Predicted || Source == "deployable") ? Speed : NormalSpeed; }
        }

        internal static ImpactEvent None
        {
            get
            {
                return new ImpactEvent { Hit = false, Source = "", Side = "own", OwnPart = "", Slope = -1f, NormalKind = "none", What = "",
                    Layer = -1, Radius = -1f, Category = "", Cause = "", RawSpeed = -1f };
            }
        }
    }

    // Impact prediction (spec S2.4). Called every physics step while armed in predict mode; keep it cheap.
    internal static class ImpactPredictor
    {
        // Layers checked by the sweeps (spec S2.4a, from the 1c probe): 0 Default (parts, other craft),
        // 4 Water, 15 Local Scenery (terrain, runway, buildings), 16 kerbals and 17 EVA (only when the hit
        // belongs to a part of another craft), 19 PhysicalObjects, 28 TerrainColliders.
        // Not checked: 10 Scaled Scenery (the far-away planet model; the probe ray hit it 2.6 m under the plane).
        internal const int SweepMask = (1 << 0) | (1 << 4) | (1 << 15) | (1 << 16) | (1 << 17) | (1 << 19) | (1 << 28);
        // Layers that mean "ground colliders are loaded below" (spec S2.4c).
        internal const int GroundMask = (1 << 15) | (1 << 28);

        private const float MinRadius = 0.5f;
        private const float MaxRadius = 10f;
        private const float VesselRange = 2500f;
        private const float MinDescent = 0.1f;
        // At most this many other craft get their own sweep along the relative velocity per physics step (spec S2.4f).
        internal const int MaxRelativeSweeps = 8;
        // While the re-arm wait runs, hits at this share of their threshold or more still count as danger (spec S5.2).
        internal const float NearFactor = 0.5f;
        // While landed or splashed, a ground hit counts only when its face is steeper than this (walls, buildings; spec S2.4a).
        internal const float LandedMinSlope = 45f;
        // The face-normal ray aims this far past the sphere's hit point along the motion (spec S2.4a).
        private const float FaceAimAhead = 0.05f;
        // Lift-off rule (spec S2.4a, 11 Dec 2026): for this long after the craft stops being landed, while it is lower than
        // LiftOffHeight and not descending faster than the floor, ground faces of LandedMinSlope or less are still skipped.
        private const float LiftOffSeconds = 3f;
        private const float LiftOffHeight = 10f;

        // The shape of the active craft (spec S2.2f, S2.4e); SlowMoController calls Shape.Step every physics step.
        internal static readonly CraftShape Shape = new CraftShape();

        // Largest (compared speed / threshold) among the watched hits of the last Predict call, below the threshold too
        // (spec S5.2: the re-arm wait goes on while this is NearFactor or more).
        internal static float NearRatio;

        private static Vessel liftVessel;      // the vessel lastLandedTime belongs to
        private static float lastLandedTime = -1000f; // game time (Time.time) when it was last landed or splashed

        private static readonly RaycastHit[] hits = new RaycastHit[32];
        private static readonly Vessel[] nearCraft = new Vessel[MaxRelativeSweeps];
        private static readonly float[] nearGap = new float[MaxRelativeSweeps];

        internal static ImpactEvent Predict(Vessel vessel, float lookAhead, bool rearmWait)
        {
            ImpactEvent best = ImpactEvent.None;
            NearRatio = 0f;
            if (vessel == null)
            {
                return best;
            }

            CraftInfo own = Thresholds.Info(vessel);
            float floor = Thresholds.Floor;
            float gateFactor = rearmWait ? NearFactor : 1f;
            Vector3 origin = vessel.CoM;
            Vector3 velocity = ToV3(vessel.srf_velocity);
            float speed = velocity.magnitude;
            CelestialBody body = vessel.mainBody;
            Vector3 up = body != null ? (origin - ToV3(body.position)).normalized : Vector3.up;
            bool landed = vessel.Landed || vessel.Splashed;
            if (vessel != liftVessel)
            {
                liftVessel = vessel;
                lastLandedTime = -1000f;
            }
            if (landed)
            {
                lastLandedTime = Time.time;
            }
            bool liftOff = !landed && Time.time - lastLandedTime < LiftOffSeconds && vessel.radarAltitude < LiftOffHeight
                && vessel.verticalSpeed > -floor;

            // a) Sweep along the surface-relative velocity: ground, buildings and water only since 0.2.3 (parts of other craft
            // are swept along the relative velocity, f below).
            bool sweepFoundGround = false;
            float mainRadius = -1f;
            if ((Settings.WatchGround || Settings.WatchWater) && speed >= floor * gateFactor && speed > 0.01f)
            {
                Vector3 dir = velocity / speed;
                float excess;
                float radius = SweepGeometry(vessel, dir, out excess);
                mainRadius = radius;
                float length = speed * lookAhead + excess;
                int n = Physics.SphereCastNonAlloc(origin, radius, dir, hits, length, SweepMask, QueryTriggerInteraction.Ignore);
                for (int i = 0; i < n; i++)
                {
                    RaycastHit hit = hits[i];
                    // Distance 0 = the sphere already overlaps this collider at the start (own parts, ground under a landed craft).
                    if (hit.collider == null || hit.distance <= 0f)
                    {
                        continue;
                    }
                    GameObject go = hit.collider.gameObject;
                    int layer = go.layer;
                    if (layer == 15 || layer == 28)
                    {
                        sweepFoundGround = true;
                    }
                    Part part = FlightGlobals.GetPartUpwardsCached(go);
                    if (part != null || layer == 16 || layer == 17)
                    {
                        continue; // parts and kerbals: sweep f
                    }
                    string category = layer == 4 ? "water" : "ground";
                    // Seabed under the sea (spec S2.4a, NEW 0.3.1.1): ground below sea level is reached through water first,
                    // so it counts as water (2e2 T7: slow motion came with Water off). CHANGED 0.3.3.1: also once the craft is
                    // in the water (3b2 T9.1: a plane that had just hit the sea at 137 m/s got a "ground" trigger on the sea
                    // floor with Water off, because the rule needed the craft above sea level).
                    if (category == "ground" && body != null && body.ocean
                        && body.GetAltitude(new Vector3d(hit.point.x, hit.point.y, hit.point.z)) < 0.0)
                    {
                        category = "water";
                    }
                    if (!Watched(category))
                    {
                        continue;
                    }
                    float tti = Mathf.Max(0f, hit.distance - excess) / speed;
                    if (tti > lookAhead || (!rearmWait && best.Hit && tti >= best.Tti))
                    {
                        continue;
                    }

                    // The sphere's own hit normal points back at the sphere at an edge (runway sections, 2b);
                    // the face hit by a ray is what the craft would really meet (spec S2.4a).
                    Vector3 normal;
                    string kind = FaceNormal(hit, origin, dir, radius, out normal);
                    float slope = Vector3.Angle(normal, up);
                    if ((landed || liftOff) && slope <= LandedMinSlope)
                    {
                        continue; // rolling, taxiing, rotating or just lifted off on runway or grass (spec S2.4a)
                    }
                    string ownPart;
                    float ownTolerance = OwnTolerance(vessel, -normal, own, out ownPart);
                    float threshold = Thresholds.Trigger(ownTolerance);
                    float normalSpeed = -Vector3.Dot(velocity, normal);
                    Near(normalSpeed, threshold);
                    if (normalSpeed >= threshold && (!best.Hit || tti < best.Tti))
                    {
                        best = Make("ground", tti, normalSpeed, normalSpeed, threshold, ownTolerance, "own", ownPart, slope, kind,
                            go.name, layer, radius, category);
                    }
                }
            }

            double vs = vessel.verticalSpeed;
            bool descending = vs < -MinDescent && !vessel.Landed && !vessel.Splashed;
            float downRadius = mainRadius > 0f ? mainRadius : SweepRadius(vessel);

            // b) Water: straight-line time to sea level at the current descent speed (spec S2.4b).
            if (Settings.WatchWater && descending && body != null && body.ocean && vessel.altitude > 0.0)
            {
                float descent = (float)(-vs);
                string ownPart;
                float ownTolerance = OwnTolerance(vessel, -up, own, out ownPart);
                float threshold = Thresholds.Trigger(ownTolerance);
                float tti = Mathf.Max(0f, (float)vessel.altitude - downRadius) / descent;
                if (tti <= lookAhead)
                {
                    Near(descent, threshold);
                    if (descent >= threshold && (!best.Hit || tti < best.Tti))
                    {
                        best = Make("water", tti, descent, descent, threshold, ownTolerance, "own", ownPart, 0f, "none", "sea level", 4,
                            -1f, "water");
                    }
                }
            }

            // c) Ground beyond loaded colliders: the same straight-line estimate with the radar altitude, only when the
            // sweep saw no ground and no ground collider lies below (spec S2.4c).
            if (Settings.WatchGround && descending && !sweepFoundGround && body != null)
            {
                float descent = (float)(-vs);
                double radar = vessel.radarAltitude;
                if (radar > 0.0 && descent >= floor * gateFactor)
                {
                    float tti = Mathf.Max(0f, (float)radar - downRadius) / descent;
                    // Over the sea the radar altitude is measured to the water (K from 2e2 T7: source=radar with Water off),
                    // so the estimate is left to the water rule (b) when the terrain below is under sea level (NEW 0.3.1.1).
                    bool seaBelow = body.ocean && body.TerrainAltitude(vessel.latitude, vessel.longitude, true) < 0.0;
                    if (tti <= lookAhead && !seaBelow && !GroundBelow(origin, ToV3(body.position), (float)radar))
                    {
                        string ownPart;
                        float ownTolerance = OwnTolerance(vessel, -up, own, out ownPart);
                        float threshold = Thresholds.Trigger(ownTolerance);
                        Near(descent, threshold);
                        if (descent >= threshold && (!best.Hit || tti < best.Tti))
                        {
                            best = Make("radar", tti, descent, descent, threshold, ownTolerance, "own", ownPart, -1f, "none",
                                "terrain (estimate)", -1, -1f, "ground");
                        }
                    }
                }
            }

            List<Vessel> loaded = FlightGlobals.VesselsLoaded;
            if (loaded != null && (Settings.WatchCraft || Settings.WatchKerbals))
            {
                // d) Other loaded craft within 2.5 km: closest approach of the two centres of mass (spec S2.4d).
                // f) The nearest ones that can be reached within the look-ahead also get a sweep along the velocity relative
                //    to them (spec S2.4f, NEW 0.2.3), so slow approaches in orbit are seen at part level.
                int nearCount = 0;
                float relGate = Thresholds.LowestFloor * gateFactor;
                float ownRadius = SweepRadius(vessel);
                for (int i = 0; i < loaded.Count; i++)
                {
                    Vessel other = loaded[i];
                    if (other == null || other == vessel || !other.loaded || other.packed)
                    {
                        continue;
                    }
                    if (!Watched(other.isEVA ? "kerbals" : "craft"))
                    {
                        Diag.Near(vessel, other, false, false, lookAhead); // diagnostics (spec S11)
                        continue;
                    }
                    Vector3 relPos = other.CoM - origin;
                    float distSq = relPos.sqrMagnitude;
                    if (distSq > VesselRange * VesselRange)
                    {
                        continue;
                    }
                    Vector3 ownRel = velocity - ToV3(other.srf_velocity); // our motion relative to the other craft
                    float relSpeed = ownRel.magnitude;
                    float otherRadius = SweepRadius(other);

                    // f) candidate for a relative sweep: reachable within the look-ahead.
                    bool candidate = false;
                    if (relSpeed >= relGate && relSpeed > 0.01f)
                    {
                        float gap = Mathf.Sqrt(distSq) - ownRadius - otherRadius;
                        if (gap <= relSpeed * lookAhead)
                        {
                            AddNear(other, gap, ref nearCount);
                            candidate = true;
                        }
                    }
                    Diag.Near(vessel, other, true, candidate, lookAhead); // diagnostics (spec S11)

                    // d) centre-of-mass estimate, unchanged.
                    Vector3 relVel = -ownRel;
                    float relSpeedSq = relVel.sqrMagnitude;
                    if (relSpeedSq < floor * floor * gateFactor * gateFactor)
                    {
                        continue;
                    }
                    float t = -Vector3.Dot(relPos, relVel) / relSpeedSq;
                    if (t <= 0f || t > lookAhead)
                    {
                        continue;
                    }
                    float both = ownRadius + otherRadius;
                    float miss = (relPos + relVel * t).magnitude;
                    if (miss > both)
                    {
                        continue;
                    }
                    float closing = -Vector3.Dot(relVel, relPos.normalized);
                    string ownPart;
                    float ownTolerance = OwnTolerance(vessel, relPos.normalized, own, out ownPart);
                    CraftInfo them = Thresholds.Info(other);
                    float ownBreak = Thresholds.BreakSpeed(ownTolerance, them.HeaviestBody);
                    float otherBreak = Thresholds.BreakSpeed(them.MinTolerance, own.HeaviestBody);
                    float breakSpeed = Mathf.Min(ownBreak, otherBreak);
                    float threshold = Thresholds.Trigger(breakSpeed);
                    Near(closing, threshold);
                    if (closing < threshold)
                    {
                        continue;
                    }
                    float tti = Mathf.Max(0f, t - both / Mathf.Sqrt(relSpeedSq));
                    if (!best.Hit || tti < best.Tti)
                    {
                        best = Make("vessel", tti, closing, closing, threshold, breakSpeed, ownBreak <= otherBreak ? "own" : "other", ownPart,
                            -1f, "none", other.vesselName, -1, -1f, other.isEVA ? "kerbals" : "craft");
                    }
                }

                for (int k = 0; k < nearCount; k++)
                {
                    RelativeSweep(vessel, own, nearCraft[k], origin, velocity, lookAhead, floor, rearmWait, ref best);
                    nearCraft[k] = null;
                }
            }

            return best;
        }

        // f) One sweep from our centre of mass along our velocity relative to `other`; only hits on its parts count.
        private static void RelativeSweep(Vessel vessel, CraftInfo own, Vessel other, Vector3 origin, Vector3 velocity, float lookAhead,
            float floor, bool rearmWait, ref ImpactEvent best)
        {
            Vector3 relative = velocity - ToV3(other.srf_velocity);
            float relSpeed = relative.magnitude;
            if (relSpeed <= 0.01f)
            {
                return;
            }
            Vector3 dir = relative / relSpeed;
            float excess;
            float radius = SweepGeometry(vessel, dir, out excess);
            float length = relSpeed * lookAhead + excess;
            bool belowFloor = relSpeed < floor;
            int n = Physics.SphereCastNonAlloc(origin, radius, dir, hits, length, SweepMask, QueryTriggerInteraction.Ignore);
            // For the diagnostic line L41 (spec S11): the nearest hit on the other craft and what became of it.
            int dHits = 0;
            float dDistance = float.MaxValue;
            Part dPart = null;
            float dTti = -1f;
            float dNormal = 0f;
            float dThreshold = 0f;
            float dDeploy = -1f;
            string dOutcome = "miss";
            bool diagnose = Settings.DiagnosticsOn;
            for (int i = 0; i < n; i++)
            {
                RaycastHit hit = hits[i];
                if (hit.collider == null || hit.distance <= 0f)
                {
                    continue;
                }
                GameObject go = hit.collider.gameObject;
                Part part = FlightGlobals.GetPartUpwardsCached(go);
                if (part == null || part.vessel != other)
                {
                    continue;
                }
                string category = Thresholds.IsKerbal(part) ? "kerbals" : "craft";
                float tti = Mathf.Max(0f, hit.distance - excess) / relSpeed;
                dHits++;
                bool dNearest = diagnose && hit.distance < dDistance;
                if (dNearest)
                {
                    dDistance = hit.distance;
                    dPart = part;
                    dTti = tti;
                    dNormal = 0f;
                    dThreshold = 0f;
                    dDeploy = -1f;
                    dOutcome = !Watched(category) ? "watch off" : (tti > lookAhead ? "beyond" : "later");
                }
                if (!Watched(category))
                {
                    continue;
                }
                if (tti > lookAhead || (!rearmWait && best.Hit && tti >= best.Tti))
                {
                    continue;
                }
                Vector3 normal;
                string kind = FaceNormal(hit, origin, dir, radius, out normal);
                string ownPart;
                float ownTolerance = OwnTolerance(vessel, -normal, own, out ownPart);
                Rigidbody otherBody = hit.collider.attachedRigidbody;
                float ownBreak = Thresholds.BreakSpeed(ownTolerance, otherBody != null ? otherBody.mass : 0f);
                float otherBreak = Thresholds.BreakSpeed(Thresholds.PartTolerance(part), own.HeaviestBody);
                float breakSpeed = Mathf.Min(ownBreak, otherBreak);
                string side = ownBreak <= otherBreak ? "own" : "other";
                float threshold = Thresholds.Trigger(breakSpeed);
                float normalSpeed = -Vector3.Dot(relative, normal);
                if (dNearest)
                {
                    dNormal = normalSpeed;
                    dThreshold = threshold;
                    dOutcome = belowFloor ? "below floor" : "below";
                }
                if (!belowFloor)
                {
                    Near(normalSpeed, threshold);
                    if (normalSpeed >= threshold)
                    {
                        if (!best.Hit || tti < best.Tti)
                        {
                            best = Make("part", tti, normalSpeed, normalSpeed, threshold, breakSpeed, side, ownPart, -1f, kind, PartName(part),
                                go.layer, radius, category);
                        }
                        if (dNearest)
                        {
                            dOutcome = "part";
                        }
                        continue;
                    }
                }
                // Fragile deployable part of the other craft (spec S2.6): KSP compares the full relative speed.
                float deployBreak = Thresholds.DeployableBreak(part);
                if (deployBreak >= Thresholds.NoBreak || normalSpeed <= 0f)
                {
                    if (dNearest && normalSpeed > 0f)
                    {
                        dOutcome = dOutcome + ", not fragile or broken";
                    }
                    else if (dNearest)
                    {
                        dOutcome = "moving away";
                    }
                    continue;
                }
                float deployThreshold = Thresholds.DeployableTrigger(deployBreak);
                if (dNearest)
                {
                    dDeploy = deployThreshold;
                    dOutcome = relSpeed >= deployThreshold ? "deployable" : "below";
                }
                Near(relSpeed, deployThreshold);
                if (relSpeed >= deployThreshold && (!best.Hit || tti < best.Tti))
                {
                    best = Make("deployable", tti, relSpeed, normalSpeed, deployThreshold, deployBreak, "other", ownPart, -1f, kind,
                        PartName(part), go.layer, radius, category);
                }
            }
            Diag.Sweep(other, relSpeed, radius, length, dHits, dPart, dTti, dNormal, dThreshold, dDeploy, dOutcome);
        }

        // Keeps the MaxRelativeSweeps nearest candidates (smallest gap first).
        private static void AddNear(Vessel other, float gap, ref int nearCount)
        {
            int at = nearCount;
            if (nearCount == MaxRelativeSweeps)
            {
                if (gap >= nearGap[MaxRelativeSweeps - 1])
                {
                    return;
                }
                at = MaxRelativeSweeps - 1;
            }
            else
            {
                nearCount++;
            }
            while (at > 0 && nearGap[at - 1] > gap)
            {
                nearCraft[at] = nearCraft[at - 1];
                nearGap[at] = nearGap[at - 1];
                at--;
            }
            nearCraft[at] = other;
            nearGap[at] = gap;
        }

        internal static bool Watched(string category)
        {
            switch (category)
            {
                case "ground": return Settings.WatchGround;
                case "water": return Settings.WatchWater;
                case "craft": return Settings.WatchCraft;
                case "kerbals": return Settings.WatchKerbals;
                case "partloss": return Settings.WatchPartLoss;
                default: return true;
            }
        }

        private static void Near(float compared, float threshold)
        {
            if (threshold > 0f)
            {
                float r = compared / threshold;
                if (r > NearRatio)
                {
                    NearRatio = r;
                }
            }
        }

        // Own break speed for a hit in direction `towards` (from the craft to what it meets): the weakest of the parts that
        // can touch first (spec S2.2f); the weakest part of the whole craft until the shape is ready.
        internal static float OwnTolerance(Vessel vessel, Vector3 towards, CraftInfo own, out string ownPart)
        {
            float tolerance;
            if (Shape.BandWeakest(vessel, towards, Settings.ContactBand, out tolerance, out ownPart))
            {
                return tolerance;
            }
            ownPart = own.Weakest;
            return own.MinTolerance;
        }

        // Sphere radius and front correction for a sweep along `dir` (spec S2.4e, NEW 0.2.3): half the craft's width across
        // the motion, 0.5 to 10 m, at most 80 percent of the height above the terrain; `excess` = how far the craft's front
        // sticks out ahead of the sphere (the time to impact is shortened by it). Old rule until the shape is ready.
        internal static float SweepGeometry(Vessel vessel, Vector3 dir, out float excess)
        {
            float halfWidth;
            float front;
            float radius;
            if (Shape.Profile(vessel, dir, out halfWidth, out front))
            {
                radius = Mathf.Clamp(halfWidth, MinRadius, MaxRadius);
            }
            else
            {
                radius = SweepRadius(vessel);
                front = radius;
            }
            float height = vessel.heightFromTerrain;
            if (height > 0f)
            {
                radius = Mathf.Min(radius, Mathf.Max(MinRadius, height * 0.8f));
            }
            excess = Mathf.Max(0f, front - radius);
            return radius;
        }

        // The face normal at a sphere-cast hit (spec S2.4a): one ray against the hit collider only, from the sphere's
        // centre at the moment of contact towards a point just past the hit point along the motion; if that misses,
        // straight at the hit point; if that misses too, the sphere's own normal.
        private static string FaceNormal(RaycastHit hit, Vector3 origin, Vector3 dir, float radius, out Vector3 normal)
        {
            Vector3 centre = origin + dir * hit.distance;
            RaycastHit face;
            if (RayTo(hit.collider, centre, hit.point + dir * FaceAimAhead, radius, out face))
            {
                normal = face.normal;
                return "face";
            }
            if (RayTo(hit.collider, centre, hit.point, radius, out face))
            {
                normal = face.normal;
                return "face";
            }
            normal = hit.normal;
            return "sphere";
        }

        private static bool RayTo(Collider collider, Vector3 from, Vector3 to, float radius, out RaycastHit face)
        {
            face = new RaycastHit();
            Vector3 way = to - from;
            float length = way.magnitude;
            if (length < 0.001f)
            {
                return false;
            }
            return collider.Raycast(new Ray(from, way / length), out face, length + radius + 0.5f);
        }

        // Old rule (spec S2.4a up to 0.2.2), still used for other craft and until the shape is ready: half the vessel's
        // largest size (Vessel.vesselSize is the full size, I 75), 0.5 to 10 m, never more than 80 percent of the height
        // above the terrain, so the sphere does not start inside the ground.
        internal static float SweepRadius(Vessel vessel)
        {
            Vector3 size = vessel.vesselSize;
            float largest = Mathf.Max(size.x, Mathf.Max(size.y, size.z));
            float radius = Mathf.Clamp(largest * 0.5f, MinRadius, MaxRadius);
            float height = vessel.heightFromTerrain;
            if (height > 0f)
            {
                radius = Mathf.Min(radius, Mathf.Max(MinRadius, height * 0.8f));
            }
            return radius;
        }

        private static bool GroundBelow(Vector3 origin, Vector3 bodyCentre, float radar)
        {
            Vector3 down = (bodyCentre - origin).normalized;
            RaycastHit hit;
            return Physics.Raycast(origin, down, out hit, radar + 200f, GroundMask, QueryTriggerInteraction.Ignore);
        }

        private static ImpactEvent Make(string source, float tti, float speed, float normalSpeed, float threshold, float breakSpeed, string side,
            string ownPart, float slope, string kind, string what, int layer, float radius, string category)
        {
            return new ImpactEvent
            {
                Hit = true,
                Predicted = true,
                Source = source,
                Tti = tti,
                Speed = speed,
                NormalSpeed = normalSpeed,
                Threshold = threshold,
                BreakSpeed = breakSpeed,
                Side = side,
                OwnPart = ownPart ?? "",
                Slope = slope,
                NormalKind = kind,
                What = what ?? "",
                Layer = layer,
                Radius = radius,
                Category = category,
                Cause = "",
                RawSpeed = -1f
            };
        }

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

        internal static Vector3 ToV3(Vector3d v)
        {
            return new Vector3((float)v.x, (float)v.y, (float)v.z);
        }
    }
}
