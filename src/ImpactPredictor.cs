using System.Collections.Generic;
using UnityEngine;

namespace SlowMoImpacts
{
    /// <summary>
    /// What was or will be hit. These are the five "Watch" buttons of the settings window; the texts also appear in the log.
    /// </summary>
    internal static class HitCategory
    {
        /// <summary>Terrain, runway, buildings.</summary>
        internal const string Ground = "ground";

        /// <summary>The sea, and the sea floor below it.</summary>
        internal const string Water = "water";

        /// <summary>Another craft.</summary>
        internal const string Craft = "craft";

        /// <summary>A kerbal on EVA.</summary>
        internal const string Kerbals = "kerbals";

        /// <summary>Nothing was hit; your craft lost a part.</summary>
        internal const string PartLoss = "partloss";

        /// <summary>Whether the player lets this category start slow motion.</summary>
        internal static bool IsWatched(string category)
        {
            switch (category)
            {
                case Ground: return Settings.WatchGround;
                case Water: return Settings.WatchWater;
                case Craft: return Settings.WatchCraft;
                case Kerbals: return Settings.WatchKerbals;
                case PartLoss: return Settings.WatchPartLoss;
                default: return true;
            }
        }
    }

    /// <summary>Which rule found an impact. The texts appear in the log.</summary>
    internal static class HitSource
    {
        // Predictions.

        /// <summary>The sweep along the craft's motion met ground, a building or water.</summary>
        internal const string Ground = "ground";

        /// <summary>Estimate from the height above the sea.</summary>
        internal const string Water = "water";

        /// <summary>Estimate from the height above the terrain, where no terrain is loaded yet.</summary>
        internal const string Radar = "radar";

        /// <summary>Estimate from the motion of two craft as a whole.</summary>
        internal const string Vessel = "vessel";

        /// <summary>The sweep towards another craft met one of its parts.</summary>
        internal const string Part = "part";

        /// <summary>A solar panel, radiator or antenna that would snap off (or did, in a contact).</summary>
        internal const string Deployable = "deployable";

        // Things that have happened.

        /// <summary>Unity reported a contact.</summary>
        internal const string Collision = "collision";

        /// <summary>The craft fell into the water.</summary>
        internal const string Splash = "splash";

        /// <summary>KSP reported a crash.</summary>
        internal const string Crash = "crash";

        /// <summary>A part was lost.</summary>
        internal const string PartLoss = "partloss";
    }

    /// <summary>One impact, predicted or real, with everything the log line, the message and the report need.</summary>
    internal struct ImpactEvent
    {
        /// <summary>For a lost part: why, as a player reads it (for example "G-force"); null otherwise.</summary>
        internal string Reason;

        /// <summary>For a lost part: its flightID, KSP's number for that one part.</summary>
        internal uint OwnId;

        /// <summary>There is an impact at all. The other fields mean nothing when this is false.</summary>
        internal bool Hit;

        /// <summary>True for a prediction, false for something that has happened.</summary>
        internal bool Predicted;

        /// <summary>The rule that found it, see <see cref="HitSource"/>.</summary>
        internal string Source;

        /// <summary>What is hit, see <see cref="HitCategory"/>.</summary>
        internal string Category;

        /// <summary>"Time to impact" in game seconds; 0 for something that has happened.</summary>
        internal float Tti;

        /// <summary>Relative speed in m/s.</summary>
        internal float Speed;

        /// <summary>The part of the speed that goes straight into the surface, in m/s. A shallow landing has a low one.</summary>
        internal float NormalSpeed;

        /// <summary>For a contact: the speed Unity reported, before the check for impossible values. Otherwise -1.</summary>
        internal float RawSpeed;

        /// <summary>The speed in m/s at which this impact starts slow motion.</summary>
        internal float Threshold;

        /// <summary>The speed in m/s at which something breaks.</summary>
        internal float BreakSpeed;

        /// <summary>Whose part breaks first: "own" or "other".</summary>
        internal string Side;

        /// <summary>Your craft's part that touches first (or was lost): internal name, for the log.</summary>
        internal string OwnPart;

        /// <summary>The same part's name as the player knows it, for the report.</summary>
        internal string OwnTitle;

        /// <summary>What is hit, for the log: a part's internal name, or the name Unity has for the surface.</summary>
        internal string What;

        /// <summary>What is hit as the player knows it, when it is a part; otherwise "".</summary>
        internal string WhatTitle;

        /// <summary>For a lost part: "die", "joint" or "gear" (see <see cref="LossCause"/>). Otherwise "".</summary>
        internal string Cause;

        // The rest is only for the log.

        /// <summary>Angle in degrees between the surface and level ground; -1 when unknown.</summary>
        internal float Slope;

