using System.Collections.Generic;
using UnityEngine;

namespace SlowMoImpacts
{
    /// <summary>
    /// Detailed log lines for finding out what happened in a crash; each starts with "diag: ". They are off by default and
    /// switched on with the checkbox "Diagnostics in log". While that is off, every method here returns at once, before any text
    /// is put together. Nothing in this class changes what the mod does.
    ///
    /// Fields that appear in many of the lines: rate = game speed, dtMs = length of a physics step in ms, t = game seconds since
    /// slow motion started, alt = height in m, owned = the part belongs to the crash that is going on, guard / push / jscale =
    /// state of RampGuard, PushLimit and JointScale.
    /// </summary>
    internal static class Diag
    {
        /// <summary>Limits how often one kind of line is written per session. A crash can cause thousands.</summary>
        private sealed class LineCap
        {
            /// <summary>Lines allowed.</summary>
            private readonly int max;

            /// <summary>Written once when they are used up.</summary>
            private readonly string farewell;

            /// <summary>Lines asked for so far.</summary>
            private int count;

            /// <summary>Makes a cap of this many lines per session.</summary>
            internal LineCap(int max, string farewell)
            {
                this.max = max;
                this.farewell = farewell;
            }

            /// <summary>Starts counting again.</summary>
            internal void Reset()
            {
                count = 0;
            }

            /// <summary>Counts one line. False when it must not be written.</summary>
            internal bool Allows()
            {
                count++;
                if (count == max + 1)
                {
                    Log.Info(farewell);
                }
                return count <= max;
            }
        }

        /// <summary>The last contact of a part, to explain why it was lost.</summary>
        private struct LastContact
        {
            /// <summary>Speed in m/s.</summary>
            internal float Speed;

            /// <summary>What it touched.</summary>
            internal string Other;

            /// <summary>Game time.</summary>
            internal float Time;
        }

        /// <summary>
        /// The nearest part a sweep towards another craft has met, and what became of it (see ImpactPredictor.CheckPart).
        /// </summary>
        internal struct SweepResult
        {
            /// <summary>Distance along the sweep in metres.</summary>
            internal float Distance;

            /// <summary>The part.</summary>
            internal Part Part;

            /// <summary>Game seconds to impact.</summary>
            internal float Tti;

            /// <summary>Speed into the surface in m/s.</summary>
            internal float NormalSpeed;

            /// <summary>Threshold for breaking something, in m/s.</summary>
            internal float Threshold;

            /// <summary>Threshold for a solar panel or the like, in m/s; -1 when there is none.</summary>
            internal float DeployThreshold;

            /// <summary>"part" or "deployable" when it triggered, otherwise why not.</summary>
            internal string Outcome;

            /// <summary>The sweep met nothing.</summary>
            internal static SweepResult Nothing
            {
                get { return new SweepResult { Distance = float.MaxValue, Tti = -1f, DeployThreshold = -1f, Outcome = "miss" }; }
            }
        }

        /// <summary>Contacts slower than this many m/s are remembered but not logged.</summary>
        private const float MinContactSpeed = 1f;

        /// <summary>
        /// Contacts from this many m/s on count as hard and have a cap of their own, so soft ones cannot use up their lines.
        /// </summary>
        private const float HardSpeed = 5f;

        /// <summary>Between crashes, contacts of the active craft are logged from this many m/s on.</summary>
        private const float TouchSpeed = 2f;

        /// <summary>Other craft are logged when they are closer than this many metres.</summary>
        private const float NearGap = 50f;

        /// <summary>Real seconds between two lines about the same thing.</summary>
        private const float RepeatSeconds = 0.5f;

        /// <summary>A contact explains the loss of a part for this many game seconds.</summary>
        private const float LastContactWindow = 0.5f;

        /// <summary>The largest physics step in seconds. Contacts closer together than this are taken as one moment.</summary>
        private const float OneStep = 0.02f;

        /// <summary>Cap for contacts from <see cref="HardSpeed"/> on.</summary>
        private static readonly LineCap hardContacts = new LineCap(60, "diag: contact lines capped at 60 for this session (5 m/s or more)");

        /// <summary>Cap for slower contacts.</summary>
        private static readonly LineCap softContacts = new LineCap(20, "diag: contact lines capped at 20 for this session (below 5 m/s)");

        /// <summary>Cap for lost parts.</summary>
        private static readonly LineCap losses = new LineCap(80, "diag: partlost lines capped at 80 for this session");

        /// <summary>Cap for decoupled parts.</summary>
        private static readonly LineCap decouples = new LineCap(40, "diag: decouple lines capped at 40 for this session");

