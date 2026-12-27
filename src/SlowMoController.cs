using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

// START HERE: HOW THE MOD WORKS
// =============================
//
// Slow-motion Impacts slows the game down when the craft you fly hits something hard, or is about to. SlowMoController, below, is the centre of
// the mod: KSP creates one at the start of every flight scene, Unity calls its Update and FixedUpdate, and it calls everything else.
//
// The life of one crash
//   1. Armed.     FixedUpdate checks on every physics step whether the mod may trigger at all (IsArmed): the mod is on, the craft has
//                 settled after loading, the game is not paused or in time warp.
//   2. Impact.    Something finds an impact and describes it in an ImpactEvent:
//                   - a prediction                           ImpactPredictor, called from FixedUpdate (mode "Before impact" only)
//                   - a contact                              ContactSensor on every part, calls OnContact
//                   - KSP saying that a part has crashed     OnCrash and OnCollision
//                   - a fall into the water                  CheckSplash
//                   - the loss of a part                     PartLost (Watch button "Part loss")
//                 Thresholds decides which speeds are worth it: 80 percent of the speed that breaks a part.
//   3. Trigger.   Every impact ends up in Trigger, which starts a slow-motion session: WarpControl ramps the game speed down, and RampGuard,
//                 PushLimit and JointScale keep the short physics steps from breaking the craft by themselves.
//   4. Session.   WatchSession keeps looking for danger. When there has been none for a game second, or when every piece of the crash has
//                 been at rest for a few real seconds, WarpControl eases the speed back to normal. The player can end it at any time by
//                 going back to 1x.
//   5. Re-arming. After a session the mod waits until the danger is over, so the same crash does not trigger again and again.
//   6. Report.    ReportTracker keeps the ImpactReport of the crash open until the pieces have come to rest, then posts it.
//
// The files
//   SlowMoController   this file: decides when things happen
//   ContactSensor      passes Unity's contacts of one part to the controller
//   ImpactPredictor    looks ahead; also defines ImpactEvent, the description of an impact
//   CraftShape         rough shape of the craft, for the prediction
//   Thresholds         which speeds break something
//   GearDamage         reads the damage of landing gear and wheels
//   WarpControl        changes the game speed
//   RampGuard, PushLimit, JointScale    three protections against break-ups that slow motion itself would cause
//   ReportTracker, ImpactReport         the report of a crash
//   Settings, SettingsWindow            the settings, their file and their window
//   LauncherButton     the toolbar button and its tooltip
//   Diag, Log, Fmt     diagnostic log lines, ordinary log lines, number formats
//   KspHelpers         small questions about KSP objects, and the Unity layer numbers
//   Startup            runs once at game start and loads the settings
//
// Words used in the comments
//   vessel, craft      the same thing: KSP's class is Vessel. A kerbal on EVA (outside a craft) and a piece of wreckage are vessels too.
//   active craft       the vessel the player flies
//   physics step       Unity calculates physics in steps of 0.02 game seconds and calls FixedUpdate for each. KSP shortens the step in slow
//                      motion: at 0.05x it is 0.001 s. Update is called once per picture on the screen instead.
//   game / real time   Time.time runs with the game speed; Time.realtimeSinceStartup is the clock on your wall
//   on rails, packed   KSP moves vessels without physics during time warp and while loading; nothing can collide then
//   flightID           a number KSP gives every part at launch; it stays the same when a craft breaks into several vessels
//   session            one stretch of slow motion
//   m/s, t             speeds are in metres per second, masses in tonnes (KSP's unit)
//
// A rule for changes: an exception in a method that Unity or KSP calls would disturb the game or other mods. Every such method that can fail
// therefore catches everything and logs it with Log.Error.