        /// <summary>
        /// Where the surface direction came from: "face", "sphere" or "none" (see ImpactPredictor.SurfaceNormal).
        /// </summary>
        internal string NormalKind;

        /// <summary>Unity layer of what is hit; -1 when unknown.</summary>
        internal int Layer;

        /// <summary>Radius in metres of the sphere used in the prediction; -1 when none was.</summary>
        internal float Radius;

        /// <summary>
        /// The speed that is compared with the threshold. KSP judges real contacts and fragile parts by the full relative speed.
        /// A prediction uses the speed into the surface, because a long shallow touch does no harm.
        /// </summary>
        internal float Compared
        {
            get { return !Predicted || Source == HitSource.Deployable ? Speed : NormalSpeed; }
        }

        /// <summary>"No impact": the starting value for every new event.</summary>
        internal static ImpactEvent None
        {
            get
            {
                return new ImpactEvent
                {
                    Source = "", Category = "", RawSpeed = -1f, Side = "own", OwnPart = "", OwnTitle = "", What = "", WhatTitle = "",
                    Cause = "", Slope = -1f, NormalKind = "none", Layer = -1, Radius = -1f
                };
            }
        }
    }

    /// <summary>
    /// Looks a few game seconds ahead and says whether the active craft will hit something hard enough to break. Called on every
    /// physics step in the mode "Before impact", and during slow motion in both modes, to know when the danger is over. It has to
    /// be fast: about 0.1 ms.
    ///
    /// Four rules are tried, and the hit that comes first wins:
    /// 1. <see cref="SweepSurface"/>: a sphere about as wide as the craft is swept along its motion (a Unity "sphere cast").
    /// 2. <see cref="EstimateWater"/>: height above the sea divided by the speed of descent.
    /// 3. <see cref="EstimateGround"/>: the same with the height above the terrain, where KSP has loaded no terrain to sweep
    /// against.
    /// 4. <see cref="CheckOtherCraft"/>: the paths of other craft, first roughly, then with a sweep against their parts.
    ///
    /// The prediction assumes a straight path. It does not know about gravity, thrust or the craft turning, but it is made anew
    /// 50 times a second, so that evens out.
    /// </summary>
    internal static class ImpactPredictor
    {
        /// <summary>
        /// During slow motion, and while the mod waits to re-arm, a hit at this share of its threshold already counts as danger.
        /// </summary>
        internal const float NearFactor = 0.5f;

        /// <summary>The layers a sweep looks at. Left out: layer 10, the planet as seen from far away.</summary>
        private const int SweepMask = (1 << Layers.Default) | (1 << Layers.Water) | (1 << Layers.LocalScenery) | (1 << Layers.Kerbals)
            | (1 << Layers.Eva) | (1 << Layers.PhysicalObjects) | (1 << Layers.TerrainColliders);

        /// <summary>The layers of loaded terrain.</summary>
        private const int GroundMask = (1 << Layers.LocalScenery) | (1 << Layers.TerrainColliders);

        /// <summary>Smallest radius of the swept sphere, in metres.</summary>
        private const float MinRadius = 0.5f;

        /// <summary>Largest radius of the swept sphere, in metres.</summary>
        private const float MaxRadius = 10f;

        /// <summary>Other craft further away than this many metres are ignored.</summary>
        private const float VesselRange = 2500f;

        /// <summary>A craft counts as descending above this many m/s.</summary>
        private const float MinDescent = 0.1f;

        /// <summary>Speeds below this many m/s are treated as standing still (and never divided by).</summary>
        private const float MinSpeed = 0.01f;

        /// <summary>At most this many other craft get a sweep of their own per physics step: the nearest ones.</summary>
        private const int MaxRelativeSweeps = 8;

        /// <summary>
        /// While the craft stands or rolls on the ground, a surface counts only when it is steeper than this many degrees: a
        /// wall, not the next bit of runway.
        /// </summary>
        private const float LandedMinSlope = 45f;

        /// <summary>
        /// The same rule goes on for this many game seconds after lift-off, while the craft is lower than
        /// <see cref="LiftOffHeight"/> and not sinking fast. Otherwise a nose wheel that drops back during take-off would
        /// trigger.
        /// </summary>
        private const float LiftOffSeconds = 3f;

        /// <summary>See <see cref="LiftOffSeconds"/>; in metres above the ground.</summary>
        private const float LiftOffHeight = 10f;

        /// <summary>See <see cref="SurfaceNormal"/>; in metres.</summary>
        private const float AimPastHit = 0.05f;

        /// <summary>The result buffer of a sweep never grows beyond this many entries.</summary>
        private const int MaxHits = 1024;