        /// <summary>Cap for KSP's crash events.</summary>
        private static readonly LineCap crashEvents = new LineCap(30, "diag: crash event lines capped at 30");

        /// <summary>The last contact of each part, by flightID.</summary>
        private static readonly Dictionary<uint, LastContact> lastContact = new Dictionary<uint, LastContact>();

        /// <summary>For lines that repeat: the real time from which the next one is allowed.</summary>
        private static readonly Dictionary<string, float> nextLine = new Dictionary<string, float>();

        /// <summary>Game time when slow motion last started; -1 when it has not in this scene.</summary>
        private static float sessionStart = -1f;

        /// <summary>The line about Unity's physics settings has been written in this scene.</summary>
        private static bool physicsLogged;

        /// <summary>The player has switched diagnostics on.</summary>
        private static bool On
        {
            get { return Settings.DiagnosticsOn; }
        }

        /// <summary>A flight scene has started.</summary>
        internal static void SceneStart()
        {
            lastContact.Clear();
            nextLine.Clear();
            ResetCaps();
            sessionStart = -1f;
            physicsLogged = false;
            Build();
        }

        /// <summary>A slow-motion session has started.</summary>
        internal static void SessionStart()
        {
            ResetCaps();
            sessionStart = Time.time;
        }

        /// <summary>Allows every kind of line again.</summary>
        private static void ResetCaps()
        {
            hardContacts.Reset();
            softContacts.Reset();
            losses.Reset();
            decouples.Reset();
            crashEvents.Reset();
        }

        /// <summary>
        /// The checkbox was ticked in flight: writes the two header lines, so the log says which version and settings it is
        /// about.
        /// </summary>
        internal static void TurnedOn(Vessel vessel)
        {
            physicsLogged = false;
            Build();
            PhysicsSettings(vessel);
        }

        /// <summary>Header line: version and protections.</summary>
        private static void Build()
        {
            if (On)
            {
                Log.Info("diag: build version=" + typeof(Diag).Assembly.GetName().Version + " rampGuard=" + Settings.RampGuardOn
                    + " pushLimit=" + Settings.PushLimitOn + " rampFactor=" + Fmt.F2(WarpControl.RampFactor) + " jointScale=" + Settings.JointScaleOn);
            }
        }

        /// <summary>Header line, once per scene: Unity's physics settings as KSP has set them.</summary>
        internal static void PhysicsSettings(Vessel vessel)
        {
            if (!On || physicsLogged || vessel == null)
            {
                return;
            }
            physicsLogged = true;
            Rigidbody root = vessel.rootPart != null ? vessel.rootPart.rb : null;
            // "depenetration" stays in the line for the test script; Unity 2019.4 has no such global setting, only one per body.
            Log.Info("diag: physics depenetration=n/a rootBody=" + (root != null ? Fmt.ShortOrExponent(root.maxDepenetrationVelocity) : "none")
                + " bounce=" + Fmt.F2(Physics.bounceThreshold) + " iterations=" + Physics.defaultSolverIterations
                + " velocityIterations=" + Physics.defaultSolverVelocityIterations + " contactOffset=" + Fmt.F3(Physics.defaultContactOffset)
                + " vessel=" + NameOf(vessel));
        }

        /// <summary>A part has touched something.</summary>
        /// <param name="part">The part.</param>
        /// <param name="collision">Unity's description of the contact.</param>
        /// <param name="otherOwned">What it touched is a piece of the same crash.</param>
        /// <param name="crashOpen">
        /// A crash is going on (a report is open). Then the contacts of every craft are logged.
        /// </param>
        /// <param name="bound">The highest speed that was possible (see SlowMoController.ContactBound).</param>
        internal static void Contact(Part part, Collision collision, bool otherOwned, bool crashOpen, float bound)
        {
            if (!On)
            {
                return;
            }
            GameObject other = collision.collider.gameObject;
            Part otherPart = FlightGlobals.GetPartUpwardsCached(other);
            string otherName = otherPart != null ? KspHelpers.PartName(otherPart) : other.name;
            float speed = collision.relativeVelocity.magnitude;
            RememberContact(part, otherName, speed);

            bool write;
            if (!crashOpen)
            {
                write = part.vessel == FlightGlobals.ActiveVessel && speed >= TouchSpeed && Due("touch");
            }
            else if (speed < MinContactSpeed)
            {
                write = false;
            }
            else
            {
                write = (speed >= HardSpeed ? hardContacts : softContacts).Allows();
            }
            if (!write)
            {
                return;
            }

            // The deepest overlap: Unity gives a negative separation for bodies that are inside each other.
            float separation = 0f;
            // Whether the part's main collider is among those that touch: KSP's crash check treats the others differently.
            bool main = false;
            ContactPoint[] points = collision.contacts;
            for (int i = 0; points != null && i < points.Length; i++)
            {
                separation = Mathf.Min(separation, points[i].separation);
                main |= part.collider != null && points[i].thisCollider == part.collider;
            }
            Log.Info("diag: contact part=" + KspHelpers.PartName(part) + " other=" + otherName + " layer=" + other.layer + " owned=" + otherOwned
                + " speed=" + Fmt.F1(speed) + " bound=" + (bound < float.MaxValue ? Fmt.F1(bound) : "none") + " sep=" + Fmt.F3(separation) + " main=" + main
                + StepText() + AltitudeText(part) + ProtectionsText()
                + " vessel=" + NameOf(part.vessel) + " otherVessel=" + (otherPart != null ? NameOf(otherPart.vessel) : "-"));
        }

