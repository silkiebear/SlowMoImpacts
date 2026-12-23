using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace SlowMoImpacts
{
    // Diagnostic log lines (spec S11). Off by default: the window checkbox " Diagnostics in log" (settings key diagnostics,
    // CHANGED 0.3.8.1) switches them on, also in mid-flight. Every method that logs or gathers data returns at once while the
    // setting is off; SceneStart and SessionStart only reset counters. Lines start "diag: " (spec L36 to L41, L46 to L50).
    internal static class Diag
    {
        private const int MaxHardContactLines = 60;  // per session, contacts at HardSpeed or more
        private const int MaxSoftContactLines = 20;  // per session, slower contacts
        private const int MaxLossLines = 80;         // per session
        private const int MaxDecoupleLines = 40;     // per session
        private const int MaxCrashLines = 30;        // per session
        private const float MinContactSpeed = 1f;    // m/s; slower contacts are remembered but not logged
        private const float HardSpeed = 5f;          // m/s
        private const float TouchSpeed = 2f;         // m/s; a contact of the active craft outside an incident (NEW 0.3.4.1)
        private const float NearGap = 50f;           // m between the two craft's sweep spheres
        private const float NearEvery = 0.5f;        // real seconds between two lines with the same key
        private const float LastContactWindow = 0.5f; // game seconds: a part lost this soon after a contact names that contact

        private struct LastContact
        {
            internal float Speed;
            internal string Other;
            internal float Time;
        }

        private static readonly Dictionary<uint, LastContact> lastContact = new Dictionary<uint, LastContact>();
        private static readonly Dictionary<string, float> nextLine = new Dictionary<string, float>();
        private static int hardLines;
        private static int softLines;
        private static int lossLines;
        private static int decoupleLines;
        private static int crashLines;
        private static float sessionStart = -1f;
        private static bool physicsLogged;

        private static bool On
        {
            get { return Settings.DiagnosticsOn; }
        }

        // The checkbox was ticked in flight: write the header lines (L36 and L46), so a log switched on late still names the
        // version, the settings and Unity's physics settings.
        internal static void TurnedOn(Vessel vessel)
        {
            physicsLogged = false;
            Build();
            PhysicsSettings(vessel);
        }

        // Line L36, once per flight scene and when the checkbox is ticked.
        internal static void Build()
        {
            if (!On)
            {
                return;
            }
            Log.Info("diag: build version=" + typeof(Diag).Assembly.GetName().Version + " rampGuard=" + Settings.RampGuardOn + " pushLimit=" + Settings.PushLimitOn
                + " rampFactor=" + F2(WarpControl.RampFactor) + " jointScale=" + Settings.JointScaleOn);
        }

        internal static void SceneStart()
        {
            lastContact.Clear();
            nextLine.Clear();
            hardLines = 0;
            softLines = 0;
            lossLines = 0;
            decoupleLines = 0;
            crashLines = 0;
            sessionStart = -1f;
            physicsLogged = false;
        }

        // A new session (also a merged one): the line caps start again.
        internal static void SessionStart()
        {
            hardLines = 0;
            softLines = 0;
            lossLines = 0;
            decoupleLines = 0;
            crashLines = 0;
            sessionStart = Time.time;
        }

        // Line L46 (NEW 0.3.4.1), once per flight scene when the mod first arms: Unity's physics settings as KSP left them, and the
        // push-apart limit of the active craft's root part. Answers whether the push limit (spec S4.10) changes anything.
        internal static void PhysicsSettings(Vessel vessel)
        {
            if (!On || physicsLogged || vessel == null)
            {
                return;
            }
            physicsLogged = true;
            Rigidbody root = vessel.rootPart != null ? vessel.rootPart.rb : null;
            // CHANGED 0.3.4.1 run 2 of 3d1 (19 Dec 2026): Physics.defaultMaxDepenetrationVelocity does not exist in KSP 1.12.5's
            // Unity 2019.4 (error CS0117), so "depenetration=" is always n/a; the real values are in " rootBody=" and in the push
            // line's "before=" (line L44).
            Log.Info("diag: physics depenetration=n/a"
                + " rootBody=" + (root != null ? PushLimit.Num(root.maxDepenetrationVelocity) : "none")
                + " bounce=" + F2(UnityEngine.Physics.bounceThreshold) + " iterations=" + UnityEngine.Physics.defaultSolverIterations
                + " velocityIterations=" + UnityEngine.Physics.defaultSolverVelocityIterations
                + " contactOffset=" + F3(UnityEngine.Physics.defaultContactOffset) + " vessel=" + VesselName(vessel));
        }

        // Line L38: a contact of a part with a sensor. incident = an incident is open (session, re-arm wait or the report's
        // pending time); then every craft's parts count (3d adds sensors to every loaded craft at a session start, see Sensors).
        // owned = the other part belongs to the same incident (a piece of the same craft). Outside an incident (NEW 0.3.4.1) only
        // contacts of the active craft at TouchSpeed or more, at most one line every NearEvery real seconds. bound (NEW 0.3.7.1) = the
        // highest speed the two craft's motion allows (spec S2.3e); speed= stays Unity's own value here.
        internal static void Contact(Part part, Collision collision, bool owned, bool incident, float bound)
        {
            if (!On || part == null || collision == null)
            {
                return;
            }
            float speed = collision.relativeVelocity.magnitude;
            Collider other = collision.collider;
            Part otherPart = other != null ? FlightGlobals.GetPartUpwardsCached(other.gameObject) : null;
            string otherName = otherPart != null ? ImpactPredictor.PartName(otherPart) : (other != null ? other.gameObject.name : "none");
            LastContact last;
            last.Speed = speed;
            last.Other = otherName;
            last.Time = Time.time;
            LastContact before;
            if (!lastContact.TryGetValue(part.flightID, out before) || before.Time < Time.time - 0.02f || before.Speed < speed)
            {
                lastContact[part.flightID] = last;
            }
            if (!incident)
            {
                if (part.vessel != FlightGlobals.ActiveVessel || speed < TouchSpeed || !Due("touch"))
                {
                    return;
                }
            }
            else
            {
                if (speed < MinContactSpeed)
                {
                    return;
                }
                if (speed >= HardSpeed)
                {
                    hardLines++;
                    if (hardLines > MaxHardContactLines)
                    {
                        if (hardLines == MaxHardContactLines + 1)
                        {
                            Log.Info("diag: contact lines capped at " + MaxHardContactLines + " for this session (5 m/s or more)");
                        }
                        return;
                    }
                }
                else
                {
                    softLines++;
                    if (softLines > MaxSoftContactLines)
                    {
                        if (softLines == MaxSoftContactLines + 1)
                        {
                            Log.Info("diag: contact lines capped at " + MaxSoftContactLines + " for this session (below 5 m/s)");
                        }
                        return;
                    }
                }
            }
            float separation = 0f;
            ContactPoint[] points = collision.contacts;
            if (points != null)
            {
                for (int i = 0; i < points.Length; i++)
                {
                    if (points[i].separation < separation)
                    {
                        separation = points[i].separation;
                    }
                }
            }
            string otherVessel = otherPart != null && otherPart.vessel != null ? otherPart.vessel.vesselName : "-";
            Log.Info("diag: contact part=" + ImpactPredictor.PartName(part) + " other=" + otherName + " layer=" + (other != null ? other.gameObject.layer : -1)
                + " owned=" + owned + " speed=" + F1(speed) + " bound=" + (bound < float.MaxValue ? F1(bound) : "none") + " sep=" + F3(separation)
                + " rate=" + Rate() + " dtMs=" + F2(Time.fixedDeltaTime * 1000f)
                + " alt=" + F1(Alt(part.vessel)) + " guard=" + RampGuard.Active + " push=" + PushLimit.Active + " jscale=" + F2(JointScale.Applied) + " t=" + Since()
                + " vessel=" + VesselName(part.vessel) + " otherVessel=" + otherVessel);
        }

        // Line L39: a part is lost while an incident is open (cause die, joint or gear), with the contact that came just before.
        // owned (NEW 0.3.4.1) = the part belongs to the incident craft; other craft's parts are logged too (3c2: resting debris on
        // the launch pad exploded during a kerbal's slow motion).
        internal static void PartLost(Part part, string cause, bool owned)
        {
            if (!On || part == null)
            {
                return;
            }
            lossLines++;
            if (lossLines > MaxLossLines)
            {
                if (lossLines == MaxLossLines + 1)
                {
                    Log.Info("diag: partlost lines capped at " + MaxLossLines + " for this session");
                }
                return;
            }
            string contact = "none";
            LastContact last;
            if (lastContact.TryGetValue(part.flightID, out last) && Time.time - last.Time <= LastContactWindow)
            {
                contact = last.Other + "@" + F1(last.Speed) + " ago=" + F3(Time.time - last.Time);
            }
            Log.Info("diag: partlost part=" + ImpactPredictor.PartName(part) + " cause=" + cause + " owned=" + owned + " alt=" + F1(Alt(part.vessel))
                + " rate=" + Rate() + " dtMs=" + F2(Time.fixedDeltaTime * 1000f) + " guard=" + RampGuard.Active + " push=" + PushLimit.Active
                + " jscale=" + F2(JointScale.Applied) + " t=" + Since() + " lastContact=" + contact + " vessel=" + VesselName(part.vessel));
        }

        // Line L47 (NEW 0.3.4.1): a part is decoupled while an incident is open (KSP's GameEvents.onPartDeCouple, fired in
        // Part.decouple; K from the Part.cs decompile: a joint that breaks ends in decouple, and Part.Die decouples the children).
        // 3c2: a remnant split into new vessels about 0.2 real s before its first part died, with no joint-break event.
        internal static void Decouple(Part part, bool owned)
        {
            if (!On || part == null)
            {
                return;
            }
            decoupleLines++;
            if (decoupleLines > MaxDecoupleLines)
            {
                if (decoupleLines == MaxDecoupleLines + 1)
                {
                    Log.Info("diag: decouple lines capped at " + MaxDecoupleLines + " for this session");
                }
                return;
            }
            string parent = part.parent != null ? ImpactPredictor.PartName(part.parent) : "-";
            Log.Info("diag: decouple part=" + ImpactPredictor.PartName(part) + " parent=" + parent + " owned=" + owned + " alt=" + F1(Alt(part.vessel))
                + " rate=" + Rate() + " dtMs=" + F2(Time.fixedDeltaTime * 1000f) + " guard=" + RampGuard.Active + " push=" + PushLimit.Active
                + " jscale=" + F2(JointScale.Applied) + " t=" + Since() + " vessel=" + VesselName(part.vessel));
        }

        // Line L48 (NEW 0.3.4.1): how fast the active craft turns (rad/s) at a session start, when the ramp is done, when the
        // ramp guard ends and when the session ends (3c2 T4: guarded remnants spun improbably fast).
        internal static void Spin(Vessel vessel, string at)
        {
            if (!On || vessel == null)
            {
                return;
            }
            Log.Info("diag: spin at=" + at + " angVel=" + F2(vessel.angularVelocity.magnitude) + " srfSpeed=" + F1((float)vessel.srfSpeed)
                + " rate=" + Rate() + " t=" + Since() + " vessel=" + VesselName(vessel));
        }

        // Line L49 (NEW 0.3.4.1): KSP's crash or collision event (GameEvents.onCrash, onCollision) for a part of the active craft
        // or of an open incident. 3c2 T8: KSP's Collision Enhancer exploded a falling rocket's probe core at 94 m/s before any
        // Unity collision, so the mod saw no contact. active = the part was on the active craft; armed = the mod could start.
        internal static void CrashEvent(string kind, Part part, string other, bool active, bool armed, bool inSession)
        {
            if (!On)
            {
                return;
            }
            crashLines++;
            if (crashLines > MaxCrashLines)
            {
                if (crashLines == MaxCrashLines + 1)
                {
                    Log.Info("diag: crash event lines capped at " + MaxCrashLines);
                }
                return;
            }
            Log.Info("diag: crash event kind=" + kind + " part=" + (part != null ? ImpactPredictor.PartName(part) : "none") + " other=" + (other ?? "-")
                + " active=" + active + " armed=" + armed + " inSession=" + inSession + " rate=" + Rate() + " t=" + Since());
        }

        // Line L50 (NEW 0.3.4.1): at a session start, a contact sensor on every part of every loaded, unpacked craft, so contacts of
        // bystanders (resting debris, other craft) reach line L38. The sensors stay; the controller ignores contacts of craft that
        // are not the active one outside an incident.
        internal static void Sensors()
        {
            if (!On)
            {
                return;
            }
            List<Vessel> loaded = FlightGlobals.VesselsLoaded;
            if (loaded == null)
            {
                return;
            }
            int added = 0;
            int vessels = 0;
            for (int i = 0; i < loaded.Count; i++)
            {
                Vessel v = loaded[i];
                if (v == null || !v.loaded || v.packed || v.parts == null)
                {
                    continue;
                }
                vessels++;
                for (int j = 0; j < v.parts.Count; j++)
                {
                    Part p = v.parts[j];
                    if (p != null && p.gameObject != null && p.gameObject.GetComponent<ContactSensor>() == null)
                    {
                        p.gameObject.AddComponent<ContactSensor>();
                        added++;
                    }
                }
            }
            if (added > 0)
            {
                Log.Info("diag: sensors vessels=" + vessels + " added=" + added);
            }
        }

        // Line L40: another loaded craft within NearGap metres (gap between the two sweep spheres). candidate = it gets the
        // relative sweep this step (spec S2.4f). At most every NearEvery real seconds per other craft.
        internal static void Near(Vessel own, Vessel other, bool watched, bool candidate, float lookAhead)
        {
            if (!On || own == null || other == null)
            {
                return;
            }
            float gap = Vector3.Distance(own.CoM, other.CoM) - ImpactPredictor.SweepRadius(own) - ImpactPredictor.SweepRadius(other);
            if (gap > NearGap || !Due("near|" + other.id))
            {
                return;
            }
            float rel = (ImpactPredictor.ToV3(own.srf_velocity) - ImpactPredictor.ToV3(other.srf_velocity)).magnitude;
            Log.Info("diag: near gap=" + F1(gap) + " rel=" + F2(rel) + " reach=" + F1(rel * lookAhead) + " watched=" + watched + " candidate=" + candidate
                + " eva=" + own.isEVA + " other=" + VesselName(other));
        }

        // Line L41: the result of one relative sweep against `other` (spec S2.4f): the nearest of its parts that the sphere
        // met, how it compared, and why it did or did not trigger. At most every NearEvery real seconds per other craft, except a
        // trigger, which is always logged.
        internal static void Sweep(Vessel other, float relSpeed, float radius, float length, int hitsOnOther, Part nearest, float tti,
            float normalSpeed, float threshold, float deployThreshold, string outcome)
        {
            if (!On || other == null)
            {
                return;
            }
            bool trigger = outcome == "part" || outcome == "deployable";
            if (!Due("sweep|" + other.id) && !trigger)
            {
                return;
            }
            Log.Info("diag: sweep outcome=" + outcome + " part=" + (nearest != null ? ImpactPredictor.PartName(nearest) : "none")
                + " state=" + DeployState(nearest) + " hits=" + hitsOnOther + " rel=" + F2(relSpeed) + " tti=" + F2(tti) + " normal=" + F2(normalSpeed)
                + " threshold=" + F2(threshold) + " deployThreshold=" + (deployThreshold >= 0f ? F2(deployThreshold) : "none")
                + " radius=" + F2(radius) + " length=" + F1(length) + " other=" + VesselName(other));
        }

        private static bool Due(string key)
        {
            float now = Time.realtimeSinceStartup;
            float next;
            if (nextLine.TryGetValue(key, out next) && now < next)
            {
                return false;
            }
            nextLine[key] = now + NearEvery;
            return true;
        }

        private static string DeployState(Part part)
        {
            if (part == null)
            {
                return "-";
            }
            ModuleDeployablePart module = part.FindModuleImplementing<ModuleDeployablePart>();
            return module != null ? module.deployState.ToString() : "-";
        }

        private static float Alt(Vessel vessel)
        {
            return vessel != null ? (float)vessel.radarAltitude : -1f;
        }

        private static string VesselName(Vessel vessel)
        {
            return vessel != null ? vessel.vesselName : "-";
        }

        private static string Since()
        {
            return sessionStart >= 0f ? F3(Time.time - sessionStart) : "-";
        }

        private static string Rate()
        {
            return Time.timeScale.ToString("0.###", CultureInfo.InvariantCulture);
        }

        private static string F1(float v)
        {
            return v.ToString("0.0", CultureInfo.InvariantCulture);
        }

        private static string F2(float v)
        {
            return v.ToString("0.00", CultureInfo.InvariantCulture);
        }

        private static string F3(float v)
        {
            return v.ToString("0.000", CultureInfo.InvariantCulture);
        }
    }
}