        /// <summary>The values one call of <see cref="Predict"/> works with.</summary>
        private struct Situation
        {
            /// <summary>The active craft.</summary>
            internal Vessel Vessel;

            /// <summary>Its weakest part, masses and so on.</summary>
            internal CraftInfo Own;

            /// <summary>Its centre of mass, where every sweep starts.</summary>
            internal Vector3 Origin;

            /// <summary>Its velocity relative to the ground, in m/s.</summary>
            internal Vector3 Velocity;

            /// <summary>Length of <see cref="Velocity"/>.</summary>
            internal float Speed;

            /// <summary>Speed of descent in m/s, or 0 when it is landed, in the water or not descending.</summary>
            internal float Descent;

            /// <summary>Away from the centre of the planet.</summary>
            internal Vector3 Up;

            /// <summary>The planet or moon.</summary>
            internal CelestialBody Body;

            /// <summary>How far to look ahead, in game seconds.</summary>
            internal float LookAhead;

            /// <summary>
            /// Craft slower than "floor times this" need no check. 1 normally; <see cref="NearFactor"/> when near misses count
            /// too.
            /// </summary>
            internal float GateFactor;

            /// <summary>Near misses count, so later hits must be looked at too, not only the first.</summary>
            internal bool WantNearMisses;

            /// <summary>The craft is on the ground or has just left it: only steep surfaces count.</summary>
            internal bool OnlySteep;
        }

        /// <summary>The active craft's shape. The controller lets it measure a few parts per physics step.</summary>
        internal static CraftShape Shape { get; private set; } = new CraftShape();

        /// <summary>
        /// Result of the last <see cref="Predict"/>: the largest "speed divided by threshold" of all watched hits, also below
        /// 1.
        /// </summary>
        private static float nearRatio;

        /// <summary>The last <see cref="Predict"/> saw a hit at half its threshold or more.</summary>
        internal static bool DangerAhead
        {
            get { return nearRatio >= NearFactor; }
        }

        /// <summary>The craft <see cref="lastLandedTime"/> belongs to.</summary>
        private static Vessel landedVessel;

        /// <summary>Game time when the craft was last on the ground or in the water.</summary>
        private static float lastLandedTime = -1000f;

        /// <summary>
        /// Result buffer for the sweeps. Reused, because a new array per physics step would keep the garbage collector busy.
        /// </summary>
        private static RaycastHit[] hits = new RaycastHit[64];

        /// <summary>The other craft that get a sweep of their own, nearest first.</summary>
        private static readonly Vessel[] nearCraft = new Vessel[MaxRelativeSweeps];

        /// <summary>The distance in metres to each craft in <see cref="nearCraft"/>.</summary>
        private static readonly float[] nearGap = new float[MaxRelativeSweeps];

        /// <summary>
        /// Forgets everything about the scene that ends. These fields are static, so they would otherwise keep the destroyed
        /// craft in memory.
        /// </summary>
        internal static void Clear()
        {
            Shape = new CraftShape();
            landedVessel = null;
            lastLandedTime = -1000f;
            nearRatio = 0f;
            System.Array.Clear(hits, 0, hits.Length);
            System.Array.Clear(nearCraft, 0, nearCraft.Length);
        }

        /// <summary>The first watched hit that would break something, or an event with Hit = false.</summary>
        /// <param name="vessel">The active craft. It must have parts.</param>
        /// <param name="lookAhead">How far to look ahead, in game seconds.</param>
        /// <param name="wantNearMisses">
        /// Also look for hits too slow to break anything; <see cref="DangerAhead"/> then tells whether there were any. Costs a
        /// little more.
        /// </param>
        internal static ImpactEvent Predict(Vessel vessel, float lookAhead, bool wantNearMisses)
        {
            nearRatio = 0f;
            Situation s = Describe(vessel, lookAhead, wantNearMisses);
            ImpactEvent best = ImpactEvent.None;
            float radius;
            bool terrainLoaded = SweepSurface(s, ref best, out radius);
            EstimateWater(s, radius, ref best);
            if (!terrainLoaded)
            {
                EstimateGround(s, radius, ref best);
            }
            if (Settings.WatchCraft || Settings.WatchKerbals)
            {
                CheckOtherCraft(s, ref best);
            }
            return best;
        }