        /// <summary>Keeps the hardest contact of the part's latest moment.</summary>
        private static void RememberContact(Part part, string other, float speed)
        {
            LastContact before;
            if (!lastContact.TryGetValue(part.flightID, out before) || before.Time < Time.time - OneStep || before.Speed < speed)
            {
                lastContact[part.flightID] = new LastContact { Speed = speed, Other = other, Time = Time.time };
            }
        }

        /// <summary>A part, joint or gear was lost during a crash.</summary>
        internal static void PartLost(Part part, string cause, bool owned)
        {
            if (!On || !losses.Allows())
            {
                return;
            }
            string contact = "none";
            LastContact last;
            if (lastContact.TryGetValue(part.flightID, out last) && Time.time - last.Time <= LastContactWindow)
            {
                contact = last.Other + "@" + Fmt.F1(last.Speed) + " ago=" + Fmt.F3(Time.time - last.Time);
            }
            Log.Info("diag: partlost part=" + KspHelpers.PartName(part) + " cause=" + cause + " owned=" + owned
                + AltitudeText(part) + StepText() + ProtectionsText() + " lastContact=" + contact + " vessel=" + NameOf(part.vessel));
        }

        /// <summary>
        /// A part has separated from its parent during a crash. KSP does this for broken joints and for the children of a
        /// destroyed part.
        /// </summary>
        internal static void Decouple(Part part, bool owned)
        {
            if (!On || !decouples.Allows())
            {
                return;
            }
            Log.Info("diag: decouple part=" + KspHelpers.PartName(part) + " parent=" + (part.parent != null ? KspHelpers.PartName(part.parent) : "-")
                + " owned=" + owned + AltitudeText(part) + StepText() + ProtectionsText() + " vessel=" + NameOf(part.vessel));
        }

        /// <summary>How fast the active craft turns, at certain moments of a session.</summary>
        internal static void Spin(Vessel vessel, string at)
        {
            if (!On || vessel == null)
            {
                return;
            }
            Log.Info("diag: spin at=" + at + " angVel=" + Fmt.F2(vessel.angularVelocity.magnitude) + " srfSpeed=" + Fmt.F1((float)vessel.srfSpeed)
                + " rate=" + Fmt.Short(Time.timeScale) + " t=" + SinceStart() + " vessel=" + NameOf(vessel));
        }

        /// <summary>KSP has reported a crash.</summary>
        /// <param name="kind">Which of KSP's two events it was: "crash" or "collision".</param>
        /// <param name="part">The part that was destroyed.</param>
        /// <param name="other">KSP's name for what it hit.</param>
        /// <param name="active">The part was on the active craft.</param>
        /// <param name="armed">The event may start slow motion.</param>
        /// <param name="inSession">Slow motion is running already.</param>
        internal static void CrashEvent(string kind, Part part, string other, bool active, bool armed, bool inSession)
        {
            if (!On || !crashEvents.Allows())
            {
                return;
            }
            Log.Info("diag: crash event kind=" + kind + " part=" + KspHelpers.PartName(part) + " other=" + (other ?? "-") + " active=" + active
                + " armed=" + armed + " inSession=" + inSession + " rate=" + Fmt.Short(Time.timeScale) + " t=" + SinceStart());
        }

        /// <summary>
        /// At the start of a session: puts contact sensors on all craft nearby, so contacts of bystanders are logged too.
        /// </summary>
        internal static void Sensors()
        {
            if (!On)
            {
                return;
            }
            int added = 0;
            int vessels = 0;
            List<Vessel> loaded = FlightGlobals.VesselsLoaded;
            for (int i = 0; loaded != null && i < loaded.Count; i++)
            {
                if (!KspHelpers.IsInPhysics(loaded[i]))
                {
                    continue;
                }
                vessels++;
                for (int j = 0; j < loaded[i].parts.Count; j++)
                {
                    if (ContactSensor.AddTo(loaded[i].parts[j]))
                    {
                        added++;
                    }
                }
            }
            if (added > 0)
            {
                Log.Info("diag: sensors vessels=" + vessels + " added=" + added);
            }
        }

