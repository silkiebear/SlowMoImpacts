using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using UnityEngine;

namespace SlowMoImpacts
{
    // Flight-scene controller (spec S2 to S6, version 0.3.2.1): owns the toolbar button, the settings window, the contact sensors,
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

        private ImpactReport report;         // the incident's record (spec S6.5): from the first session until re-armed; else null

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
                EndSession("destroy");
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
            ImpactReport r = report;
            report = null;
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
                // Ramp into the slowest step, one halving per physics step (spec S4.1a).
                WarpControl.Ramp();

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

                // During a session: only remember the strongest contact of the craft's parts (spec S6.5).
                if (WarpControl.InSession)
                {
                    if (report != null && report.Owns(part) && !report.Owns(otherPart))
                    {
                        float hit = collision.relativeVelocity.magnitude;
                        report.Contact(hit, otherPart != null ? ImpactPredictor.PartName(otherPart) : other.gameObject.name);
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
                    report.Contact(collision.relativeVelocity.magnitude,
                        otherPart != null ? ImpactPredictor.PartName(otherPart) : other.gameObject.name);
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
                // KSP's own rule (spec S2.2, Part.HandleCollision): the relative speed, not only its normal part.
                float speed = collision.relativeVelocity.magnitude;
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
                float normalSpeed = Mathf.Abs(Vector3.Dot(collision.relativeVelocity, contacts[0].normal));
                string what = otherPart != null ? ImpactPredictor.PartName(otherPart) : other.gameObject.name;
                ImpactEvent contact = ImpactEvent.None;
                contact.Hit = true;
                contact.Predicted = false;
                contact.Source = source;
                contact.Speed = speed;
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
                    + " part=" + ownPart + " other=" + impact.What + " layer=" + impact.Layer + " watch=" + impact.Category);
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
            if (report == null)
            {
                report = new ImpactReport();
                report.Begin(vessel, impact);
            }
            else
            {
                report.Add(impact);
            }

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
                CloseReport("rearm"); // the incident is over (spec S6.5)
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
                text = "Slow-motion Impacts is ON (" + (Settings.TriggerBeforeImpact ? "before impact" : "at contact")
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

        // what: "enabled" or "mode" (toggle line and message), "watch" or "report" (log line only, no message).
        private void OnWindowSwitch(string what)
        {
            if (what == "autoend")
            {
                Log.Info("autoend: " + Settings.TimingText); // log line only (spec L30)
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
                : (Settings.TriggerBeforeImpact ? "Slow-motion Impacts: ON (before impact)" : "Slow-motion Impacts: ON (at contact)");
            ScreenMessages.PostScreenMessage(text, 3f, ScreenMessageStyle.UPPER_CENTER);
            WarpControl.UpdateWarningPopup(Settings.Enabled);
        }

        // Status line of the window (spec S6.3a).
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
            Vessel vessel = FlightGlobals.ActiveVessel;
            TimeWarp fetch = TimeWarp.fetch;
            if (vessel == null || vessel.packed || (fetch != null && fetch.Mode == TimeWarp.Modes.HIGH && fetch.current_rate_index > 0))
            {
                return "Not watching";
            }
            if (vessel.isEVA && !Settings.WatchKerbals)
            {
                return "Not watching (Kerbals off)";
            }
            return Settings.TriggerBeforeImpact ? "On, before impact" : "On, at contact";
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