        /// <summary>Collects what the rules need to know about the craft.</summary>
        private static Situation Describe(Vessel vessel, float lookAhead, bool wantNearMisses)
        {
            Situation s = new Situation();
            s.Vessel = vessel;
            s.Own = Thresholds.Info(vessel);
            s.Origin = vessel.CoM;
            s.Velocity = KspHelpers.ToV3(vessel.srf_velocity);
            s.Speed = s.Velocity.magnitude;
            s.Up = KspHelpers.LocalUp(vessel);
            s.Body = vessel.mainBody;
            s.LookAhead = lookAhead;
            s.WantNearMisses = wantNearMisses;
            s.GateFactor = wantNearMisses ? NearFactor : 1f;

            bool landed = vessel.Landed || vessel.Splashed;
            if (vessel != landedVessel)
            {
                landedVessel = vessel;
                lastLandedTime = -1000f;
            }
            if (landed)
            {
                lastLandedTime = Time.time;
            }
            bool liftingOff = Time.time - lastLandedTime < LiftOffSeconds && vessel.radarAltitude < LiftOffHeight
                && vessel.verticalSpeed > -Thresholds.Floor;
            s.OnlySteep = landed || liftingOff;
            s.Descent = !landed && vessel.verticalSpeed < -MinDescent ? (float)-vessel.verticalSpeed : 0f;
            return s;
        }

        // ----- Rule 1: ground, buildings and water along the path -----

        /// <summary>
        /// Sweeps a sphere along the craft's motion and checks every surface it meets. Parts and kerbals are left to rule 4.
        /// </summary>
        /// <param name="s">The situation.</param>
        /// <param name="best">The earliest hit so far; replaced when this rule finds an earlier one.</param>
        /// <param name="radius">Radius of the sphere, which rules 2 and 3 need too.</param>
        /// <returns>True when terrain was met, whatever became of it. Rule 3 is not needed then.</returns>
        private static bool SweepSurface(Situation s, ref ImpactEvent best, out float radius)
        {
            bool terrainLoaded = false;
            if (!(Settings.WatchGround || Settings.WatchWater) || s.Speed < Mathf.Max(MinSpeed, Thresholds.Floor * s.GateFactor))
            {
                radius = SweepRadius(s.Vessel);
                return false;
            }
            Vector3 dir = s.Velocity / s.Speed;
            float excess;
            radius = SweepGeometry(s.Vessel, dir, out excess);
            int count = Sweep(s.Origin, radius, dir, s.Speed * s.LookAhead + excess);
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = hits[i];
                if (hit.collider == null || hit.distance <= 0f)
                {
                    continue; // distance 0: the sphere touches this at the start already, for example your own craft
                }
                GameObject go = hit.collider.gameObject;
                terrainLoaded |= go.layer == Layers.LocalScenery || go.layer == Layers.TerrainColliders;
                if (go.layer == Layers.Kerbals || go.layer == Layers.Eva || FlightGlobals.GetPartUpwardsCached(go) != null)
                {
                    continue;
                }
                string category = SurfaceCategory(s.Body, go.layer, hit.point);
                if (!HitCategory.IsWatched(category))
                {
                    continue;
                }
                float tti = Mathf.Max(0f, hit.distance - excess) / s.Speed;
                if (IsTooLate(s, tti, best))
                {
                    continue;
                }

                Vector3 normal;
                string kind = SurfaceNormal(hit, s.Origin, dir, radius, out normal);
                float slope = Vector3.Angle(normal, s.Up);
                // While landed, the sphere's own direction cannot be trusted: at an edge it makes level ground look like a wall.
                if (s.OnlySteep && (kind == "sphere" || slope <= LandedMinSlope))
                {
                    continue; // rolling, taxiing or taking off
                }
                WeakPart own = WeakestTowards(s, -normal);
                ImpactEvent found = Prediction(HitSource.Ground, category, tti, own);
                found.BreakSpeed = own.Tolerance;
                found.Threshold = Thresholds.Trigger(own.Tolerance);
                found.NormalSpeed = -Vector3.Dot(s.Velocity, normal);
                found.Speed = found.NormalSpeed;
                found.What = go.name;
                found.Layer = go.layer;
                found.Slope = slope;
                found.NormalKind = kind;
                found.Radius = radius;
                Consider(found, ref best);
            }
            return terrainLoaded;
        }

        /// <summary>
        /// Ground or water? The sea floor counts as water: a craft can only get there through the sea, so with the Water button
        /// off it must not trigger either.
        /// </summary>
        private static string SurfaceCategory(CelestialBody body, int layer, Vector3 point)
        {
            if (layer == Layers.Water)
            {
                return HitCategory.Water;
            }
            bool belowSea = body != null && body.ocean && body.GetAltitude(new Vector3d(point.x, point.y, point.z)) < 0.0;
            return belowSea ? HitCategory.Water : HitCategory.Ground;
        }

        // ----- Rules 2 and 3: estimates from the height -----