namespace SlowMoImpacts
{
    /// <summary>
    /// The centre of the mod; see the overview above. The KSPAddon attribute makes KSP create one at the start of every flight
    /// scene ("false" means every time, not only once). It is destroyed when the scene ends, and with it everything it owns.
    /// </summary>
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class SlowMoController : MonoBehaviour
    {
        /// <summary>The controller of the current flight scene, or null. The contact sensors and the window use it.</summary>
        internal static SlowMoController Instance { get; private set; }

        /// <summary>
        /// While the mod waits to re-arm, a hit this many times as fast as the one that started the last session starts a new one
        /// at once: first a wing tip touched, for example, and now comes the ground.
        /// </summary>
        private const float HarderHit = 1.5f;

        /// <summary>
        /// During a session, slow motion also ends when every piece of the crash has been at rest and nothing has happened for this
        /// many real seconds. Waiting for a game second alone would take 20 real seconds at 0.05x, with nothing left to see.
        /// </summary>
        private const float RestEndSeconds = 6f;

        /// <summary>Real seconds between two checks during a session whether the pieces still move.</summary>
        private const float RestLookEvery = 0.25f;

        /// <summary>
        /// Added to the highest contact speed that seems possible, in m/s. The speeds it is worked out from are one physics step
        /// old.
        /// </summary>
        private const float BoundMargin = 10f;

        /// <summary>Real seconds between two searches for parts without a contact sensor.</summary>
        private const float SensorEvery = 0.5f;

        /// <summary>
        /// The message of the first flight comes this many real seconds after the scene start, when the player can read it.
        /// </summary>
        private const float WelcomeDelay = 6f;

        /// <summary>
        /// KSP sets up its warp warning during the first moments of the scene; the mod's choice is applied again after this many
        /// real seconds.
        /// </summary>
        private const float WarningDelay = 5f;

        // ----- Things the controller owns -----

        /// <summary>The toolbar button.</summary>
        private LauncherButton button;

        /// <summary>The settings window.</summary>
        private SettingsWindow window;

        /// <summary>The report of the crash that is going on.</summary>
        private readonly ReportTracker reports = new ReportTracker();

        /// <summary>Watches the active craft's landing gear.</summary>
        private readonly GearDamage gear = new GearDamage();

        // ----- The scene and the craft -----

        /// <summary>Real time when the scene started.</summary>
        private float sceneStart;

        /// <summary>The scene is being left; nothing may start any more.</summary>
        private bool sceneEnding;

        /// <summary>The active craft, as of the last physics step.</summary>
        private Vessel watched;

        /// <summary>Real time when it was loaded or the player switched to it.</summary>
        private float watchedSince;

        /// <summary>It was in the water at the last physics step.</summary>
        private bool wasSplashed;

        /// <summary>Its vertical speed at the last physics step, in m/s, positive upwards.</summary>
        private double lastVerticalSpeed;

        /// <summary>Real time of the next search for parts without a sensor.</summary>
        private float nextSensorSearch;

        // ----- Sessions and re-arming -----

        /// <summary>The compared speed (see ImpactEvent.Compared) of the impact that started the last session.</summary>
        private float lastTriggerSpeed;

        /// <summary>Game time of the last danger during a session; the automatic end counts from here.</summary>
        private float sessionDanger;

        /// <summary>
        /// Real seconds of physics the current session has run. It counts physics steps, so pauses and stutters do not count.
        /// </summary>
        private float sessionClock;

        /// <summary>The value of <see cref="sessionClock"/> at the last danger or moving piece.</summary>
        private float quietSince;

        /// <summary>The value of <see cref="sessionClock"/> from which the pieces are checked again.</summary>
        private float nextRestLook;

        /// <summary>Why KSP destroys a part, by flightID: heat, air pressure, G-force or a hit on the water.</summary>
        private readonly Dictionary<uint, string> destroyedBy = new Dictionary<uint, string>();

        /// <summary>A session has ended, and the mod waits until the danger is over.</summary>
        private bool rearming;

        /// <summary>Real time when that wait began.</summary>
        private float rearmStart;

        /// <summary>Real time of the last danger outside a session; the wait counts from here too.</summary>
        private float lastDanger = -1000f;

        /// <summary>The player ended the last session, so not even a harder hit may start a new one during this wait.</summary>
        private bool endedByPlayer;

        /// <summary>The ramp was going on at the last physics step (for the diagnostics).</summary>
        private bool wasRamping;

        // ----- Remembered so that log lines are not repeated -----

        /// <summary>"arm: armed" has been written for this craft and these settings.</summary>
        private bool armedLogged;

        /// <summary>The craft of the last "threshold:" line.</summary>
        private Vessel loggedCraft;

        /// <summary>Its name then.</summary>
        private string loggedName;

        /// <summary>Its weakest part then.</summary>
        private WeakPart loggedWeakest;

        /// <summary>Its part count then.</summary>
        private int loggedParts;

        /// <summary>The kerbal of the last "eva:" line.</summary>
        private Vessel loggedKerbal;

        /// <summary>The last "warp:" line.</summary>
        private string loggedWarp = "";

        /// <summary>The warp warning has been applied for the second time.</summary>
        private bool warningRefreshed;

        // ----- Time the prediction takes, for the "perf:" line at the end of the scene, in Stopwatch ticks -----

        /// <summary>All predictions together.</summary>
        private long predictTicks;

        /// <summary>The slowest one.</summary>
        private long predictMaxTicks;

        /// <summary>Their number.</summary>
        private int predictCalls;

        // =====================================================================================================================
        // Start and end of the scene
        // =====================================================================================================================

        /// <summary>Called by Unity when the flight scene has started.</summary>
        private void Start()
        {
            try
            {
                Instance = this;
                Log.ResetScene();
                Log.Info("scene: flight start");
                Diag.SceneStart();
                sceneStart = Time.realtimeSinceStartup;
                watchedSince = sceneStart;

                window = new SettingsWindow(StatusText, OnSettingChanged);
                button = new LauncherButton(OnButtonLeftClick, OnButtonRightClick);
                button.Start();

                GameEvents.onVesselGoOffRails.Add(OnVesselGoOffRails);
                GameEvents.onVesselChange.Add(OnVesselChange);
                GameEvents.onGameSceneLoadRequested.Add(OnSceneLoadRequested);
                GameEvents.onPartWillDie.Add(OnPartWillDie);
                GameEvents.onJointBreak.Add(OnJointBreak);
                GameEvents.onPartDeCouple.Add(OnPartDeCouple);
                GameEvents.onCrash.Add(OnCrash);
                GameEvents.onCrashSplashdown.Add(OnCrashSplashdown);
                GameEvents.onOverheat.Add(OnOverheat);
                GameEvents.onOverPressure.Add(OnOverPressure);
                GameEvents.onOverG.Add(OnOverG);
                GameEvents.onCollision.Add(OnCollision);
                GameEvents.onTimeWarpRateChanged.Add(OnWarpChanged);
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.Start", e);
            }
        }

        /// <summary>
        /// KSP is about to leave the scene (also for a revert or a quickload). The session and the report end now, while the
        /// craft and its crew still exist.
        /// </summary>
        private void OnSceneLoadRequested(GameScenes scene)
        {
            try
            {
                sceneEnding = true;
                EndEverything(EndReason.Scene);
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.OnSceneLoadRequested", e);
            }
        }

        /// <summary>
        /// Called by Unity when the scene is gone. Event handlers must be removed, or KSP would go on calling a dead object.
        /// </summary>
        private void OnDestroy()
        {
            try
            {
                GameEvents.onVesselGoOffRails.Remove(OnVesselGoOffRails);
                GameEvents.onVesselChange.Remove(OnVesselChange);
                GameEvents.onGameSceneLoadRequested.Remove(OnSceneLoadRequested);
                GameEvents.onPartWillDie.Remove(OnPartWillDie);
                GameEvents.onJointBreak.Remove(OnJointBreak);
                GameEvents.onPartDeCouple.Remove(OnPartDeCouple);
                GameEvents.onCrash.Remove(OnCrash);
                GameEvents.onCrashSplashdown.Remove(OnCrashSplashdown);
                GameEvents.onOverheat.Remove(OnOverheat);
                GameEvents.onOverPressure.Remove(OnOverPressure);
                GameEvents.onOverG.Remove(OnOverG);
                GameEvents.onCollision.Remove(OnCollision);
                GameEvents.onTimeWarpRateChanged.Remove(OnWarpChanged);

                EndEverything(EndReason.Destroyed);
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
                LogPerformance();
                // These classes are static and outlive the scene.
                Thresholds.Clear();
                ImpactPredictor.Clear();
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

        /// <summary>Ends the session, if one runs, and closes the report.</summary>
        private void EndEverything(string reason)
        {
            WarpControl.End(reason);
            reports.Close(reason);
        }

        // =====================================================================================================================
        // Every frame
        // =====================================================================================================================

        /// <summary>Called by Unity once per frame, also while the game is paused.</summary>
        private void Update()
        {
            try
            {
                CheckSession();
                KspMessage.Step();
                if (WarpControl.InSession && !KspHelpers.IsPaused && reports.Open != null)
                {
                    reports.Open.AddRealTime(Time.unscaledDeltaTime);
                }
                if (!WarpControl.InSession)
                {
                    reports.Step();
                }

                if (!warningRefreshed && Time.realtimeSinceStartup - sceneStart > WarningDelay)
                {
                    warningRefreshed = true;
                    WarpControl.ForgetWarningState();
                }
                WarpControl.UpdateWarningPopup(Settings.Enabled);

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

        /// <summary>Notices when a session has ended, whoever ended it.</summary>
        private void CheckSession()
        {
            if (!Settings.Enabled && WarpControl.InSession && !KspHelpers.IsPaused)
            {
                // Switched off while the game was paused: the game speed could not be changed then (see SwitchChanged).
                EndEverything(EndReason.Disabled);
                return;
            }
            bool wasEasing = WarpControl.Easing;
            string ended = WarpControl.CheckEnd();
            if (ended.Length > 0)
            {
                Diag.Spin(FlightGlobals.ActiveVessel, "end");
                reports.SessionEnded(ended);
                if (ended == EndReason.Scene)
                {
                    reports.Close(EndReason.Scene);
                }
                endedByPlayer = EndReason.IsPlayersChoice(ended);
                StartRearming();
            }
            else if (wasEasing && !WarpControl.Easing)
            {
                // The player pressed a warp key during the return to normal speed. Count the time without danger anew; otherwise
                // the return would start again at once and overrule that choice.
                NoteSessionDanger();
            }
        }

        // =====================================================================================================================
        // Every physics step
        // =====================================================================================================================

        /// <summary>Called by Unity on every physics step, but not while the game is paused.</summary>
        private void FixedUpdate()
        {
            try
            {
                // The order matters: the ramp sets the length of the physics step, and the protections adapt to it.
                WarpControl.Ramp();
                RampGuard.Step();
                PushLimit.Step();
                JointScale.Step();
                if (wasRamping && !WarpControl.Ramping && WarpControl.InSession)
                {
                    Diag.Spin(FlightGlobals.ActiveVessel, "ramp done");
                }
                wasRamping = WarpControl.Ramping;

                Vessel vessel = FlightGlobals.ActiveVessel;
                if (vessel != watched)
                {
                    WatchCraft(vessel);
                }
                bool hasCraft = KspHelpers.HasParts(vessel);
                float splashSpeed = hasCraft ? SplashSpeed(vessel) : 0f;
                if (!Settings.Enabled || sceneEnding)
                {
                    return;
                }
                if (hasCraft)
                {
                    CheckGear(vessel);
                }

                // These two must go on when the craft is completely destroyed: slow motion has to end, and the report has to
                // come.
                if (WarpControl.InSession)
                {
                    if (Settings.AutoEnd)
                    {
                        WatchSession(vessel);
                    }
                    return;
                }
                CheckRearmed();

                if (!hasCraft)
                {
                    return;
                }
                AddSensors(vessel);
                if (!vessel.packed)
                {
                    ImpactPredictor.Shape.Step(vessel);
                }
                if (!IsArmed(vessel))
                {
                    return;
                }
                LogArmed(vessel);
                LogThreshold(vessel, Thresholds.Info(vessel));

                if (splashSpeed > 0f && CheckSplash(vessel, splashSpeed))
                {
                    return;
                }
                if (Settings.TriggerBeforeImpact)
                {
                    ImpactEvent ahead = Predict(vessel, rearming);
                    if (rearming && ImpactPredictor.DangerAhead)
                    {
                        NoteDanger();
                    }
                    if (ahead.Hit)
                    {
                        Trigger(ahead, vessel);
                    }
                }
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.FixedUpdate", e);
            }
        }

        /// <summary>Runs the prediction and measures how long it takes.</summary>
        private ImpactEvent Predict(Vessel vessel, bool wantNearMisses)
        {
            long started = Stopwatch.GetTimestamp();
            ImpactEvent ahead = ImpactPredictor.Predict(vessel, Settings.LookAheadSeconds, wantNearMisses);
            long ticks = Stopwatch.GetTimestamp() - started;
            predictTicks += ticks;
            predictMaxTicks = Math.Max(predictMaxTicks, ticks);
            predictCalls++;
            return ahead;
        }

        /// <summary>
        /// During a session: looks for danger and starts the return to normal speed when there has been none for a while. Danger
        /// is a hit ahead, even one too slow to break anything. Hard enough contacts and lost parts also count, see OnContact,
        /// PartLost and CrashEvent.
        ///
        /// The return starts after <see cref="Settings.AutoEndSeconds"/> game seconds without danger, or sooner when every piece of
        /// the crash has been at rest, without danger, for <see cref="RestEndSeconds"/> real seconds.
        /// </summary>
        /// <param name="vessel">The active craft; null, or without parts, when it has been destroyed.</param>
        private void WatchSession(Vessel vessel)
        {
            if (WarpControl.Easing)
            {
                return;
            }
            // A step is 0.02 game seconds times the game speed, so this is the real time the step stands for.
            if (Time.timeScale > 0f)
            {
                sessionClock += Time.fixedDeltaTime / Time.timeScale;
            }
            if (KspHelpers.HasParts(vessel) && !vessel.packed)
            {
                ImpactPredictor.Shape.Step(vessel);
                if (Predict(vessel, true).Hit || ImpactPredictor.DangerAhead)
                {
                    NoteSessionDanger();
                }
            }
            if (sessionClock >= nextRestLook)
            {
                nextRestLook = sessionClock + RestLookEvery;
                if (!reports.PiecesAtRest)
                {
                    quietSince = sessionClock;
                }
            }
            if (WarpControl.Ramping)
            {
                return;
            }
            bool atRest = sessionClock - quietSince >= RestEndSeconds;
            if (atRest || Time.time - sessionDanger >= Settings.AutoEndSeconds)
            {
                WarpControl.StartEase();
                if (atRest && WarpControl.Easing)
                {
                    Log.Info("session: pieces at rest for " + Fmt.F1(sessionClock - quietSince) + " s");
                }
            }
        }

        /// <summary>Something is still happening in the crash: both ways of ending the session count anew from now.</summary>
        private void NoteSessionDanger()
        {
            sessionDanger = Time.time;
            quietSince = sessionClock;
        }

        // ----- Following the active craft -----

        /// <summary>A vessel was loaded and now has physics.</summary>
        private void OnVesselGoOffRails(Vessel vessel)
        {
            try
            {
                if (vessel != null && vessel == FlightGlobals.ActiveVessel)
                {
                    WatchCraft(vessel);
                }
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.OnVesselGoOffRails", e);
            }
        }

        /// <summary>The player switched to another vessel.</summary>
        private void OnVesselChange(Vessel vessel)
        {
            try
            {
                WatchCraft(vessel);
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.OnVesselChange", e);
            }
        }

        /// <summary>Starts to watch a craft. It may not trigger for the first few seconds, while it settles.</summary>
        private void WatchCraft(Vessel vessel)
        {
            watched = vessel;
            watchedSince = Time.realtimeSinceStartup;
            nextSensorSearch = 0f;
            wasSplashed = vessel != null && vessel.Splashed;
            lastVerticalSpeed = vessel != null ? vessel.verticalSpeed : 0.0;
            armedLogged = false;
            loggedCraft = null;
        }

        /// <summary>
        /// Puts a contact sensor on every part of the craft that has none. Parts that leave the craft keep theirs; OnContact
        /// ignores them, unless they belong to a crash that is going on.
        /// </summary>
        private void AddSensors(Vessel vessel)
        {
            if (Time.realtimeSinceStartup < nextSensorSearch)
            {
                return;
            }
            nextSensorSearch = Time.realtimeSinceStartup + SensorEvery;
            int added = 0;
            for (int i = 0; i < vessel.parts.Count; i++)
            {
                if (ContactSensor.AddTo(vessel.parts[i]))
                {
                    added++;
                }
            }
            if (added > 0)
            {
                Log.Info("sensors: vessel=" + vessel.vesselName + " added=" + added + " total=" + vessel.parts.Count);
            }
        }

        // =====================================================================================================================
        // Armed or not
        // =====================================================================================================================

        /// <summary>Whether an impact of this craft may start slow motion now.</summary>
        private bool IsArmed(Vessel vessel)
        {
            if (!HighLogic.LoadedSceneIsFlight || sceneEnding || vessel == null || vessel.packed)
            {
                return false;
            }
            if (!KspHelpers.HasParts(vessel) && !reports.AnyJustDied)
            {
                return false; // nothing left of it. (When its last part exploded only now, that is worth watching.)
            }
            if (vessel.isEVA && !Settings.WatchKerbals)
            {
                return false;
            }
            if (Time.timeScale <= 0f || TimeWarp.fetch == null || KspHelpers.IsRailsWarp(TimeWarp.fetch))
            {
                return false;
            }
            if (Time.realtimeSinceStartup - watchedSince < Settings.ArmDelaySeconds)
            {
                return false;
            }
            return vessel.IgnoreCollisionsFrames <= 0; // while this counter runs, KSP ignores collisions itself
        }

        /// <summary>
        /// Nothing can trigger for the player's craft at the moment, for a reason that lasts: no craft, time warp, or a kerbal on
        /// EVA while the Kerbals button is off. The window then says "Paused".
        /// </summary>
        private static bool IsIdle()
        {
            Vessel vessel = FlightGlobals.ActiveVessel;
            return vessel == null || vessel.packed || KspHelpers.IsRailsWarp(TimeWarp.fetch) || (vessel.isEVA && !Settings.WatchKerbals);
        }

        /// <summary>After a session: start waiting until the danger is over.</summary>
        private void StartRearming()
        {
            rearming = true;
            rearmStart = Time.realtimeSinceStartup;
            Log.Info("arm: rearm wait " + Fmt.F1(RearmSeconds) + " s");
        }

        /// <summary>Real seconds without danger that end the wait.</summary>
        private static float RearmSeconds
        {
            get { return Settings.TriggerBeforeImpact ? Settings.RearmPredictSeconds : Settings.RearmContactSeconds; }
        }

        /// <summary>
        /// Danger outside a session. While the mod is re-arming after the player ended slow motion, the wait starts again.
        /// </summary>
        private void NoteDanger()
        {
            lastDanger = Time.realtimeSinceStartup;
        }

        /// <summary>
        /// Ends the wait after <see cref="RearmSeconds"/>. After the automatic end, what still happens does not make it longer:
        /// wreckage can go on exploding for a long time, and the next hard hit should be seen in slow motion. When the player has
        /// ended slow motion, the wait lasts until there has been no danger for that long.
        /// </summary>
        private void CheckRearmed()
        {
            float now = Time.realtimeSinceStartup;
            if (rearming && now - rearmStart >= RearmSeconds && (!endedByPlayer || now - lastDanger >= RearmSeconds))
            {
                rearming = false;
                Log.Info("arm: re-armed");
                reports.Rearmed();
            }
        }

        // =====================================================================================================================
        // Finding impacts
        // =====================================================================================================================

        /// <summary>
        /// A part has touched something. Called by <see cref="ContactSensor"/>, also for parts of other craft.
        /// </summary>
        /// <param name="part">The part with the sensor.</param>
        /// <param name="collision">Unity's description of the contact.</param>
        internal void OnContact(Part part, Collision collision)
        {
            try
            {
                Collider other = collision.collider;
                if (!Settings.Enabled || sceneEnding || other == null)
                {
                    return;
                }
                Part otherPart = FlightGlobals.GetPartUpwardsCached(other.gameObject);
                float raw = collision.relativeVelocity.magnitude;
                float bound = ContactBound(part, otherPart);
                float speed = Mathf.Min(raw, bound);
                Diag.Contact(part, collision, reports.Owns(otherPart), reports.Open != null, bound);
                bool passed = SecondaryHit.Pass(part, otherPart, collision, bound);

                // For the report: contacts of the crashed craft's parts with anything that is not a piece of the same craft.
                bool ofThisCrash = reports.Owns(part) && !reports.Owns(otherPart);
                // "Hardest hit" counts only contacts that can damage: others report speeds that nothing bears out.
                if (ofThisCrash && !SecondaryHit.IsWheel(part) && (passed || SecondaryHit.KspHandles(part, collision.contacts)))
                {
                    reports.Open.Contact(speed, otherPart, other.gameObject);
                }
                bool tooSlow = speed < ImpactPredictor.NearFactor * Thresholds.LowestFloor;
                if (WarpControl.InSession)
                {
                    // Wreckage that only rattles or slides must not keep slow motion going, so a contact counts from half the speed
                    // that would start it.
                    if (ofThisCrash && !tooSlow && IsNearTrigger(speed, part, otherPart, collision))
                    {
                        NoteSessionDanger(); // the crash goes on
                    }
                    return;
                }

                // Can it start slow motion?
                Vessel vessel = FlightGlobals.ActiveVessel;
                if (tooSlow || part.vessel != vessel || !IsArmed(vessel))
                {
                    return;
                }
                if (otherPart != null && otherPart.vessel == vessel)
                {
                    return; // the craft's own parts
                }
                if (IsLaunchClamp(part) || IsLaunchClamp(otherPart))
                {
                    return;
                }
                string category = otherPart != null
                    ? (KspHelpers.IsKerbal(otherPart) ? HitCategory.Kerbals : HitCategory.Craft)
                    : (other.gameObject.layer == Layers.Water ? HitCategory.Water : HitCategory.Ground);
                if (!HitCategory.IsWatched(category))
                {
                    return;
                }
                ContactPoint[] points = collision.contacts;
                if (points == null || points.Length == 0)
                {
                    return;
                }

                ImpactEvent hit = ImpactEvent.None;
                hit.Hit = true;
                hit.Category = category;
                hit.Speed = speed;
                hit.RawSpeed = raw;
                hit.NormalSpeed = Mathf.Min(speed, Mathf.Abs(Vector3.Dot(collision.relativeVelocity, points[0].normal)));
                hit.OwnPart = KspHelpers.PartName(part);
                hit.OwnTitle = KspHelpers.PartTitle(part);
                hit.What = otherPart != null ? KspHelpers.PartName(otherPart) : other.gameObject.name;
                hit.WhatTitle = KspHelpers.PartTitle(otherPart);
                hit.Layer = other.gameObject.layer;
                if (IsHardEnough(ref hit, part, otherPart, points[0], other))
                {
                    Trigger(hit, vessel);
                }
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.OnContact", e);
            }
        }

        /// <summary>The speeds that matter for one contact, in m/s; <see cref="Thresholds.NoBreak"/> where nothing can break.</summary>
        private struct ContactLimits
        {
            /// <summary>The speed that breaks the own part.</summary>
            internal float OwnBreak;

            /// <summary>The speed that breaks the other part.</summary>
            internal float OtherBreak;

            /// <summary>The speed that snaps off the own part's solar panel, radiator or antenna.</summary>
            internal float OwnDeploy;

            /// <summary>The same for the other part.</summary>
            internal float OtherDeploy;

            /// <summary>The speed from which the parts themselves start slow motion.</summary>
            internal float Threshold
            {
                get
                {
                    float breakSpeed = Mathf.Min(OwnBreak, OtherBreak);
                    return breakSpeed < Thresholds.NoBreak ? Thresholds.Trigger(breakSpeed) : Thresholds.NoBreak;
                }
            }

            /// <summary>The speed from which a fragile deployable part starts slow motion.</summary>
            internal float DeployThreshold
            {
                get
                {
                    float breakSpeed = Mathf.Min(OwnDeploy, OtherDeploy);
                    return breakSpeed < Thresholds.NoBreak ? Thresholds.DeployableTrigger(breakSpeed) : Thresholds.NoBreak;
                }
            }
        }

        /// <summary>Works out the speeds that matter for a contact.</summary>
        /// <param name="part">The own part.</param>
        /// <param name="otherPart">The other part, or null for a surface.</param>
        /// <param name="point">The first point where they touch.</param>
        /// <param name="other">The collider that was hit.</param>
        private static ContactLimits Limits(Part part, Part otherPart, ContactPoint point, Collider other)
        {
            ContactLimits limits;
            // Normal parts. A side that touches with its wheel suspension cannot break here (KSP ignores that contact).
            limits.OwnBreak = Thresholds.NoBreak;
            Collider ownCollider = point.thisCollider;
            if (ownCollider == null || !ownCollider.CompareTag(Thresholds.WheelTag))
            {
                Rigidbody otherBody = other.attachedRigidbody;
                limits.OwnBreak = Thresholds.BreakSpeed(Thresholds.PartTolerance(part), otherBody != null ? otherBody.mass : 0f);
            }
            limits.OtherBreak = Thresholds.NoBreak;
            Collider otherCollider = point.otherCollider != null ? point.otherCollider : other;
            if (otherPart != null && !otherCollider.CompareTag(Thresholds.WheelTag))
            {
                Rigidbody ownBody = ownCollider != null ? ownCollider.attachedRigidbody : null;
                limits.OtherBreak = Thresholds.BreakSpeed(Thresholds.PartTolerance(otherPart), ownBody != null ? ownBody.mass : Thresholds.BodyMass(part));
            }
            // Solar panels, radiators and antennas snap off at a much lower speed.
            limits.OwnDeploy = Thresholds.DeployableBreak(part);
            limits.OtherDeploy = Thresholds.DeployableBreak(otherPart);
            return limits;
        }

        /// <summary>
        /// The contact is at least half as fast as one that would start slow motion, so it shows that the crash is still going on.
        /// </summary>
        private static bool IsNearTrigger(float speed, Part part, Part otherPart, Collision collision)
        {
            ContactPoint[] points = collision.contacts;
            if (points == null || points.Length == 0)
            {
                return false;
            }
            ContactLimits limits = Limits(part, otherPart, points[0], collision.collider);
            float lower = Mathf.Min(limits.Threshold, limits.DeployThreshold);
            return lower < Thresholds.NoBreak && speed >= ImpactPredictor.NearFactor * lower;
        }

        /// <summary>
        /// Compares a contact with the speeds that break something on either side, and fills in the threshold, the break speed,
        /// the side and the source.
        /// </summary>
        /// <param name="hit">The contact; its speed must be set.</param>
        /// <param name="part">The own part.</param>
        /// <param name="otherPart">The other part, or null for a surface.</param>
        /// <param name="point">The first point where they touch.</param>
        /// <param name="other">The collider that was hit.</param>
        private bool IsHardEnough(ref ImpactEvent hit, Part part, Part otherPart, ContactPoint point, Collider other)
        {
            ContactLimits limits = Limits(part, otherPart, point, other);
            float threshold = limits.Threshold;
            if (hit.Speed >= threshold)
            {
                hit.Source = HitSource.Collision;
                hit.Side = limits.OwnBreak <= limits.OtherBreak ? "own" : "other";
                hit.BreakSpeed = Mathf.Min(limits.OwnBreak, limits.OtherBreak);
                hit.Threshold = threshold;
                return true;
            }

            float deployThreshold = limits.DeployThreshold;
            if (hit.Speed >= deployThreshold)
            {
                hit.Source = HitSource.Deployable;
                hit.Side = limits.OwnDeploy <= limits.OtherDeploy ? "own" : "other";
                hit.BreakSpeed = Mathf.Min(limits.OwnDeploy, limits.OtherDeploy);
                hit.Threshold = deployThreshold;
                return true;
            }

            // Too slow to break anything, but while the mod is re-arming a near miss shows that the crash is not over.
            float lower = Mathf.Min(threshold, deployThreshold);
            if (rearming && lower < Thresholds.NoBreak && hit.Speed >= ImpactPredictor.NearFactor * lower)
            {
                NoteDanger();
            }
            return false;
        }

        /// <summary>
        /// The highest speed in m/s at which two parts can have touched, going by the motion of their craft: their relative speed
        /// plus how fast their outer ends move because the craft turns. Unity reports impossible speeds for some landing legs
        /// (200 m/s on a rover that drives at 30), and those must neither trigger nor end up in the report.
        /// </summary>
        private static float ContactBound(Part part, Part otherPart)
        {
            Vessel own = part.vessel;
            if (own == null)
            {
                return float.MaxValue;
            }
            Vector3 relative = KspHelpers.ToV3(own.srf_velocity);
            float turning = TipSpeed(own);
            Vessel other = otherPart != null ? otherPart.vessel : null;
            if (other != null && other != own)
            {
                relative -= KspHelpers.ToV3(other.srf_velocity);
                turning += TipSpeed(other);
            }
            return relative.magnitude + turning + BoundMargin;
        }

        /// <summary>Speed in m/s of the vessel's outer end because of its rotation: turn rate times half its size.</summary>
        private static float TipSpeed(Vessel vessel)
        {
            float halfSize = Mathf.Max(0.5f, 0.5f * vessel.vesselSize.magnitude);
            return vessel.angularVelocity.magnitude * halfSize;
        }

        /// <summary>Launch clamps hold a rocket on the pad and touch it all the time.</summary>
        private static bool IsLaunchClamp(Part part)
        {
            return part != null && part.FindModuleImplementing<LaunchClamp>() != null;
        }

        /// <summary>
        /// Speed of descent in m/s with which the craft has fallen into the water in this physics step, or 0. KSP judges water in
        /// its own way, not always through contacts. Has to be called on every physics step, as it compares with the one before.
        /// </summary>
        private float SplashSpeed(Vessel vessel)
        {
            bool splashedNow = vessel.Splashed && !wasSplashed;
            float descent = (float)-lastVerticalSpeed; // before the water slowed it down
            wasSplashed = vessel.Splashed;
            lastVerticalSpeed = vessel.verticalSpeed;
            return splashedNow ? Mathf.Max(0f, descent) : 0f;
        }

        /// <summary>The craft has fallen into the water. Triggers when that was hard enough, and returns true then.</summary>
        private bool CheckSplash(Vessel vessel, float speed)
        {
            if (!Settings.WatchWater)
            {
                return false;
            }
            WeakPart own = ImpactPredictor.WeakestTowards(vessel, Thresholds.Info(vessel), -KspHelpers.LocalUp(vessel));
            float threshold = Thresholds.Trigger(own.Tolerance);
            if (speed < threshold)
            {
                if (speed >= ImpactPredictor.NearFactor * threshold)
                {
                    NoteDanger();
                }
                return false;
            }
            ImpactEvent hit = ImpactEvent.None;
            hit.Hit = true;
            hit.Source = HitSource.Splash;
            hit.Category = HitCategory.Water;
            hit.Speed = speed;
            hit.NormalSpeed = speed;
            hit.Threshold = threshold;
            hit.BreakSpeed = own.Tolerance;
            hit.OwnPart = own.Name;
            hit.OwnTitle = own.Title;
            hit.What = "water";
            hit.Layer = Layers.Water;
            Trigger(hit, vessel);
            return true;
        }

        /// <summary>KSP event: a part has exploded on the ground or a building.</summary>
        private void OnCrash(EventReport data)
        {
            try
            {
                CrashEvent(data, "crash");
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.OnCrash", e);
            }
        }

        /// <summary>KSP event: a part has exploded against another part (but see <see cref="CategoryOfCrash"/>).</summary>
        private void OnCollision(EventReport data)
        {
            try
            {
                CrashEvent(data, "collision");
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.OnCollision", e);
            }
        }

        /// <summary>
        /// KSP says that a part has exploded in a crash. This is needed besides the contacts, because KSP's "Collision Enhancer"
        /// looks for fast hits itself and can destroy a part before Unity notices any contact.
        /// </summary>
        /// <param name="data">KSP's event: the part, and a name for what it hit.</param>
        /// <param name="kind">Which event it was.</param>
        private void CrashEvent(EventReport data, string kind)
        {
            Part part = data != null ? data.origin : null;
            if (part == null || !Settings.Enabled || sceneEnding || !HighLogic.LoadedSceneIsFlight)
            {
                return;
            }
            Vessel vessel = watched;
            // The part has exploded already and may no longer be on the craft.
            bool ofWatched = vessel != null && (part.vessel == vessel || reports.HasJustDied(part));
            bool inSession = WarpControl.InSession;
            bool armed = ofWatched && !inSession && IsArmed(vessel);
            if (ofWatched || reports.Open != null)
            {
                Diag.CrashEvent(kind, part, data.other, ofWatched, armed, inSession);
            }
            if (ofWatched && inSession)
            {
                NoteSessionDanger(); // the crash goes on
            }
            // KSP destroys the part first and says what it hit afterwards: a loss that started a session can be explained now.
            if (reports.Open != null)
            {
                reports.Open.ExplainLoss(part.flightID, data.other, kind == "collision");
            }
            if (!armed)
            {
                return;
            }
            string category = kind == "collision" ? CategoryOfCrash(data.other, vessel) : HitCategory.Ground;
            if (!HitCategory.IsWatched(category))
            {
                return;
            }
            // The part did break, so there is no speed to check. The event does not tell the speed either; the craft's own has to
            // do.
            float tolerance = Thresholds.PartTolerance(part);
            ImpactEvent hit = ImpactEvent.None;
            hit.Hit = true;
            hit.Source = HitSource.Crash;
            hit.Category = category;
            hit.Speed = (float)vessel.srfSpeed;
            hit.NormalSpeed = hit.Speed;
            hit.Threshold = Thresholds.Trigger(tolerance);
            hit.BreakSpeed = tolerance;
            hit.OwnPart = KspHelpers.PartName(part);
            hit.OwnTitle = KspHelpers.PartTitle(part);
            hit.What = string.IsNullOrEmpty(data.other) ? "unknown" : data.other;
            Trigger(hit, vessel);
        }

        /// <summary>
        /// What a part has hit, for KSP's "collision" event. The Collision Enhancer also sends that event for hits on the ground,
        /// with "the surface" as the other side. So it only counts as another craft when the name is the title of a part of
        /// another craft nearby.
        /// </summary>
        private string CategoryOfCrash(string other, Vessel own)
        {
            List<Vessel> loaded = FlightGlobals.VesselsLoaded;
            for (int i = 0; loaded != null && i < loaded.Count; i++)
            {
                Vessel vessel = loaded[i];
                if (vessel == own || !KspHelpers.IsInPhysics(vessel) || (reports.Open != null && reports.Open.OwnsAny(vessel)))
                {
                    continue;
                }
                for (int j = 0; j < vessel.parts.Count; j++)
                {
                    if (vessel.parts[j] != null && KspHelpers.PartTitle(vessel.parts[j]) == other)
                    {
                        return KspHelpers.IsKerbal(vessel.parts[j]) ? HitCategory.Kerbals : HitCategory.Craft;
                    }
                }
            }
            return HitCategory.Ground;
        }

        // ----- Lost parts -----

        /// <summary>KSP event: a part is about to explode from heat.</summary>
        private void OnOverheat(EventReport data)
        {
            NoteReason(data, "overheating");
        }

        /// <summary>KSP event: a part is about to break from air or water pressure.</summary>
        private void OnOverPressure(EventReport data)
        {
            NoteReason(data, "pressure");
        }

        /// <summary>KSP event: a part is about to break from G-force.</summary>
        private void OnOverG(EventReport data)
        {
            NoteReason(data, "G-force");
        }

        /// <summary>
        /// KSP event: a part is being destroyed by a hit on the water. KSP judges that in its buoyancy code, so no crash or
        /// collision event comes. It starts slow motion while the Water button is on: a hard dive can destroy the whole craft
        /// in one physics step, and then <see cref="CheckSplash"/> has no craft left to look at. The event may come before or
        /// after the news of the loss, so the reason is both remembered and added to a loss that is already in the report.
        /// </summary>
        private void OnCrashSplashdown(EventReport data)
        {
            try
            {
                Part part = data != null ? data.origin : null;
                if (part == null)
                {
                    return;
                }
                NoteReason(data, ImpactReport.WaterReason);
                bool ofReport = reports.Open != null && reports.Open.Owns(part.flightID);
                if (ofReport)
                {
                    reports.Open.ExplainByWater(part.flightID);
                }
                Vessel vessel = watched;
                bool ofWatched = vessel != null && part.vessel == vessel;
                if (!ofReport && !ofWatched)
                {
                    return;
                }
                bool starts = ofWatched && Settings.Enabled && !sceneEnding && HighLogic.LoadedSceneIsFlight && Settings.WatchWater
                    && !WarpControl.InSession && IsArmed(vessel);
                Log.Info("loss: hit the water part=" + KspHelpers.PartName(part) + " source=event armed=" + (starts && !rearming));
                if (starts)
                {
                    TriggerWaterHit(part, vessel);
                }
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.OnCrashSplashdown", e);
            }
        }

        /// <summary>
        /// Starts slow motion for a part of the player's craft that the water is destroying. The part does break, so there is
        /// no speed to check; the speed shown is the craft's own.
        /// </summary>
        /// <param name="part">The part, still on the craft.</param>
        /// <param name="vessel">The active craft.</param>
        private void TriggerWaterHit(Part part, Vessel vessel)
        {
            float tolerance = Thresholds.PartTolerance(part);
            ImpactEvent hit = ImpactEvent.None;
            hit.Hit = true;
            hit.Source = HitSource.Splash;
            hit.Category = HitCategory.Water;
            hit.Speed = (float)vessel.srfSpeed;
            hit.NormalSpeed = hit.Speed;
            hit.Threshold = Thresholds.Trigger(tolerance);
            hit.BreakSpeed = tolerance;
            hit.OwnPart = KspHelpers.PartName(part);
            hit.OwnTitle = KspHelpers.PartTitle(part);
            hit.What = "water";
            hit.Layer = Layers.Water;
            Trigger(hit, vessel);
        }

        /// <summary>Remembers why a part is destroyed; KSP says so around the time it does it.</summary>
        private void NoteReason(EventReport data, string reason)
        {
            if (data != null && data.origin != null)
            {
                destroyedBy[data.origin.flightID] = reason;
            }
        }

        /// <summary>Why a part was lost, as a player reads it.</summary>
        private string ReasonOfLoss(Part part, string cause)
        {
            if (cause == LossCause.Joint)
            {
                return "joint broke";
            }
            if (cause == LossCause.Gear)
            {
                return "gear broke";
            }
            string reason;
            if (destroyedBy.TryGetValue(part.flightID, out reason))
            {
                return reason;
            }
            // A second way to the same answer, should the event above not have come: the part is in the water. A crash into
            // something else is still named, as KSP reports that afterwards (see ImpactReport.ExplainLoss).
            if (part.WaterContact)
            {
                Log.Info("loss: hit the water part=" + KspHelpers.PartName(part) + " source=contact");
                return ImpactReport.WaterReason;
            }
            return "destroyed";
        }

        /// <summary>KSP event: a part is about to be destroyed. It is still on its craft at this moment.</summary>
        private void OnPartWillDie(Part part)
        {
            try
            {
                if (part != null && watched != null && part.vessel == watched)
                {
                    reports.RememberDeadPart(part);
                }
                PartLost(part, LossCause.Die);
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.OnPartWillDie", e);
            }
        }

        /// <summary>KSP event: a joint broke under load. Decoupling and staging do not cause it.</summary>
        private void OnJointBreak(EventReport data)
        {
            try
            {
                PartLost(data != null ? data.origin : null, LossCause.Joint);
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.OnJointBreak", e);
            }
        }

        /// <summary>Looks for landing gear that broke since the last physics step. KSP has no event for that.</summary>
        private void CheckGear(Vessel vessel)
        {
            List<Part> broken = gear.NewlyBroken(vessel);
            for (int i = 0; i < broken.Count; i++)
            {
                PartLost(broken[i], LossCause.Gear);
            }
        }

        /// <summary>
        /// Any craft nearby has lost something: counts it for the report, and triggers when it was the active craft and the
        /// player has switched "Part loss" on.
        /// </summary>
        /// <param name="part">The part concerned.</param>
        /// <param name="cause">See <see cref="LossCause"/>.</param>
        private void PartLost(Part part, string cause)
        {
            if (part == null || !Settings.Enabled || sceneEnding || !HighLogic.LoadedSceneIsFlight)
            {
                return;
            }
            if (reports.Open != null)
            {
                bool ofThisCrash = reports.Owns(part);
                Diag.PartLost(part, cause, ofThisCrash);
                if (ofThisCrash)
                {
                    reports.Open.CountLoss(cause);
                }
            }
            if (WarpControl.InSession)
            {
                NoteSessionDanger(); // the crash goes on
                return;
            }
            Vessel vessel = FlightGlobals.ActiveVessel;
            if (part.vessel != vessel || !IsArmed(vessel))
            {
                return;
            }
            if (!Settings.WatchPartLoss)
            {
                NoteDanger(); // does not trigger, but the crash is not over
                return;
            }
            ImpactEvent loss = ImpactEvent.None;
            loss.Hit = true;
            loss.Source = HitSource.PartLoss;
            loss.Category = HitCategory.PartLoss;
            loss.Cause = cause;
            loss.Reason = ReasonOfLoss(part, cause);
            loss.OwnPart = KspHelpers.PartName(part);
            loss.OwnTitle = KspHelpers.PartTitle(part);
            loss.OwnId = part.flightID;
            loss.What = loss.OwnTitle;
            Trigger(loss, vessel);
        }

        /// <summary>KSP event: a part has separated from its parent. Only for the diagnostics.</summary>
        private void OnPartDeCouple(Part part)
        {
            try
            {
                if (part != null && reports.Open != null)
                {
                    Diag.Decouple(part, reports.Owns(part));
                }
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.OnPartDeCouple", e);
            }
        }

        // =====================================================================================================================
        // Trigger
        // =====================================================================================================================

        /// <summary>
        /// Every impact found above ends up here. Starts slow motion, unless the mod is still re-arming after the last session
        /// and this is not clearly a harder hit.
        /// </summary>
        /// <param name="impact">The impact.</param>
        /// <param name="vessel">The active craft.</param>
        private void Trigger(ImpactEvent impact, Vessel vessel)
        {
            NoteDanger();
            if (rearming)
            {
                bool harder = impact.Source != HitSource.PartLoss && lastTriggerSpeed > 0f && impact.Compared >= HarderHit * lastTriggerSpeed;
                if (endedByPlayer || !harder)
                {
                    return;
                }
                rearming = false;
                Log.Info("arm: rearm bypass speed=" + Fmt.F1(impact.Compared) + " threshold=" + Fmt.F1(impact.Threshold)
                    + " last=" + Fmt.F1(lastTriggerSpeed));
            }
            LogTrigger(impact, vessel);

            string reason = WarpControl.TryStart();
            if (reason.Length > 0)
            {
                Log.Info("session: skipped reason=" + reason);
                endedByPlayer = false;
                StartRearming();
                return;
            }
            lastTriggerSpeed = impact.Compared;
            sessionClock = 0f;
            nextRestLook = 0f;
            NoteSessionDanger();
            reports.SessionStarted(vessel, impact);
            Diag.SessionStart();
            RampGuard.Begin(impact, reports.Open);
            PushLimit.Begin();
            JointScale.Begin();
            Diag.Spin(vessel, "start");
            Diag.Sensors();
            ShowMessage(StartMessage(impact));
        }

        /// <summary>The message on the screen when slow motion starts.</summary>
        private static string StartMessage(ImpactEvent impact)
        {
            if (impact.Source == HitSource.PartLoss)
            {
                return "Slow-motion: part lost (" + impact.What + ")";
            }
            return impact.Predicted
                ? "Slow-motion: impact predicted in " + Fmt.F1(impact.Tti) + " s"
                : "Slow-motion: impact at " + Fmt.F0(impact.Speed) + " m/s";
        }

        /// <summary>A short message in the upper middle of the screen.</summary>
        private static void ShowMessage(string text)
        {
            ScreenMessages.PostScreenMessage(text, 3f, ScreenMessageStyle.UPPER_CENTER);
        }

        // =====================================================================================================================
        // Button, window and messages
        // =====================================================================================================================

        /// <summary>Left click on the toolbar button: the mod on or off.</summary>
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

        /// <summary>Right click on the toolbar button: the settings window open or closed.</summary>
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

        /// <summary>The player has changed something in the window. It is saved already.</summary>
        private void OnSettingChanged(SettingChange change)
        {
            switch (change)
            {
                case SettingChange.OnOrMode:
                    SwitchChanged("window");
                    break;
                case SettingChange.WatchOrReport:
                    armedLogged = false;
                    Log.Info("watch: " + Settings.WatchText + " report=" + Settings.ReportMessages);
                    break;
                case SettingChange.AutoEnd:
                    Log.Info("autoend: " + Settings.TimingText);
                    break;
                case SettingChange.Diagnostics:
                    if (Settings.DiagnosticsOn)
                    {
                        Diag.TurnedOn(FlightGlobals.ActiveVessel);
                    }
                    break;
                case SettingChange.PushLimit:
                    break; // used from the next session on
            }
        }

        /// <summary>The mod was switched on or off, or the trigger mode was changed.</summary>
        private void SwitchChanged(string source)
        {
            if (!WarpControl.InSession)
            {
                // A crash that is going on ends here for the report, as the wait to re-arm ends below.
                reports.Close(Settings.Enabled ? ReportTracker.CrashOver : EndReason.Disabled);
            }
            else if (!Settings.Enabled && !KspHelpers.IsPaused)
            {
                EndEverything(EndReason.Disabled);
            }
            // Otherwise slow motion goes on. If the mod was switched off during a pause, CheckSession ends it after the pause.

            rearming = false;
            armedLogged = false;
            Log.Info("toggle: enabled=" + Settings.Enabled + " mode=" + Settings.ModeText + " source=" + source);
            ShowMessage("Slow-motion Impacts: " + (Settings.Enabled ? "ON (" + ModeForPlayers + ")" : "OFF"));
        }

        /// <summary>The trigger mode as a player reads it in a message.</summary>
        private static string ModeForPlayers
        {
            get { return Settings.TriggerBeforeImpact ? "before impact" : "at impact"; }
        }

        /// <summary>
        /// Once per install, in the first flight: says whether the mod is on and where its button is. With many mods the toolbar
        /// is crowded.
        /// </summary>
        private void ShowWelcome()
        {
            Settings.WelcomeShown = true;
            string text = Settings.Enabled
                ? "Slow-motion Impacts is ON (" + ModeForPlayers + "). Its snail button in the toolbar: left click turns it off, right click opens the settings."
                : "Slow-motion Impacts is OFF. Its snail button in the toolbar: left click turns it on, right click opens the settings.";
            ScreenMessages.PostScreenMessage(text, 12f, ScreenMessageStyle.UPPER_CENTER);
            Log.Info("welcome: shown enabled=" + Settings.Enabled + " mode=" + Settings.ModeText);
            Settings.Save("welcome");
        }

        /// <summary>The first line of the settings window.</summary>
        private string StatusText()
        {
            if (!Settings.Enabled)
            {
                return "Off";
            }
            if (WarpControl.InSession)
            {
                return "In slow motion";
            }
            if (rearming)
            {
                return "Re-arming";
            }
            return IsIdle() ? "Paused" : "On";
        }

        /// <summary>
        /// Whether a Watch button can have an effect for the craft the player flies now; the window dims the others. While the
        /// mod is idle that is none of them, except Kerbals for a kerbal on EVA: switching it on is what makes the mod watch the
        /// kerbal.
        /// </summary>
        internal bool WatchApplies(WatchButton which)
        {
            if (!Settings.Enabled || !IsIdle())
            {
                return true;
            }
            Vessel vessel = FlightGlobals.ActiveVessel;
            return which == WatchButton.Kerbals && vessel != null && !vessel.packed && vessel.isEVA;
        }

        /// <summary>Called by Unity several times per frame to draw the user interface.</summary>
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

        // =====================================================================================================================
        // Log lines
        // =====================================================================================================================

        /// <summary>Written once for each craft, and again after a change of the settings.</summary>
        private void LogArmed(Vessel vessel)
        {
            if (armedLogged || rearming)
            {
                return;
            }
            armedLogged = true;
            Log.Info("arm: armed vessel=" + vessel.vesselName + " mode=" + Settings.ModeText + " watch=" + Settings.WatchText);
            Diag.PhysicsSettings(vessel);
        }

        /// <summary>
        /// The craft's threshold, whenever something about it changes, and once per kerbal on EVA the kerbal's values. The
        /// comparison is made without building the text, since this runs on every physics step.
        /// </summary>
        private void LogThreshold(Vessel vessel, CraftInfo own)
        {
            float threshold = Thresholds.Trigger(own.Weakest.Tolerance);
            if (vessel != loggedCraft || own.PartCount != loggedParts || own.Weakest.Tolerance != loggedWeakest.Tolerance
                || own.Weakest.Name != loggedWeakest.Name || vessel.vesselName != loggedName)
            {
                loggedCraft = vessel;
                loggedName = vessel.vesselName;
                loggedWeakest = own.Weakest;
                loggedParts = own.PartCount;
                Log.Info("threshold: vessel=" + vessel.vesselName + " threshold=" + Fmt.F1(threshold) + " weakest=" + own.Weakest.Name
                    + " tolerance=" + Fmt.F1(own.Weakest.Tolerance) + " heaviestPart=" + Fmt.F3(own.HeaviestBody) + " mass=" + Fmt.F3(own.Mass)
                    + " parts=" + own.PartCount);
            }
            if (own.IsEva && loggedKerbal != vessel)
            {
                loggedKerbal = vessel;
                Log.Info("eva: kerbal=" + vessel.vesselName + " crashTolerance=" + Fmt.F1(own.EvaCrashTolerance) + " splatSpeed=" + Fmt.F1(own.EvaSplatSpeed)
                    + (own.EvaSplatEnabled ? "" : " (splat off)") + " mass=" + Fmt.F3(own.Mass) + " threshold=" + Fmt.F1(threshold));
            }
        }

        /// <summary>What has triggered, with all its numbers.</summary>
        private static void LogTrigger(ImpactEvent impact, Vessel vessel)
        {
            string state = " landed=" + (vessel.Landed || vessel.Splashed) + " eva=" + vessel.isEVA;
            if (impact.Source == HitSource.PartLoss)
            {
                Log.Info("trigger: partloss cause=" + impact.Cause + " part=" + impact.OwnPart + " threshold=none" + state + " title=" + impact.What
                    + " alt=" + Fmt.F1((float)vessel.radarAltitude));
            }
            else if (impact.Predicted)
            {
                Log.Info("trigger: predict source=" + impact.Source + " tti=" + Fmt.F2(impact.Tti) + " normalSpeed=" + Fmt.F1(impact.NormalSpeed)
                    + " speed=" + Fmt.F1(impact.Speed) + " threshold=" + Fmt.F1(impact.Threshold) + " side=" + impact.Side + state
                    + " slope=" + Fmt.F0(impact.Slope) + " normal=" + impact.NormalKind + " hit=" + impact.What + " layer=" + impact.Layer
                    + " ownPart=" + impact.OwnPart + " radius=" + Fmt.F1(impact.Radius) + " watch=" + impact.Category);
            }
            else
            {
                Log.Info("trigger: contact source=" + impact.Source + " speed=" + Fmt.F1(impact.Speed) + " normalSpeed=" + Fmt.F1(impact.NormalSpeed)
                    + " threshold=" + Fmt.F1(impact.Threshold) + " side=" + impact.Side + state + " part=" + impact.OwnPart + " other=" + impact.What
                    + " layer=" + impact.Layer + " watch=" + impact.Category + " raw=" + Fmt.F1(impact.RawSpeed >= 0f ? impact.RawSpeed : impact.Speed));
            }
        }

        /// <summary>
        /// KSP event: the warp rate has changed. Logged outside sessions, so the log shows which speed the player or another mod
        /// had set.
        /// </summary>
        private void OnWarpChanged()
        {
            try
            {
                TimeWarp warp = TimeWarp.fetch;
                if (!Settings.Enabled || WarpControl.InSession || warp == null)
                {
                    return;
                }
                float[] rates = warp.Mode == TimeWarp.Modes.LOW ? warp.physicsWarpRates : warp.warpRates;
                int index = warp.current_rate_index;
                float rate = rates != null && index >= 0 && index < rates.Length ? rates[index] : -1f;
                string text = "warp: index=" + index + " rate=" + Fmt.Short(rate) + " target=" + Fmt.Short(warp.tgt_rate) + " mode=" + warp.Mode
                    + " rates=" + WarpControl.RatesText(rates);
                if (text != loggedWarp)
                {
                    loggedWarp = text;
                    Log.Info(text);
                }
            }
            catch (Exception e)
            {
                Log.Error("SlowMoController.OnWarpChanged", e);
            }
        }

        /// <summary>At the end of the scene: how much time the prediction and the shape have taken.</summary>
        private void LogPerformance()
        {
            double tickMs = 1000.0 / Stopwatch.Frequency;
            Log.Info("perf: predict calls=" + predictCalls + (predictCalls > 0
                ? " avgMs=" + Fmt.F3(predictTicks * tickMs / predictCalls) + " maxMs=" + Fmt.F3(predictMaxTicks * tickMs) : ""));
            CraftShape shape = ImpactPredictor.Shape;
            if (shape.BuildSteps > 0)
            {
                Log.Info("perf: shape steps=" + shape.BuildSteps + " avgMs=" + Fmt.F3(shape.BuildTicks * tickMs / shape.BuildSteps)
                    + " maxMs=" + Fmt.F3(shape.BuildMaxTicks * tickMs) + " parts=" + shape.Count);
            }
        }
    }
}