        /// <summary>Another craft is close.</summary>
        /// <param name="own">The active craft.</param>
        /// <param name="other">The other craft.</param>
        /// <param name="watched">Its Watch button is on.</param>
        /// <param name="candidate">It gets a sweep of its own in this step.</param>
        /// <param name="lookAhead">The look-ahead in game seconds.</param>
        internal static void Near(Vessel own, Vessel other, bool watched, bool candidate, float lookAhead)
        {
            if (!On)
            {
                return;
            }
            float gap = Vector3.Distance(own.CoM, other.CoM) - ImpactPredictor.SweepRadius(own) - ImpactPredictor.SweepRadius(other);
            if (gap > NearGap || !Due("near|" + other.id))
            {
                return;
            }
            float speed = (KspHelpers.ToV3(own.srf_velocity) - KspHelpers.ToV3(other.srf_velocity)).magnitude;
            Log.Info("diag: near gap=" + Fmt.F1(gap) + " rel=" + Fmt.F2(speed) + " reach=" + Fmt.F1(speed * lookAhead) + " watched=" + watched
                + " candidate=" + candidate + " eva=" + own.isEVA + " other=" + NameOf(other));
        }

        /// <summary>The result of a sweep towards another craft. A sweep that triggered is always logged.</summary>
        /// <param name="other">The other craft.</param>
        /// <param name="speed">Relative speed in m/s.</param>
        /// <param name="radius">Radius of the sphere in metres.</param>
        /// <param name="length">Length of the sweep in metres.</param>
        /// <param name="hits">Number of hits on the craft's parts.</param>
        /// <param name="nearest">The nearest of them.</param>
        internal static void Sweep(Vessel other, float speed, float radius, float length, int hits, SweepResult nearest)
        {
            if (!On)
            {
                return;
            }
            bool triggered = nearest.Outcome == HitSource.Part || nearest.Outcome == HitSource.Deployable;
            if (!Due("sweep|" + other.id) && !triggered)
            {
                return;
            }
            ModuleDeployablePart module = nearest.Part != null ? nearest.Part.FindModuleImplementing<ModuleDeployablePart>() : null;
            Log.Info("diag: sweep outcome=" + nearest.Outcome + " part=" + (nearest.Part != null ? KspHelpers.PartName(nearest.Part) : "none")
                + " state=" + (module != null ? module.deployState.ToString() : "-") + " hits=" + hits + " rel=" + Fmt.F2(speed)
                + " tti=" + Fmt.F2(nearest.Tti) + " normal=" + Fmt.F2(nearest.NormalSpeed) + " threshold=" + Fmt.F2(nearest.Threshold)
                + " deployThreshold=" + (nearest.DeployThreshold >= 0f ? Fmt.F2(nearest.DeployThreshold) : "none") + " radius=" + Fmt.F2(radius)
                + " length=" + Fmt.F1(length) + " other=" + NameOf(other));
        }

        /// <summary>Height above the ground of the vessel the part belongs to.</summary>
        private static string AltitudeText(Part part)
        {
            return " alt=" + Fmt.F1(part.vessel != null ? (float)part.vessel.radarAltitude : -1f);
        }

        /// <summary>Game speed and length of a physics step.</summary>
        private static string StepText()
        {
            return " rate=" + Fmt.Short(Time.timeScale) + " dtMs=" + Fmt.F2(Time.fixedDeltaTime * 1000f);
        }

        /// <summary>State of the three protections, and the time since the start.</summary>
        private static string ProtectionsText()
        {
            return " guard=" + RampGuard.Active + " push=" + PushLimit.Active + " jscale=" + Fmt.F2(JointScale.Applied) + " t=" + SinceStart();
        }

        /// <summary>True when a line of this kind was last written long enough ago; counts as written then.</summary>
        private static bool Due(string key)
        {
            float now = Time.realtimeSinceStartup;
            float next;
            if (nextLine.TryGetValue(key, out next) && now < next)
            {
                return false;
            }
            nextLine[key] = now + RepeatSeconds;
            return true;
        }

        /// <summary>Game seconds since slow motion started, or "-".</summary>
        private static string SinceStart()
        {
            return sessionStart >= 0f ? Fmt.F3(Time.time - sessionStart) : "-";
        }

        /// <summary>The vessel's name, or "-".</summary>
        private static string NameOf(Vessel vessel)
        {
            return vessel != null ? vessel.vesselName : "-";
        }
    }
}