        /// <summary>
        /// Falling into the sea: height divided by speed of descent. Level flight close above the water never triggers this way.
        /// </summary>
        private static void EstimateWater(Situation s, float radius, ref ImpactEvent best)
        {
            if (!Settings.WatchWater || s.Descent <= 0f || s.Body == null || !s.Body.ocean || s.Vessel.altitude <= 0.0)
            {
                return;
            }
            float tti = Mathf.Max(0f, (float)s.Vessel.altitude - radius) / s.Descent;
            if (tti <= s.LookAhead)
            {
                ImpactEvent found = StraightDown(s, HitSource.Water, HitCategory.Water, tti);
                found.What = "sea level";
                found.Layer = Layers.Water;
                found.Slope = 0f;
                Consider(found, ref best);
            }
        }

        /// <summary>
        /// Falling towards terrain that is not loaded yet, which happens at high speed: the same estimate with the height above
        /// the terrain.
        /// </summary>
        private static void EstimateGround(Situation s, float radius, ref ImpactEvent best)
        {
            float height = (float)s.Vessel.radarAltitude;
            if (!Settings.WatchGround || s.Body == null || height <= 0f || s.Descent <= 0f || s.Descent < Thresholds.Floor * s.GateFactor)
            {
                return;
            }
            float tti = Mathf.Max(0f, height - radius) / s.Descent;
            if (tti > s.LookAhead)
            {
                return;
            }
            // Over the sea KSP measures this height to the water, which is rule 2's business. (Asked last, as this is slow.)
            if (s.Body.ocean && s.Body.TerrainAltitude(s.Vessel.latitude, s.Vessel.longitude, true) < 0.0)
            {
                return;
            }
            // Terrain is loaded below, so the sweep will see it in time.
            RaycastHit ignored;
            if (Physics.Raycast(s.Origin, -s.Up, out ignored, height + 200f, GroundMask, QueryTriggerInteraction.Ignore))
            {
                return;
            }
            ImpactEvent found = StraightDown(s, HitSource.Radar, HitCategory.Ground, tti);
            found.What = "terrain (estimate)";
            Consider(found, ref best);
        }

        /// <summary>The event both estimates share: a hit straight down at the speed of descent.</summary>
        private static ImpactEvent StraightDown(Situation s, string source, string category, float tti)
        {
            WeakPart own = WeakestTowards(s, -s.Up);
            ImpactEvent found = Prediction(source, category, tti, own);
            found.BreakSpeed = own.Tolerance;
            found.Threshold = Thresholds.Trigger(own.Tolerance);
            found.Speed = s.Descent;
            found.NormalSpeed = s.Descent;
            return found;
        }

        // ----- Rule 4: other craft and kerbals -----

        /// <summary>
        /// Checks every other craft nearby, first by the paths of the two centres of mass (<see cref="EstimateVessel"/>). The
        /// nearest ones also get a sweep along the motion relative to them, which finds the exact part and works for slow
        /// approaches in orbit.
        /// </summary>
        private static void CheckOtherCraft(Situation s, ref ImpactEvent best)
        {
            List<Vessel> loaded = FlightGlobals.VesselsLoaded;
            int nearCount = 0;
            float ownRadius = SweepRadius(s.Vessel);
            for (int i = 0; loaded != null && i < loaded.Count; i++)
            {
                Vessel other = loaded[i];
                if (other == s.Vessel || !KspHelpers.IsInPhysics(other))
                {
                    continue;
                }
                if (!HitCategory.IsWatched(CategoryOf(other)))
                {
                    Diag.Near(s.Vessel, other, false, false, s.LookAhead);
                    continue;
                }
                Vector3 offset = other.CoM - s.Origin;
                if (offset.sqrMagnitude > VesselRange * VesselRange)
                {
                    continue;
                }
                Vector3 relative = s.Velocity - KspHelpers.ToV3(other.srf_velocity);
                float speed = relative.magnitude;
                float radii = ownRadius + SweepRadius(other);

                // Worth a sweep when it can be reached within the look-ahead.
                float gap = offset.magnitude - radii;
                bool candidate = speed >= Mathf.Max(MinSpeed, Thresholds.LowestFloor * s.GateFactor) && gap <= speed * s.LookAhead;
                if (candidate)
                {
                    AddNear(other, gap, ref nearCount);
                }
                Diag.Near(s.Vessel, other, true, candidate, s.LookAhead);
                EstimateVessel(s, other, offset, relative, radii, ref best);
            }
            for (int k = 0; k < nearCount; k++)
            {
                SweepVessel(s, nearCraft[k], ref best);
                nearCraft[k] = null;
            }
        }

