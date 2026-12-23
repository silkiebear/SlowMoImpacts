using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using UnityEngine;

namespace SlowMoImpacts
{
    // Flight-scene controller (spec S2 to S6, version 0.3.7.1): owns the toolbar button, the settings window, the contact sensors,
    // the arming rules, the slow-motion session, the part-loss trigger and the impact report. One instance per flight scene.
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class SlowMoController : MonoBehaviour
    {
        internal static SlowMoController Instance;

        // Re-arm (spec S5.2, CHANGED 0.3.1.1, owner 12 Dec 2026): during the wait a new hit starts slow motion at once only when
        // it is at least BypassLast times the speed of the last trigger AND the player did not end the last session himself.
        // K from 2e2: the old second rule (2 x its own threshold) was true in almost every crash, so "/" or "x" was undone
        // within half a second, again and again (44 bypasses). Every session end the player makes (back to 1x, time warp,
        // another warp set) now waits for the plain re-arm rule.
        internal const float BypassLast = 1.5f;

        // Report merge (spec S6.5, NEW 0.3.3.1, owner 16 Dec 2026, after 3b2 T10 gave two reports for one crash): after the
        // re-arm the incident's report stays open at least this many REAL seconds; a new session of the same craft or of a remnant
        // of it in that time is added to the report. CHANGED 0.3.4.1 (owner 18 Dec 2026, after 3c2 T5: a remnant glided on for 26
        // to 40 real s, so every remnant run gave two reports): after ReportMergeSeconds the report waits until every loaded
        // piece of the incident moves slower than RestSpeed, at most ReportMaxPendingSeconds in all.
        // CHANGED 0.3.7.1 (owner 19 Dec 2026, after 3f2 T8 drop 1: a piece kept moving for 55 real s, so the report came only at
        // the revert): at most 20 real s instead of 60, and the pieces still moving are named in the log (line L43).
        internal const float ReportMergeSeconds = 5f;
        internal const float ReportMaxPendingSeconds = 20f;
        private const int MaxMovingNames = 4;          // pieces named on the "report: rest cap reached" and "still moving" lines
        internal const float RestSpeed = 1f;          // m/s, surface speed
        private const float RestCheckEvery = 0.25f;   // real seconds

        // Contact speed bound (spec S2.3e, NEW 0.3.7.1, owner 19 Dec 2026 after 3f2 T6: "fix the report as well"). K from 3f2: contacts
        // of the rover's LT-1 landing struts reported 61 to 210 m/s while the rover moved at 8 to 50 m/s and turned at 1 to 9 rad/s;
        // three of them bypassed the re-arm wait and one became the report's "Hardest hit: 206 m/s". A contact's speed is limited to
        // BoundFactor x (the two craft's relative surface speed + each craft's turn rate x half its size) + BoundMargin.
        internal const float BoundFactor = 1f;
        internal const float BoundMargin = 10f;       // m/s; also covers a step of gravity and the craft's speed being a step old

        private LauncherButton button;
        private SettingsWindow window;

        private Vessel watched;              // the active vessel the sensors and arming refer to
        private float offRailsSince;         // real time when the watched vessel was last loaded, unpacked or switched to
        private float sceneStart;
        private bool sceneEnding;
        private bool armedLogged;
        private bool rearmPending;           // after a session: wait until the danger has been gone for a while (spec S5.2)
        private float lastConditionTime = -1000f;
        private float sessionEndTime = -1000f;
        private float lastTriggerSpeed;      // compared speed of the last trigger that started a session
        private bool endedByPlayer;          // the last session was ended by the player (no bypass during this wait)
        private float sessionDangerTime;     // game time (Time.time) of the last danger during the session (auto-end, spec S4.7)
        private bool prevSplashed;
        private double prevVerticalSpeed;
        private float nextSensorSync;
        private bool warningRefreshed;
        private string thresholdLogged = "";  // last "threshold:" line text, so it is logged only when it changes
        private Vessel evaLogged;            // the EVA kerbal whose "eva:" line was logged
        private string warpLogged = "";      // last "warp:" line text (NEW 0.3.2.1), so a repeat is not logged
        // One-time first-flight message (spec S6.7, NEW 0.3.2.1): shown this many real seconds after the flight scene starts.
        private const float WelcomeDelay = 6f;

        private ImpactReport report;         // the incident's record (spec S6.5): from the first session until its pieces rest
                                             // after the re-arm; else null
        private float reportPendingSince = -1f; // real time of the re-arm that started the pending time (spec S6.5); -1 = none
        private float nextRestCheck;
        private bool wasRamping;              // for the "diag: spin at=ramp done" line (diagnostics)

        // Parts of the watched craft that died in the last moments (NEW 0.3.4.1, spec S2.3d): KSP's crash event comes after
        // Part.Die, when the part may already have left the craft. flightID -> real time of onPartWillDie.
        private readonly Dictionary<uint, float> diedOnWatched = new Dictionary<uint, float>();
        private const float DiedWindow = 0.5f;

        // Landing gear damage (spec S2.8): ModuleWheelDamage's public field isDamaged, read by name (the second and last
        // reflection in the plugin, spec S7.1).
        private readonly List<PartModule> gearModules = new List<PartModule>();
        private readonly List<bool> gearWasDamaged = new List<bool>();
        private Vessel gearVessel;
        private int gearPartCount = -1;
        private static FieldInfo gearField;
        private static Type gearFieldType;
        private static bool gearFieldMissingLogged;

        // Prediction timing (spec S9, line "perf:").
        private long predictTicks;
        private long predictMaxTicks;
        private int predictCalls;

        private void Start()
        {
            try
            {
                Instance = this;
                Log.ResetScene();
                Thresholds.Clear();
                Log.Info("scene: flight start");
                RampGuard.Stop("scene");
                PushLimit.Stop("scene");
                JointScale.Stop("scene");
                Diag.SceneStart();
                Diag.Build();
                sceneStart = Time.realtimeSinceStartup;
                offRailsSince = sceneStart;

                window = new SettingsWindow(DescribeStatus, OnWindowSwitch);
                button = new LauncherButton(OnButtonLeftClick, OnButtonRightClick);
                button.Start();

                GameEvents.onVesselGoOffRails.Add(OnVesselGoOffRails);
                GameEvents.onVesselChange.Add(OnVesselChange);
                GameEvents.onGameSceneLoadRequested.Add(OnGameSceneLoadRequested);
                GameEvents.onPartWillDie.Add(OnPartWillDie);
                GameEvents.onJointBreak.Add(OnJointBreak);
                GameEvents.onTimeWarpRateChanged.Add(OnWarpChanged);
                GameEvents.onCrash.Add(OnCrashEvent);
                GameEvents.onCollision.Add(OnCollisionEvent);
                GameEvents.onPartDeCouple.Add(OnPartDeCouple);
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.Start", e);
            }
        }

        private void OnDestroy()
        {
            try
            {
                GameEvents.onVesselGoOffRails.Remove(OnVesselGoOffRails);
                GameEvents.onVesselChange.Remove(OnVesselChange);
                GameEvents.onGameSceneLoadRequested.Remove(OnGameSceneLoadRequested);
                GameEvents.onPartWillDie.Remove(OnPartWillDie);
                GameEvents.onJointBreak.Remove(OnJointBreak);
                GameEvents.onTimeWarpRateChanged.Remove(OnWarpChanged);
                GameEvents.onCrash.Remove(OnCrashEvent);
                GameEvents.onCollision.Remove(OnCollisionEvent);
                GameEvents.onPartDeCouple.Remove(OnPartDeCouple);
                EndSession("destroy");
                RampGuard.Stop("scene");
                PushLimit.Stop("scene");
                JointScale.Stop("scene");
                if (window != null)
                {
                    window.Destroy();
                }
                if (button != null)
                {
                    button.Destroy();
                }
                LogPerf();
                Thresholds.Clear();
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.OnDestroy", e);
            }
            if (Instance == this)
            {
                Instance = null;
            }
        }

        private void OnGameSceneLoadRequested(GameScenes scene)
        {
            try
            {
                sceneEnding = true;
                EndSession("scene");
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.OnGameSceneLoadRequested", e);
            }
        }

        // Ends our session (if one runs) and closes the incident's report (scene change, scene end, mod switched off).
        private void EndSession(string reason)
        {
            if (WarpControl.InSession)
            {
                WarpControl.End(reason);
                if (report != null)
                {
                    report.SessionEnded(reason);
                }
            }
            CloseReport(reason);
        }

        // closed: rearm | scene | destroy | disabled.
        private void CloseReport(string closed)
        {
            if (report == null)
            {
                return;
            }
            // NEW 0.3.7.1 (line L43): a pending report closed by anything but the re-arm path names what was still moving.
            if (reportPendingSince > 0f && closed != "rearm")
            {
                int moving = MovingPieces();
                if (moving > 0)
                {
                    Log.Info("report: still moving at close moving=" + moving + " after=" + F1(Time.realtimeSinceStartup - reportPendingSince)
                        + " s pieces=" + MovingNames());
                }
            }
            ImpactReport r = report;
            report = null;
            reportPendingSince = -1f;
            r.Close(closed);
        }

        private void OnVesselGoOffRails(Vessel vessel)
        {
            try
            {
                if (vessel != null && vessel == FlightGlobals.ActiveVessel)
                {
                    ResetWatch(vessel);
                }
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.OnVesselGoOffRails", e);
            }
        }

        private void OnVesselChange(Vessel vessel)
        {
            try
            {
                ResetWatch(vessel);
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.OnVesselChange", e);
            }
        }

        private void ResetWatch(Vessel vessel)
        {
            watched = vessel;
            offRailsSince = Time.realtimeSinceStartup;
            armedLogged = false;
            thresholdLogged = "";
            nextSensorSync = 0f;
            prevSplashed = vessel != null && vessel.Splashed;
            prevVerticalSpeed = vessel != null ? vessel.verticalSpeed : 0.0;
        }

        private void Update()
        {
            try
            {
                string ended = WarpControl.CheckEnd();
                if (ended.Length > 0)
                {
                    Diag.Spin(FlightGlobals.ActiveVessel, "end");
                    if (report != null)
                    {
                        report.SessionEnded(ended);
                    }
                    if (ended == "scene")
                    {
                        CloseReport("scene");
                    }
                    // Back to 1x, time warp or another warp set: the player's own choice (spec S5.2). "auto" (the mod's own
                    // end, S4.7) and "scene" are not.
                    endedByPlayer = ended == "warp 1x" || ended == "rails" || ended == "set changed";
                    BeginRearm();
                }

                // End of the report's pending time (spec S6.5, CHANGED 0.3.4.1): no new session came and every piece rests, or the
                // longest wait is over, so the incident is over.
                if (report != null && reportPendingSince > 0f && !WarpControl.InSession)
                {
                    CheckReportRest();
                }

                WarpControl.UpdateWarningPopup(Settings.Enabled);
                // TimeWarp copies KSP's setting into its own field in its Start; apply once more a few seconds in,
                // in case that ran after the first apply.
                if (!warningRefreshed && Time.realtimeSinceStartup - sceneStart > 5f)
                {
                    warningRefreshed = true;
                    WarpControl.ForgetWarningState();
                    WarpControl.UpdateWarningPopup(Settings.Enabled);
                }

                if (!Settings.WelcomeShown && Time.realtimeSinceStartup - sceneStart > WelcomeDelay)
                {
                    ShowWelcome();
                }

                if (button != null)
                {
                    button.SetState(Settings.Enabled, Settings.TriggerBeforeImpact);
                }
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.Update", e);
            }
        }

        private void FixedUpdate()
        {
            try
            {
                // Ramp into the slowest step, one step of WarpControl.RampFactor per physics step (spec S4.1a).
                WarpControl.Ramp();
                // Ramp guard (spec S4.9, NEW 0.3.3.1): holds KSP's collision-damage pause through the ramp of a predicted start.
                RampGuard.Step();
                // (The own-pieces guard of the 0.3.5.1 test build, spec S4.11, was removed in 0.3.6.1: no effect in 3e2.)
                // Push limit (spec S4.10, NEW 0.3.4.1): a gentler push apart for every loaded body during the session.
                PushLimit.Step();
                // Joint scale (spec S4.12, NEW 0.3.7.1): joints as strong, for the shorter step, as at normal speed; runs on after the
                // session until the step is normal again.
                JointScale.Step();
                bool ramping = WarpControl.Ramping;
                if (wasRamping && !ramping && WarpControl.InSession)
                {
                    Diag.Spin(FlightGlobals.ActiveVessel, "ramp done");
                }
                wasRamping = ramping;

                Vessel vessel = FlightGlobals.ActiveVessel;
                if (vessel != watched)
                {
                    ResetWatch(vessel);
                }
                if (vessel == null)
                {
                    return;
                }

                bool splashed = vessel.Splashed;
                double vs = vessel.verticalSpeed;
                bool splashNow = splashed && !prevSplashed;
                double descentBefore = -prevVerticalSpeed;
                prevSplashed = splashed;
                prevVerticalSpeed = vs;

                if (!Settings.Enabled)
                {
                    return;
                }

                // Gear damage counts as a lost part (trigger when not in a session, report during one).
                PollGear(vessel);

                if (WarpControl.InSession)
                {
                    if (Settings.AutoEnd)
                    {
                        WatchSession(vessel);
                    }
                    return;
                }

                SyncSensors(vessel);
                // The craft's shape, a few parts per step (spec S2.2f).
                if (!vessel.packed)
                {
                    ImpactPredictor.Shape.Step(vessel);
                }

                if (!BasicArmed(vessel))
                {
                    return;
                }
                UpdateRearm();
                CraftInfo own = Thresholds.Info(vessel);
                LogThreshold(vessel, own);

                // Contact with water (spec S2.3b): KSP may judge splashdowns outside Unity's collision messages,
                // so a change to "splashed" while descending counts as a contact. Own side only (spec S2.2).
                if (splashNow && Settings.WatchWater)
                {
                    Vector3 up = vessel.mainBody != null
                        ? (vessel.CoM - ImpactPredictor.ToV3(vessel.mainBody.position)).normalized : Vector3.up;
                    string ownPart;
                    float ownTolerance = ImpactPredictor.OwnTolerance(vessel, -up, own, out ownPart);
                    float splashThreshold = Thresholds.Trigger(ownTolerance);
                    float descent = (float)descentBefore;
                    if (descent >= splashThreshold)
                    {
                        ImpactEvent splash = ImpactEvent.None;
                        splash.Hit = true;
                        splash.Predicted = false;
                        splash.Source = "splash";
                        splash.Speed = descent;
                        splash.NormalSpeed = descent;
                        splash.Threshold = splashThreshold;
                        splash.BreakSpeed = ownTolerance;
                        splash.Side = "own";
                        splash.OwnPart = ownPart;
                        splash.What = "water";
                        splash.Layer = 4;
                        splash.Category = "water";
                        Condition(splash, ownPart, vessel);
                        return;
                    }
                    if (rearmPending && descent >= ImpactPredictor.NearFactor * splashThreshold)
                    {
                        NoteDanger();
                    }
                }

                if (Settings.TriggerBeforeImpact)
                {
                    long t0 = Stopwatch.GetTimestamp();
                    ImpactEvent prediction = ImpactPredictor.Predict(vessel, Settings.LookAheadSeconds, rearmPending);
                    long dt = Stopwatch.GetTimestamp() - t0;
                    predictTicks += dt;
                    predictCalls++;
                    if (dt > predictMaxTicks)
                    {
                        predictMaxTicks = dt;
                    }
                    if (rearmPending && ImpactPredictor.NearRatio >= ImpactPredictor.NearFactor)
                    {
                        NoteDanger();
                    }
                    if (prediction.Hit)
                    {
                        Condition(prediction, prediction.OwnPart, vessel);
                    }
                }
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.FixedUpdate", e);
            }
        }

        // Called by ContactSensor (spec S2.3).
        internal void OnContact(Part part, Collision collision)
        {
            try
            {
                if (!Settings.Enabled || part == null || collision == null)
                {
                    return;
                }
                Collider other = collision.collider;
                if (other == null)
                {
                    return;
                }
                Part otherPart = FlightGlobals.GetPartUpwardsCached(other.gameObject);
                // NEW 0.3.7.1 (spec S2.3e): Unity's relative speed, limited to what the two craft's motion allows.
                float raw = collision.relativeVelocity.magnitude;
                float bound = ContactBound(part, otherPart);
                float hitSpeed = Mathf.Min(raw, bound);

                // Diagnostics (spec S11): every contact while an incident is open, and (NEW 0.3.4.1) the active craft's
                // contacts outside an incident.
                Diag.Contact(part, collision, report != null && report.Owns(otherPart), report != null, bound);

                // During a session: only remember the strongest contact of the craft's parts (spec S6.5).
                if (WarpControl.InSession)
                {
                    if (report != null && report.Owns(part) && !report.Owns(otherPart))
                    {
                        float hit = hitSpeed;
                        report.Contact(hit, otherPart != null ? ImpactPredictor.PartTitle(otherPart)
                            : ImpactReport.Surface(other.gameObject.name, other.gameObject.layer == 4));
                        if (hit >= ImpactPredictor.NearFactor * Thresholds.LowestFloor)
                        {
                            sessionDangerTime = Time.time; // the crash goes on: no auto-end yet (spec S4.7)
                        }
                    }
                    return;
                }

                // During the re-arm wait the open incident keeps its strongest contact too (spec S6.5, 0.3.1.1).
                if (report != null && report.Owns(part) && !report.Owns(otherPart))
                {
                    report.Contact(hitSpeed, otherPart != null ? ImpactPredictor.PartTitle(otherPart)
                        : ImpactReport.Surface(other.gameObject.name, other.gameObject.layer == 4));
                }

                Vessel vessel = FlightGlobals.ActiveVessel;
                if (vessel == null || part.vessel != vessel || !BasicArmed(vessel))
                {
                    return;
                }
                if (otherPart != null && otherPart.vessel == vessel)
                {
                    return;
                }
                if (IsClamp(part) || IsClamp(otherPart))
                {
                    return;
                }
                int layer = other.gameObject.layer;
                string category = otherPart != null ? (Thresholds.IsKerbal(otherPart) ? "kerbals" : "craft") : (layer == 4 ? "water" : "ground");
                if (!ImpactPredictor.Watched(category))
                {
                    return;
                }
                ContactPoint[] contacts = collision.contacts;
                if (contacts == null || contacts.Length == 0)
                {
                    return;
                }
                // KSP's own rule (spec S2.2, Part.HandleCollision): the relative speed, not only its normal part; CHANGED 0.3.7.1:
                // within the bound of spec S2.3e.
                float speed = hitSpeed;
                if (speed < Thresholds.LowestFloor * ImpactPredictor.NearFactor)
                {
                    return;
                }
                Collider thisCollider = contacts[0].thisCollider;
                Collider otherCollider = contacts[0].otherCollider;
                if (otherCollider == null)
                {
                    otherCollider = other;
                }

                // Own side: KSP skips the contact for this part when it is on its wheel collider.
                float ownBreak = float.MaxValue;
                if (thisCollider == null || !thisCollider.CompareTag(Thresholds.WheelTag))
                {
                    Rigidbody otherBody = other.attachedRigidbody;
                    ownBreak = Thresholds.BreakSpeed(Thresholds.PartTolerance(part), otherBody != null ? otherBody.mass : 0f);
                }
                // Other side, when it is a part of another craft or a kerbal.
                float otherBreak = float.MaxValue;
                if (otherPart != null && !otherCollider.CompareTag(Thresholds.WheelTag))
                {
                    Rigidbody ownBody = thisCollider != null ? thisCollider.attachedRigidbody : null;
                    float ownMass = ownBody != null ? ownBody.mass : Thresholds.BodyMass(part);
                    otherBreak = Thresholds.BreakSpeed(Thresholds.PartTolerance(otherPart), ownMass);
                }
                float breakSpeed = Mathf.Min(ownBreak, otherBreak);
                string source = "collision";
                string side = ownBreak <= otherBreak ? "own" : "other";
                float threshold = breakSpeed < float.MaxValue ? Thresholds.Trigger(breakSpeed) : float.MaxValue;
                if (speed < threshold)
                {
                    // Fragile deployable parts on either side (spec S2.6): KSP compares the same full relative speed.
                    float deployOwn = Thresholds.DeployableBreak(part);
                    float deployOther = otherPart != null ? Thresholds.DeployableBreak(otherPart) : Thresholds.NoBreak;
                    float deployBreak = Mathf.Min(deployOwn, deployOther);
                    float deployThreshold = deployBreak < Thresholds.NoBreak ? Thresholds.DeployableTrigger(deployBreak) : float.MaxValue;
                    if (speed < deployThreshold)
                    {
                        // Below every threshold. During the re-arm wait a contact at half its threshold or more still counts as
                        // danger (spec S5.2).
                        float lower = Mathf.Min(threshold, deployThreshold);
                        if (rearmPending && lower < float.MaxValue && speed >= ImpactPredictor.NearFactor * lower)
                        {
                            NoteDanger();
                        }
                        return;
                    }
                    source = "deployable";
                    side = deployOwn <= deployOther ? "own" : "other";
                    threshold = deployThreshold;
                    breakSpeed = deployBreak;
                }
                float normalSpeed = Mathf.Min(speed, Mathf.Abs(Vector3.Dot(collision.relativeVelocity, contacts[0].normal)));
                string what = otherPart != null ? ImpactPredictor.PartName(otherPart) : other.gameObject.name;
                ImpactEvent contact = ImpactEvent.None;
                contact.Hit = true;
                contact.Predicted = false;
                contact.Source = source;
                contact.Speed = speed;
                contact.RawSpeed = raw;
                contact.NormalSpeed = normalSpeed;
                contact.Threshold = threshold;
                contact.BreakSpeed = breakSpeed;
                contact.Side = side;
                contact.OwnPart = ImpactPredictor.PartName(part);
                contact.What = what;
                contact.Layer = layer;
                contact.Category = category;
                Condition(contact, ImpactPredictor.PartName(part), vessel);
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.OnContact", e);
            }
        }

        // Part loss (spec S2.8): a part of the active craft is about to be destroyed (GameEvents.onPartWillDie, fired at the
        // start of Part.Die while part.vessel is still set) or one of its joints broke under load (GameEvents.onJointBreak,
        // fired by Part.OnPartJointBreak only when breakForce > 0, before the decouple). Decoupling and staging fire neither.
        private void OnPartWillDie(Part part)
        {
            try
            {
                // Remembered for KSP's crash event, which comes after the part has died (spec S2.3d, NEW 0.3.4.1).
                if (part != null && watched != null && part.vessel == watched)
                {
                    if (diedOnWatched.Count > 500)
                    {
                        diedOnWatched.Clear();
                    }
                    diedOnWatched[part.flightID] = Time.realtimeSinceStartup;
                }
                PartLost(part, "die");
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.OnPartWillDie", e);
            }
        }

        private void OnJointBreak(EventReport data)
        {
            try
            {
                PartLost(data != null ? data.origin : null, "joint");
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.OnJointBreak", e);
            }
        }

        private void PartLost(Part part, string cause)
        {
            if (part == null || !Settings.Enabled || sceneEnding || !HighLogic.LoadedSceneIsFlight)
            {
                return;
            }
            // Diagnostics (spec S11): every lost part while an incident is open, with its height and the contact just before;
            // CHANGED 0.3.4.1: parts of other craft too (owned=False), 3c2 T7: resting debris exploded during a kerbal's session.
            if (report != null)
            {
                Diag.PartLost(part, cause, report.Owns(part));
            }
            // Counted for the open incident's report, during a session and during the re-arm wait (spec S6.5, 0.3.1.1).
            if (report != null && report.Owns(part))
            {
                if (cause == "die")
                {
                    report.PartsLost++;
                }
                else if (cause == "joint")
                {
                    report.JointsBroken++;
                }
                else
                {
                    report.GearDamaged++;
                }
            }
            if (WarpControl.InSession)
            {
                sessionDangerTime = Time.time; // a part lost during the session: no auto-end yet (spec S4.7)
                return; // a break-up during a session never starts a second one
            }
            Vessel vessel = FlightGlobals.ActiveVessel;
            // A kerbal who boards a craft makes that craft active before his own part dies, so boarding never counts.
            if (vessel == null || part.vessel != vessel || !BasicArmed(vessel))
            {
                return;
            }
            if (!Settings.WatchPartLoss)
            {
                if (rearmPending)
                {
                    NoteDanger(); // a lost part restarts the re-arm wait even when part loss does not trigger (spec S5.2)
                }
                return;
            }
            ImpactEvent loss = ImpactEvent.None;
            loss.Hit = true;
            loss.Predicted = false;
            loss.Source = "partloss";
            loss.Cause = cause;
            loss.Side = "own";
            loss.OwnPart = ImpactPredictor.PartName(part);
            loss.What = ImpactPredictor.PartTitle(part);
            loss.Category = "partloss";
            Condition(loss, loss.OwnPart, vessel);
        }

        // Landing gear damage (spec S2.8): polled once per physics step on the active craft while the mod is on and either the
        // part-loss trigger is on or a session runs. A gear that becomes damaged is a lost part (cause gear).
        private void PollGear(Vessel vessel)
        {
            if (!(Settings.WatchPartLoss || WarpControl.InSession) || vessel.parts == null)
            {
                return;
            }
            if (vessel != gearVessel || vessel.parts.Count != gearPartCount)
            {
                gearVessel = vessel;
                gearPartCount = vessel.parts.Count;
                gearModules.Clear();
                gearWasDamaged.Clear();
                for (int i = 0; i < vessel.parts.Count; i++)
                {
                    Part p = vessel.parts[i];
                    if (p == null || p.Modules == null)
                    {
                        continue;
                    }
                    for (int m = 0; m < p.Modules.Count; m++)
                    {
                        PartModule module = p.Modules[m];
                        if (module != null && module.moduleName == "ModuleWheelDamage")
                        {
                            gearModules.Add(module);
                            gearWasDamaged.Add(GearDamaged(module));
                        }
                    }
                }
                return;
            }
            for (int i = 0; i < gearModules.Count; i++)
            {
                PartModule module = gearModules[i];
                if (module == null)
                {
                    continue;
                }
                bool damaged = GearDamaged(module);
                if (damaged && !gearWasDamaged[i])
                {
                    gearWasDamaged[i] = true;
                    PartLost(module.part, "gear");
                }
                else if (!damaged)
                {
                    gearWasDamaged[i] = false;
                }
            }
        }

        private static bool GearDamaged(PartModule module)
        {
            Type type = module.GetType();
            if (type != gearFieldType)
            {
                gearFieldType = type;
                gearField = type.GetField("isDamaged", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if ((gearField == null || gearField.FieldType != typeof(bool)) && !gearFieldMissingLogged)
                {
                    gearFieldMissingLogged = true;
                    Log.Info("gear: field isDamaged not found in " + type.Name);
                }
            }
            if (gearField == null || gearField.FieldType != typeof(bool))
            {
                return false;
            }
            return (bool)gearField.GetValue(module);
        }

        // Spec S5.1: everything except the re-arm wait.
        private bool BasicArmed(Vessel vessel)
        {
            // Kerbals on EVA are watched while the Watch row's Kerbals button is on (spec S2.5, S2.7).
            if (!HighLogic.LoadedSceneIsFlight || vessel == null || vessel.packed)
            {
                return false;
            }
            if (vessel.isEVA && !Settings.WatchKerbals)
            {
                return false;
            }
            if (Time.timeScale <= 0f)
            {
                return false; // paused
            }
            if (Time.realtimeSinceStartup - offRailsSince < Settings.ArmDelaySeconds)
            {
                return false;
            }
            if (SettlingFrames(vessel) > 0)
            {
                return false;
            }
            TimeWarp fetch = TimeWarp.fetch;
            if (fetch == null || (fetch.Mode == TimeWarp.Modes.HIGH && fetch.current_rate_index > 0))
            {
                return false;
            }
            if (!armedLogged && !rearmPending)
            {
                armedLogged = true;
                Log.Info("arm: armed vessel=" + vessel.vesselName + " mode=" + Settings.ModeText + " watch=" + Settings.WatchText);
                Diag.PhysicsSettings(vessel); // diagnostics, once per scene (line L46)
            }
            return true;
        }

        // KSP skips collisions itself while this counter runs (finding: Part.OnCollisionEnter checks it).
        private static int SettlingFrames(Vessel vessel)
        {
            return vessel.IgnoreCollisionsFrames;
        }

        private static bool IsClamp(Part part)
        {
            return part != null && part.FindModulesImplementing<LaunchClamp>().Count > 0;
        }

        // Danger seen during the re-arm wait: the wait starts again (spec S5.2).
        private void NoteDanger()
        {
            lastConditionTime = Time.realtimeSinceStartup;
        }

        // A trigger condition was seen (predicted, contact or part loss). During the re-arm wait it restarts the wait, unless it
        // is clearly a new and harder hit (spec S5.2), which ends the wait at once.
        private void Condition(ImpactEvent impact, string ownPart, Vessel vessel)
        {
            NoteDanger();
            if (rearmPending)
            {
                bool harder = !endedByPlayer && impact.Source != "partloss" && impact.Threshold > 0f
                    && lastTriggerSpeed > 0f && impact.Compared >= BypassLast * lastTriggerSpeed;
                if (!harder)
                {
                    return;
                }
                rearmPending = false;
                Log.Info("arm: rearm bypass speed=" + F1(impact.Compared) + " threshold=" + F1(impact.Threshold) + " last=" + F1(lastTriggerSpeed));
            }

            string landed = (vessel != null && (vessel.Landed || vessel.Splashed)) ? "True" : "False";
            string eva = (vessel != null && vessel.isEVA) ? "True" : "False";
            if (impact.Source == "partloss")
            {
                // alt= NEW 0.3.2.1 (line L26): the craft's height above the ground or sea when the part was lost, so a break-up in
                // the air can be told from one at a touch (3a2 T5.2).
                float alt = vessel != null ? (float)vessel.radarAltitude : -1f;
                Log.Info("trigger: partloss cause=" + impact.Cause + " part=" + ownPart + " threshold=none landed=" + landed + " eva=" + eva
                    + " title=" + impact.What + " alt=" + F1(alt));
            }
            else if (impact.Predicted)
            {
                Log.Info("trigger: predict source=" + impact.Source + " tti=" + F2(impact.Tti) + " normalSpeed=" + F1(impact.NormalSpeed)
                    + " speed=" + F1(impact.Speed) + " threshold=" + F1(impact.Threshold) + " side=" + impact.Side + " landed=" + landed + " eva=" + eva
                    + " slope=" + F0(impact.Slope) + " normal=" + impact.NormalKind + " hit=" + impact.What + " layer=" + impact.Layer
                    + " ownPart=" + impact.OwnPart + " radius=" + F1(impact.Radius) + " watch=" + impact.Category);
            }
            else
            {
                Log.Info("trigger: contact source=" + impact.Source + " speed=" + F1(impact.Speed) + " normalSpeed=" + F1(impact.NormalSpeed)
                    + " threshold=" + F1(impact.Threshold) + " side=" + impact.Side + " landed=" + landed + " eva=" + eva
                    + " part=" + ownPart + " other=" + impact.What + " layer=" + impact.Layer + " watch=" + impact.Category
                    + " raw=" + F1(impact.RawSpeed >= 0f ? impact.RawSpeed : impact.Speed));
            }

            float rate;
            int index;
            string notStarted = WarpControl.TryStart(out rate, out index);
            if (notStarted.Length > 0)
            {
                Log.Info("session: skipped reason=" + notStarted);
                endedByPlayer = false;
                BeginRearm();
                return;
            }
            lastTriggerSpeed = impact.Compared;
            sessionDangerTime = Time.time;
            // Report merge (spec S6.5, NEW 0.3.3.1): while the report is pending after the re-arm, a session of the same craft or
            // of a remnant of it joins the open report; any other craft closes it and starts its own.
            if (report != null && reportPendingSince > 0f && !report.OwnsAny(vessel))
            {
                CloseReport("rearm");
            }
            if (report == null)
            {
                report = new ImpactReport();
                report.Begin(vessel, impact);
            }
            else
            {
                if (reportPendingSince > 0f)
                {
                    Log.Info("report: merged sessions=" + (report.Sessions + 1));
                }
                report.Add(impact, vessel);
            }
            reportPendingSince = -1f;
            Diag.SessionStart();
            RampGuard.Begin(impact, report);
            PushLimit.Begin();
            JointScale.Begin();
            Diag.Spin(vessel, "start");
            Diag.Sensors();

            string text;
            if (impact.Source == "partloss")
            {
                text = "Slow-motion: part lost (" + impact.What + ")";
            }
            else if (impact.Predicted)
            {
                text = "Slow-motion: impact predicted in " + F1(impact.Tti) + " s";
            }
            else
            {
                text = "Slow-motion: impact at " + F0(impact.Speed) + " m/s";
            }
            ScreenMessages.PostScreenMessage(text, 3f, ScreenMessageStyle.UPPER_CENTER);
        }

        // Auto-end (spec S4.7, NEW 0.3.1.1): during our session the prediction keeps running (both trigger modes, gates at half,
        // as in the re-arm wait); a watched hit ahead at half its threshold or more, a contact at half the floor or more and a lost
        // part are danger. After Settings.AutoEndSeconds GAME seconds without danger, once the ramp is done, the ease to 1x starts.
        private void WatchSession(Vessel vessel)
        {
            if (vessel.packed || WarpControl.Easing)
            {
                return;
            }
            ImpactPredictor.Shape.Step(vessel);
            long t0 = Stopwatch.GetTimestamp();
            ImpactEvent ahead = ImpactPredictor.Predict(vessel, Settings.LookAheadSeconds, true);
            long dt = Stopwatch.GetTimestamp() - t0;
            predictTicks += dt;
            predictCalls++;
            if (dt > predictMaxTicks)
            {
                predictMaxTicks = dt;
            }
            if (ahead.Hit || ImpactPredictor.NearRatio >= ImpactPredictor.NearFactor)
            {
                sessionDangerTime = Time.time;
            }
            if (!WarpControl.Ramping && Time.time - sessionDangerTime >= Settings.AutoEndSeconds)
            {
                WarpControl.StartEase();
            }
        }

        // Spec S9 lines "threshold:" (when it changes) and "eva:" (once per kerbal on EVA).
        private void LogThreshold(Vessel vessel, CraftInfo own)
        {
            if (own.PartCount <= 0)
            {
                return; // a craft that is gone (2e2: "parts=0" lines); nothing to report
            }
            float threshold = Thresholds.OwnOnly(own);
            string text = "threshold: vessel=" + vessel.vesselName + " threshold=" + F1(threshold) + " weakest=" + own.Weakest
                + " tolerance=" + F1(own.MinTolerance) + " heaviestPart=" + F3(own.HeaviestBody) + " mass=" + F3(own.Mass)
                + " parts=" + own.PartCount;
            string key = vessel.vesselName + "|" + F1(threshold) + "|" + own.Weakest + "|" + own.PartCount;
            if (key != thresholdLogged)
            {
                thresholdLogged = key;
                Log.Info(text);
            }
            if (own.IsEva && evaLogged != vessel)
            {
                evaLogged = vessel;
                Log.Info("eva: kerbal=" + vessel.vesselName + " crashTolerance=" + F1(own.EvaCrashTolerance)
                    + " splatSpeed=" + F1(own.EvaSplatSpeed) + (own.EvaSplatEnabled ? "" : " (splat off)")
                    + " mass=" + F3(own.Mass) + " threshold=" + F1(threshold));
            }
        }

        private void BeginRearm()
        {
            rearmPending = true;
            sessionEndTime = Time.realtimeSinceStartup;
            Log.Info("arm: rearm wait " + F1(RearmSeconds()) + " s");
        }

        private void UpdateRearm()
        {
            if (!rearmPending)
            {
                return;
            }
            float now = Time.realtimeSinceStartup;
            float wait = RearmSeconds();
            if (now - sessionEndTime >= wait && now - lastConditionTime >= wait)
            {
                rearmPending = false;
                Log.Info("arm: re-armed");
                // CHANGED 0.3.3.1 and 0.3.4.1 (spec S6.5): the report stays open until the pieces rest; Update closes it.
                if (report != null)
                {
                    reportPendingSince = now;
                    nextRestCheck = now + ReportMergeSeconds;
                    Log.Info("report: pending until rest, at most " + F1(ReportMaxPendingSeconds) + " s");
                }
            }
        }

        private static float RearmSeconds()
        {
            return Settings.TriggerBeforeImpact ? Settings.RearmPredictSeconds : Settings.RearmContactSeconds;
        }

        // Adds a ContactSensor to every part of the vessel that has none, at most twice a second (spec S2.3).
        // Parts that leave the vessel keep their sensor; OnContact ignores parts of other vessels.
        private void SyncSensors(Vessel vessel)
        {
            float now = Time.realtimeSinceStartup;
            if (now < nextSensorSync)
            {
                return;
            }
            nextSensorSync = now + 0.5f;
            List<Part> parts = vessel.parts;
            if (parts == null)
            {
                return;
            }
            int added = 0;
            for (int i = 0; i < parts.Count; i++)
            {
                Part p = parts[i];
                if (p == null || p.gameObject == null)
                {
                    continue;
                }
                if (p.gameObject.GetComponent<ContactSensor>() == null)
                {
                    p.gameObject.AddComponent<ContactSensor>();
                    added++;
                }
            }
            if (added > 0)
            {
                Log.Info("sensors: vessel=" + vessel.vesselName + " added=" + added + " total=" + parts.Count);
            }
        }

        // Spec S6.7 (NEW 0.3.2.1, owner 14 Dec 2026): once per install, a message in the first flight that says whether the mod
        // is on and where its button is, so a player with many toolbar buttons knows what to look for. Saved as welcomeShown.
        private void ShowWelcome()
        {
            Settings.WelcomeShown = true;
            string text;
            if (Settings.Enabled)
            {
                text = "Slow-motion Impacts is ON (" + (Settings.TriggerBeforeImpact ? "before impact" : "at impact")
                    + "). Its snail button in the toolbar: left click turns it off, right click opens the settings.";
            }
            else
            {
                text = "Slow-motion Impacts is OFF. Its snail button in the toolbar: left click turns it on, right click opens the settings.";
            }
            ScreenMessages.PostScreenMessage(text, 12f, ScreenMessageStyle.UPPER_CENTER);
            Log.Info("welcome: shown enabled=" + Settings.Enabled + " mode=" + Settings.ModeText);
            Settings.Save("welcome");
        }

        // Spec S4.8 (NEW 0.3.2.1, line L32): every warp change while the mod is on and no session of its own runs, so a case like
        // 3a2 T7.1 (the game was at 1x when Better Time Warp's 0.5x was expected) can be read from the log. The mod's own ramp
        // and ease (one change per step or frame) are not logged.
        private void OnWarpChanged()
        {
            try
            {
                if (!Settings.Enabled || WarpControl.InSession)
                {
                    return;
                }
                TimeWarp fetch = TimeWarp.fetch;
                if (fetch == null)
                {
                    return;
                }
                int index = fetch.current_rate_index;
                float[] rates = fetch.Mode == TimeWarp.Modes.LOW ? fetch.physicsWarpRates : fetch.warpRates;
                float rate = (rates != null && index >= 0 && index < rates.Length) ? rates[index] : -1f;
                string text = "warp: index=" + index + " rate=" + Settings.FormatRate(rate) + " target=" + Settings.FormatRate(fetch.tgt_rate)
                    + " mode=" + fetch.Mode + " rates=" + WarpControl.RatesText(rates);
                if (text == warpLogged)
                {
                    return;
                }
                warpLogged = text;
                Log.Info(text);
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.OnWarpChanged", e);
            }
        }

        private void OnButtonLeftClick()
        {
            try
            {
                Settings.Enabled = !Settings.Enabled;
                Settings.Save("enabled from button");
                SwitchChanged("button");
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.OnButtonLeftClick", e);
            }
        }

        private void OnButtonRightClick()
        {
            try
            {
                if (window != null)
                {
                    window.Toggle();
                }
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.OnButtonRightClick", e);
            }
        }

        // what: "enabled" or "mode" (toggle line and message), "watch" or "report" (log line only, no message), "autoend" and
        // "push" (no message).
        private void OnWindowSwitch(string what)
        {
            if (what == "autoend")
            {
                Log.Info("autoend: " + Settings.TimingText); // log line only (spec L30)
                return;
            }
            if (what == "push")
            {
                return; // NEW 0.3.5.1: the "settings: saved (push from window)" line says it all (spec S4.10)
            }
            if (what == "diagnostics")
            {
                if (Settings.DiagnosticsOn)
                {
                    Diag.TurnedOn(FlightGlobals.ActiveVessel); // header lines for a log switched on in flight (spec S11)
                }
                return;
            }
            if (what == "watch" || what == "report")
            {
                armedLogged = false;
                Log.Info("watch: " + Settings.WatchText + " report=" + Settings.ReportMessages);
                return;
            }
            SwitchChanged("window");
        }

        private void SwitchChanged(string source)
        {
            if (!Settings.Enabled)
            {
                EndSession("disabled");
            }
            else if (!WarpControl.InSession)
            {
                CloseReport("rearm"); // a mode change ends the re-arm wait below, and with it the incident
            }
            rearmPending = false;
            armedLogged = false;
            Log.Info("toggle: enabled=" + Settings.Enabled + " mode=" + Settings.ModeText + " source=" + source);
            string text = !Settings.Enabled
                ? "Slow-motion Impacts: OFF"
                : (Settings.TriggerBeforeImpact ? "Slow-motion Impacts: ON (before impact)" : "Slow-motion Impacts: ON (at impact)");
            ScreenMessages.PostScreenMessage(text, 3f, ScreenMessageStyle.UPPER_CENTER);
            WarpControl.UpdateWarningPopup(Settings.Enabled);
        }

        // Status line of the window (spec S6.3a; CHANGED 0.3.4.1, owner 18 Dec 2026, after 3c2 T2: "Not watching (Kerbals off)"
        // read as if nothing were watched; the owner chose "On" or "Paused" in the line and dimmed Watch buttons for what cannot
        // trigger now, see WatchApplies). The mode is shown by the mode buttons.
        private string DescribeStatus()
        {
            if (!Settings.Enabled)
            {
                return "Off";
            }
            if (WarpControl.InSession)
            {
                return "In slow motion";
            }
            if (rearmPending)
            {
                return "Re-arming";
            }
            return Paused() ? "Paused" : "On";
        }

        // Nothing can trigger now: no active craft, a packed one, on-rails time warp, or a kerbal on EVA while Kerbals is off.
        private static bool Paused()
        {
            Vessel vessel = FlightGlobals.ActiveVessel;
            TimeWarp fetch = TimeWarp.fetch;
            if (vessel == null || vessel.packed || (fetch != null && fetch.Mode == TimeWarp.Modes.HIGH && fetch.current_rate_index > 0))
            {
                return true;
            }
            return vessel.isEVA && !Settings.WatchKerbals;
        }

        // Spec S6.3d (NEW 0.3.4.1): false when Watch button `which` (0 Ground, 1 Water, 2 Craft, 3 Kerbals, 4 Part loss) cannot
        // start slow motion for the craft you fly now; the window draws it dimmed. While paused every button is dimmed, except
        // Kerbals for a kerbal on EVA (turning it on is what watches him).
        internal bool WatchApplies(int which)
        {
            if (!Settings.Enabled || !Paused())
            {
                return true;
            }
            Vessel vessel = FlightGlobals.ActiveVessel;
            return which == 3 && vessel != null && !vessel.packed && vessel.isEVA;
        }

        // Spec S6.5 (CHANGED 0.3.4.1): the pending report closes once every loaded piece of the incident moves slower than
        // RestSpeed (checked from ReportMergeSeconds after the re-arm, every RestCheckEvery real seconds), or after
        // ReportMaxPendingSeconds. Line L43.
        private void CheckReportRest()
        {
            float now = Time.realtimeSinceStartup;
            float waited = now - reportPendingSince;
            if (waited >= ReportMaxPendingSeconds)
            {
                int stillMoving = MovingPieces();
                Log.Info("report: rest cap reached moving=" + stillMoving + " after=" + F1(waited) + " s pieces=" + MovingNames());
                CloseReport("rearm");
                return;
            }
            if (now < nextRestCheck)
            {
                return;
            }
            nextRestCheck = now + RestCheckEvery;
            int moving = MovingPieces();
            if (moving == 0)
            {
                Log.Info("report: rest after=" + F1(waited) + " s");
                CloseReport("rearm");
            }
        }

        // Loaded, unpacked vessels that hold a part of the incident and move at RestSpeed or more.
        private int MovingPieces()
        {
            List<Vessel> loaded = FlightGlobals.VesselsLoaded;
            if (report == null || loaded == null)
            {
                return 0;
            }
            int moving = 0;
            for (int i = 0; i < loaded.Count; i++)
            {
                Vessel v = loaded[i];
                if (v == null || !v.loaded || v.packed || v.srfSpeed < RestSpeed)
                {
                    continue;
                }
                if (report.OwnsAny(v))
                {
                    moving++;
                }
            }
            return moving;
        }

        // NEW 0.3.7.1 (line L43): up to MaxMovingNames pieces of the incident that still move, as "<craft>@<m/s>", separated by ";".
        private string MovingNames()
        {
            List<Vessel> loaded = FlightGlobals.VesselsLoaded;
            if (report == null || loaded == null)
            {
                return "none";
            }
            string text = "";
            int named = 0;
            int more = 0;
            for (int i = 0; i < loaded.Count; i++)
            {
                Vessel v = loaded[i];
                if (v == null || !v.loaded || v.packed || v.srfSpeed < RestSpeed || !report.OwnsAny(v))
                {
                    continue;
                }
                if (named < MaxMovingNames)
                {
                    text += (named > 0 ? ";" : "") + v.vesselName + "@" + F1((float)v.srfSpeed);
                    named++;
                }
                else
                {
                    more++;
                }
            }
            if (named == 0)
            {
                return "none";
            }
            return more > 0 ? text + ";+" + more : text;
        }

        // Spec S2.3e (NEW 0.3.7.1): the highest contact speed the two craft's motion allows. The relative surface speed of the two
        // craft (the other craft's only when the other collider is a part of another craft) plus, for each craft, its turn rate times
        // half its size (Vessel.vesselSize, the full size, I 75), times BoundFactor, plus BoundMargin. K from 3f2: rover contacts of
        // 61.5 m/s at 8.4 m/s and 1.97 rad/s, 210.3 m/s at 30.1 m/s and 8.21 rad/s.
        internal static float ContactBound(Part part, Part otherPart)
        {
            Vessel own = part != null ? part.vessel : null;
            if (own == null)
            {
                return float.MaxValue;
            }
            Vector3 rel = ImpactPredictor.ToV3(own.srf_velocity);
            float turn = own.angularVelocity.magnitude * HalfSize(own);
            Vessel other = otherPart != null ? otherPart.vessel : null;
            if (other != null && other != own)
            {
                rel -= ImpactPredictor.ToV3(other.srf_velocity);
                turn += other.angularVelocity.magnitude * HalfSize(other);
            }
            return BoundFactor * (rel.magnitude + turn) + BoundMargin;
        }

        private static float HalfSize(Vessel vessel)
        {
            return Mathf.Max(0.5f, 0.5f * vessel.vesselSize.magnitude);
        }

        // KSP's crash and collision events (spec S2.3d, NEW 0.3.4.1; K from 3c2 T8: KSP's Collision Enhancer exploded a falling
        // rocket's probe core at 94 m/s before Unity reported any collision, so the contact sensors saw nothing; K from the Part.cs
        // decompile: Part.HandleCollision fires GameEvents.onCrash (ground, buildings) or onCollision (another part) after it
        // explodes a part; I 75 the Collision Enhancer fires them too). A part of the watched craft counts as a contact.
        private void OnCrashEvent(EventReport data)
        {
            try
            {
                CrashEvent(data, "crash");
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.OnCrashEvent", e);
            }
        }

        private void OnCollisionEvent(EventReport data)
        {
            try
            {
                CrashEvent(data, "collision");
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.OnCollisionEvent", e);
            }
        }

        private void CrashEvent(EventReport data, string kind)
        {
            if (data == null || !Settings.Enabled || sceneEnding || !HighLogic.LoadedSceneIsFlight)
            {
                return;
            }
            Part part = data.origin;
            if (part == null)
            {
                return;
            }
            Vessel vessel = watched;
            float died;
            bool ofWatched = vessel != null && (part.vessel == vessel
                || (diedOnWatched.TryGetValue(part.flightID, out died) && Time.realtimeSinceStartup - died <= DiedWindow));
            bool inSession = WarpControl.InSession;
            bool armed = ofWatched && !inSession && BasicArmed(vessel);
            if (ofWatched || report != null)
            {
                Diag.CrashEvent(kind, part, data.other, ofWatched, armed, inSession);
            }
            if (!ofWatched)
            {
                return;
            }
            if (inSession)
            {
                sessionDangerTime = Time.time; // the crash goes on: no auto-end yet (spec S4.7)
                return;
            }
            if (!armed)
            {
                return;
            }
            // CHANGED 0.3.5.1 (K from 3d2 T10, 11:20:33): KSP's Collision Enhancer fires onCollision, not onCrash, when it explodes a
            // part on the ground, with "the surface" as the other side; 0.3.4.1 read every onCollision as a hit on another craft, and
            // with Craft off the first rocket drop got no slow motion. Now an event counts as a craft or kerbal hit only when its
            // other text is the title of a part of another loaded craft (not the watched one, not a piece of the open incident);
            // everything else is ground.
            string category = kind == "collision" ? OtherCraftCategory(data.other, vessel) : "ground";
            if (!ImpactPredictor.Watched(category))
            {
                return;
            }
            // The part has exploded: it was above its tolerance, so no speed check. KSP's event carries no usable speed here, so the
            // craft's surface speed is logged and used for the message and the report.
            float tolerance = Thresholds.PartTolerance(part);
            float speed = (float)vessel.srfSpeed;
            ImpactEvent crash = ImpactEvent.None;
            crash.Hit = true;
            crash.Predicted = false;
            crash.Source = "crash";
            crash.Speed = speed;
            crash.NormalSpeed = speed;
            crash.Threshold = Thresholds.Trigger(tolerance);
            crash.BreakSpeed = tolerance;
            crash.Side = "own";
            crash.OwnPart = ImpactPredictor.PartName(part);
            crash.What = string.IsNullOrEmpty(data.other) ? "unknown" : data.other;
            crash.Layer = -1;
            crash.Category = category;
            Condition(crash, crash.OwnPart, vessel);
        }

        // Spec S2.3d (NEW 0.3.5.1): "craft" or "kerbals" when `other` is the title of a part of another loaded, unpacked craft that is
        // not the watched one and holds no part of the open incident; else "ground" (the surface, terrain, a building, or a piece of
        // the watched craft itself).
        private string OtherCraftCategory(string other, Vessel own)
        {
            List<Vessel> loaded = FlightGlobals.VesselsLoaded;
            if (string.IsNullOrEmpty(other) || loaded == null)
            {
                return "ground";
            }
            for (int i = 0; i < loaded.Count; i++)
            {
                Vessel v = loaded[i];
                if (v == null || v == own || !v.loaded || v.packed || v.parts == null || (report != null && report.OwnsAny(v)))
                {
                    continue;
                }
                for (int j = 0; j < v.parts.Count; j++)
                {
                    Part p = v.parts[j];
                    if (p != null && ImpactPredictor.PartTitle(p) == other)
                    {
                        return Thresholds.IsKerbal(p) ? "kerbals" : "craft";
                    }
                }
            }
            return "ground";
        }

        // Diagnostics (spec S11, line L47): a part decoupled while an incident is open.
        private void OnPartDeCouple(Part part)
        {
            try
            {
                if (report != null && part != null)
                {
                    Diag.Decouple(part, report.Owns(part));
                }
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.OnPartDeCouple", e);
            }
        }

        private void OnGUI()
        {
            try
            {
                if (window != null)
                {
                    window.Draw();
                }
                if (button != null && (window == null || !window.IsOpen))
                {
                    button.DrawTooltip();
                }
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.OnGUI", e);
            }
        }

        private void LogPerf()
        {
            double tickMs = 1000.0 / Stopwatch.Frequency;
            if (predictCalls <= 0)
            {
                Log.Info("perf: predict calls=0");
            }
            else
            {
                double avg = predictTicks * tickMs / predictCalls;
                double max = predictMaxTicks * tickMs;
                Log.Info("perf: predict calls=" + predictCalls + " avgMs=" + Ms(avg) + " maxMs=" + Ms(max));
            }
            CraftShape shape = ImpactPredictor.Shape;
            if (shape.BuildSteps > 0)
            {
                Log.Info("perf: shape steps=" + shape.BuildSteps + " avgMs=" + Ms(shape.BuildTicks * tickMs / shape.BuildSteps)
                    + " maxMs=" + Ms(shape.BuildMaxTicks * tickMs) + " parts=" + shape.Count);
                shape.BuildSteps = 0;
                shape.BuildTicks = 0;
                shape.BuildMaxTicks = 0;
            }
        }

        private static string Ms(double v)
        {
            return v.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);
        }

        private static string F0(float v)
        {
            return v.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
        }

        private static string F1(float v)
        {
            return v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        }

        private static string F3(float v)
        {
            return v.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);
        }

        private static string F2(float v)
        {
            return v.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