        /// <summary>
        /// Two craft as two spheres on straight paths: when and how closely do they pass each other?
        /// </summary>
        /// <param name="s">The situation.</param>
        /// <param name="other">The other craft.</param>
        /// <param name="offset">Its position relative to your craft.</param>
        /// <param name="relative">Your velocity relative to it.</param>
        /// <param name="radii">Both spheres' radii added up, in metres.</param>
        /// <param name="best">The earliest hit so far.</param>
        private static void EstimateVessel(Situation s, Vessel other, Vector3 offset, Vector3 relative, float radii, ref ImpactEvent best)
        {
            float speed = relative.magnitude;
            if (speed < Mathf.Max(MinSpeed, Thresholds.Floor * s.GateFactor))
            {
                return;
            }
            float closest = Vector3.Dot(offset, relative) / (speed * speed); // game seconds until the smallest distance
            if (closest <= 0f || closest > s.LookAhead)
            {
                return; // moving apart, or too far in the future
            }
            float miss = (offset - relative * closest).magnitude;
            if (miss > radii)
            {
                return;
            }
            Vector3 towards = offset.normalized;
            WeakPart own = WeakestTowards(s, towards);
            CraftInfo them = Thresholds.Info(other);
            ImpactEvent found = Prediction(HitSource.Vessel, CategoryOf(other), Mathf.Max(0f, closest - radii / speed), own);
            SetBreakSpeed(ref found, Thresholds.BreakSpeed(own.Tolerance, them.HeaviestBody),
                Thresholds.BreakSpeed(them.Weakest.Tolerance, s.Own.HeaviestBody));
            found.Speed = Vector3.Dot(relative, towards);
            found.NormalSpeed = found.Speed;
            found.What = other.vesselName;
            Consider(found, ref best);
        }

        /// <summary>
        /// Sweeps the sphere along your motion relative to one other craft and checks each of its parts that is met.
        /// </summary>
        private static void SweepVessel(Situation s, Vessel other, ref ImpactEvent best)
        {
            Vector3 relative = s.Velocity - KspHelpers.ToV3(other.srf_velocity);
            float speed = relative.magnitude;
            if (speed <= MinSpeed)
            {
                return;
            }
            Vector3 dir = relative / speed;
            float excess;
            float radius = SweepGeometry(s.Vessel, dir, out excess);
            float length = speed * s.LookAhead + excess;
            int count = Sweep(s.Origin, radius, dir, length);

            // Diagnostics: the nearest part that was met, and what became of it.
            Diag.SweepResult nearest = Diag.SweepResult.Nothing;
            int hitsOnOther = 0;
            for (int i = 0; i < count; i++)
            {
                RaycastHit hit = hits[i];
                if (hit.collider == null || hit.distance <= 0f)
                {
                    continue;
                }
                Part part = FlightGlobals.GetPartUpwardsCached(hit.collider.gameObject);
                if (part == null || part.vessel != other)
                {
                    continue;
                }
                hitsOnOther++;
                Diag.SweepResult result = CheckPart(s, hit, part, relative, dir, radius, excess, ref best);
                if (hit.distance < nearest.Distance)
                {
                    nearest = result;
                }
            }
            Diag.Sweep(other, speed, radius, length, hitsOnOther, nearest);
        }

        /// <summary>
        /// Checks one part of another craft that the sweep has met: will something break, or will its solar panel (or the like)
        /// snap off?
        /// </summary>
        /// <param name="s">The situation.</param>
        /// <param name="hit">The sweep's hit on the part.</param>
        /// <param name="part">The part.</param>
        /// <param name="relative">Your velocity relative to the other craft.</param>
        /// <param name="dir">Its direction.</param>
        /// <param name="radius">Radius of the swept sphere.</param>
        /// <param name="excess">How far your craft sticks out ahead of the sphere.</param>
        /// <param name="best">The earliest hit so far.</param>
        /// <returns>What happened, for the diagnostic log line.</returns>
        private static Diag.SweepResult CheckPart(Situation s, RaycastHit hit, Part part, Vector3 relative, Vector3 dir, float radius,
            float excess, ref ImpactEvent best)
        {
            float speed = relative.magnitude;
            string category = KspHelpers.IsKerbal(part) ? HitCategory.Kerbals : HitCategory.Craft;
            float tti = Mathf.Max(0f, hit.distance - excess) / speed;
            Diag.SweepResult result = Diag.SweepResult.Nothing;
            result.Distance = hit.distance;
            result.Part = part;
            result.Tti = tti;
            if (!HitCategory.IsWatched(category))
            {
                result.Outcome = "watch off";
                return result;
            }
            if (IsTooLate(s, tti, best))
            {
                result.Outcome = tti > s.LookAhead ? "beyond" : "later";
                return result;
            }

            Vector3 normal;
            string kind = SurfaceNormal(hit, s.Origin, dir, radius, out normal);
            WeakPart own = WeakestTowards(s, -normal);
            Rigidbody otherBody = hit.collider.attachedRigidbody;
            ImpactEvent found = Prediction(HitSource.Part, category, tti, own);
            SetBreakSpeed(ref found, Thresholds.BreakSpeed(own.Tolerance, otherBody != null ? otherBody.mass : 0f),
                Thresholds.BreakSpeed(Thresholds.PartTolerance(part), s.Own.HeaviestBody));
            found.NormalSpeed = -Vector3.Dot(relative, normal);
            found.Speed = found.NormalSpeed;
            found.What = KspHelpers.PartName(part);
            found.WhatTitle = KspHelpers.PartTitle(part);
            found.Layer = hit.collider.gameObject.layer;
            found.NormalKind = kind;
            found.Radius = radius;
            result.NormalSpeed = found.NormalSpeed;
            result.Threshold = found.Threshold;

            // Below the floor only a fragile part can trigger; it has a lower floor of its own.
            bool belowFloor = speed < Thresholds.Floor;
            if (!belowFloor)
            {
                Consider(found, ref best);
                if (found.NormalSpeed >= found.Threshold)
                {
                    result.Outcome = "part";
                    return result;
                }
            }

            // Solar panels and the like: KSP compares the full relative speed.
            float deployBreak = Thresholds.DeployableBreak(part);
            if (found.NormalSpeed <= 0f)
            {
                result.Outcome = "moving away";
                return result;
            }
            if (deployBreak >= Thresholds.NoBreak)
            {
                result.Outcome = (belowFloor ? "below floor" : "below") + ", not fragile or broken";
                return result;
            }
            found.Source = HitSource.Deployable;
            found.Side = "other";
            found.BreakSpeed = deployBreak;
            found.Threshold = Thresholds.DeployableTrigger(deployBreak);
            found.Speed = speed;
            Consider(found, ref best);
            result.DeployThreshold = found.Threshold;
            result.Outcome = speed >= found.Threshold ? "deployable" : "below";
            return result;
        }

        /// <summary>The Watch button another craft belongs to.</summary>
        private static string CategoryOf(Vessel other)
        {
            return other.isEVA ? HitCategory.Kerbals : HitCategory.Craft;
        }

        /// <summary>
        /// Puts a craft into <see cref="nearCraft"/>, sorted by distance. When the list is full, the furthest one drops out.
        /// </summary>
        private static void AddNear(Vessel other, float gap, ref int nearCount)
        {
            if (nearCount == MaxRelativeSweeps)
            {
                if (gap >= nearGap[nearCount - 1])
                {
                    return;
                }
                nearCount--;
            }
            int at = nearCount;
            nearCount++;
            for (; at > 0 && nearGap[at - 1] > gap; at--)
            {
                nearCraft[at] = nearCraft[at - 1];
                nearGap[at] = nearGap[at - 1];
            }
            nearCraft[at] = other;
            nearGap[at] = gap;
        }

        // ----- Building and comparing events -----

        /// <summary>A new prediction with the fields every rule sets.</summary>
        private static ImpactEvent Prediction(string source, string category, float tti, WeakPart own)
        {
            ImpactEvent found = ImpactEvent.None;
            found.Hit = true;
            found.Predicted = true;
            found.Source = source;
            found.Category = category;
            found.Tti = tti;
            found.OwnPart = own.Name;
            found.OwnTitle = own.Title;
            return found;
        }

        /// <summary>
        /// Sets break speed, threshold and side for a hit in which either side can break: the weaker one decides.
        /// </summary>
        private static void SetBreakSpeed(ref ImpactEvent found, float ownBreak, float otherBreak)
        {
            found.BreakSpeed = Mathf.Min(ownBreak, otherBreak);
            found.Threshold = Thresholds.Trigger(found.BreakSpeed);
            found.Side = ownBreak <= otherBreak ? "own" : "other";
        }

        /// <summary>
        /// A hit outside the look-ahead, or after the best one so far. When near misses are wanted, later hits stay interesting.
        /// </summary>
        private static bool IsTooLate(Situation s, float tti, ImpactEvent best)
        {
            return tti > s.LookAhead || (!s.WantNearMisses && best.Hit && tti >= best.Tti);
        }

        /// <summary>
        /// Notes how close to its threshold a hit is, and keeps it as the best one when it is hard enough and comes first.
        /// </summary>
        private static void Consider(ImpactEvent found, ref ImpactEvent best)
        {
            if (found.Threshold > 0f)
            {
                nearRatio = Mathf.Max(nearRatio, found.Compared / found.Threshold);
            }
            if (found.Compared >= found.Threshold && (!best.Hit || found.Tti < best.Tti))
            {
                best = found;
            }
        }

        // ----- Geometry -----

        /// <summary>
        /// The own part that breaks first in a hit in this direction: the weakest of those that can touch first, or the weakest
        /// of the whole craft while its shape is not known yet.
        /// </summary>
        private static WeakPart WeakestTowards(Situation s, Vector3 direction)
        {
            return WeakestTowards(s.Vessel, s.Own, direction);
        }

        /// <summary>The same for callers outside this class.</summary>
        internal static WeakPart WeakestTowards(Vessel vessel, CraftInfo own, Vector3 direction)
        {
            WeakPart weakest;
            return Shape.WeakestInFront(vessel, direction, Settings.ContactBand, out weakest) ? weakest : own.Weakest;
        }

        /// <summary>
        /// Unity's sphere cast into <see cref="hits"/>. Unity silently drops hits that do not fit into the buffer, and on a
        /// large craft your own parts could fill it, so a full buffer is doubled and the cast repeated.
        /// </summary>
        /// <returns>The number of hits.</returns>
        private static int Sweep(Vector3 origin, float radius, Vector3 dir, float length)
        {
            int count = Physics.SphereCastNonAlloc(origin, radius, dir, hits, length, SweepMask, QueryTriggerInteraction.Ignore);
            while (count == hits.Length && hits.Length < MaxHits)
            {
                hits = new RaycastHit[hits.Length * 2];
                count = Physics.SphereCastNonAlloc(origin, radius, dir, hits, length, SweepMask, QueryTriggerInteraction.Ignore);
            }
            return count;
        }

        /// <summary>The size of the sphere for a sweep in this direction: half the craft's width across it.</summary>
        /// <param name="vessel">The craft.</param>
        /// <param name="dir">The direction of the sweep.</param>
        /// <param name="excess">
        /// How far the craft sticks out ahead of the sphere, in metres. A long thin rocket touches well before its sphere does,
        /// so the time to impact is shortened by this.
        /// </param>
        private static float SweepGeometry(Vessel vessel, Vector3 dir, out float excess)
        {
            float halfWidth;
            float front;
            if (!Shape.Profile(vessel, dir, out halfWidth, out front))
            {
                excess = 0f; // shape not known yet
                return SweepRadius(vessel);
            }
            float radius = LimitRadius(halfWidth, vessel);
            excess = Mathf.Max(0f, front - radius);
            return radius;
        }

        /// <summary>
        /// A simpler size, for other craft and while the shape is not known: half the vessel's largest dimension.
        /// </summary>
        internal static float SweepRadius(Vessel vessel)
        {
            Vector3 size = vessel.vesselSize;
            return LimitRadius(Mathf.Max(size.x, Mathf.Max(size.y, size.z)) * 0.5f, vessel);
        }

        /// <summary>
        /// Keeps a radius between the limits, and below 80 percent of the height above the terrain. A sphere that already touches
        /// the ground at the start of a sweep would not report it.
        /// </summary>
        private static float LimitRadius(float radius, Vessel vessel)
        {
            radius = Mathf.Clamp(radius, MinRadius, MaxRadius);
            float height = vessel.heightFromTerrain; // 0 or less when KSP does not know it
            return height > 0f ? Mathf.Min(radius, Mathf.Max(MinRadius, height * 0.8f)) : radius;
        }

        /// <summary>
        /// The direction a surface faces where the sphere meets it. The sphere cast gives one too, but at an edge (the joints of
        /// the runway!) that one points back at the sphere, as if the craft were about to hit a wall. So a ray is shot at the
        /// same collider, just past the point of contact, to find the face the craft would really meet.
        /// </summary>
        /// <returns>"face" when a ray found the face, "sphere" when the sphere cast's direction had to do. For the log.</returns>
        private static string SurfaceNormal(RaycastHit hit, Vector3 origin, Vector3 dir, float radius, out Vector3 normal)
        {
            Vector3 centre = origin + dir * hit.distance; // the sphere at the moment of contact
            RaycastHit face;
            if (RayTo(hit.collider, centre, hit.point + dir * AimPastHit, radius, out face)
                || RayTo(hit.collider, centre, hit.point, radius, out face))
            {
                normal = face.normal;
                return "face";
            }
            normal = hit.normal;
            return "sphere";
        }

        /// <summary>Shoots a ray from one point towards another, against a single collider.</summary>
        private static bool RayTo(Collider collider, Vector3 from, Vector3 to, float radius, out RaycastHit face)
        {
            face = new RaycastHit();
            Vector3 way = to - from;
            float length = way.magnitude;
            return length >= 0.001f && collider.Raycast(new Ray(from, way / length), out face, length + radius + 0.5f);
        }
    }
}
