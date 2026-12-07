using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.SceneManagement;
using UnityEngine.XR.ARFoundation;
using RefinementAction = IndoorAr.IndoorFloorRefinement.Action;
using RefinementSignal = IndoorAr.IndoorFloorRefinement.Signal;
#if ENABLE_INPUT_SYSTEM
using UnityEngine.InputSystem;
#endif

namespace IndoorAr
{
    /// <summary>
    /// Runs one door verification: reads the launch request, drives
    /// IndoorArSession from AR Foundation and the localizer, shows the pin and
    /// HUD, and hands the result to the host.
    /// </summary>
    [DefaultExecutionOrder(100)] // after EventSystem, so an exit tap cancels before tracking loss rebuilds the HUD
    public class IndoorArRunner : MonoBehaviour
    {
        [SerializeField] MonoBehaviour localizerBehaviour; // must implement IIndoorArLocalizer
        [SerializeField] GameObject doorPinPrefab;
        [SerializeField] Camera arCamera;
        // Room-sign OCR while AR localizes. Off keeps the MultiSet-only flow and stops OCR.
        [SerializeField] bool signLocalization = true;
        // The shipped scene uses MultiSet for the first fix. A calibrated sign can also fix an elevator exit.
        [SerializeField] IndoorLocalizationMode localizationMode = IndoorLocalizationMode.MultiSet;

        IIndoorArLocalizer _localizer;
        IndoorArSession _session;
        string _requestJson;
        bool _started;
        Transform _pin;
        IndoorPinMotion _pinMotion;
        Vector3 _pinTarget;
        Vector3 _pinVelocity;
        int _pinFloor;
        Vector3 _pinMapPoint;
        IndoorHud _hud;
        IndoorRoutePath _path;
        float _pinnedFor;
        IndoorFloorBanner _floorBanner = new IndoorFloorBanner();
        bool _delivered;
        Vector3 _scanPos;
        Quaternion _scanRot;
        bool _scanPoseReady;
        float _slowHoldLeft;
        IndoorArState _loggedState;
        bool _stateLogged;
        bool _armingEntry;
        bool _localizeWhenTracking;
        float _sessionStarted;
        IndoorArBaseline _baseline;
        string _baselineLog;
        IndoorSignPoseStatus? _signPoseStatus;
        IndoorSignCalibration _signCalibration;
        string _statusSessionId;
        int _statusSeq;
        string _statusSent;
        Material _pinAmberMaterial;
        Material _pinCoreMaterial;
        IndoorRoomOcrDemo _mlKitOcr;
        IndoorRoomMlKitOcr _iosOcr;
        const float SignRecoveryCooldownS = 5f;
        const int VecEntryFloor = 1;
        IndoorSignTracker _signs;
        (int Floor, string Room, float SeenAt) _recoverySign;
        bool _signRecoveryPending;
        (int Floor, string Plate) _conflictingPlate;
        int _acceptedPoseFloor;
        // Floor hint captured when MultiSet dispatches, before evidence can change in flight.
        int _dispatchedHintFloor;
        // Compare both poses at the same camera position, even if the user moved between requests.
        (int Floor, Matrix4x4 WorldToMap, Quaternion Rotation)? _heldStartPose;
        // A hinted fix confirms a held unhinted guess only if both put the camera in the same spot and heading.
        const float StartAgreementMaxShiftM = 2f;
        const float StartAgreementMaxTurnDeg = 20f;
        // Walk 1 (Dec 5): the unhinted start pose was flipped and every later fix disagreed by 178-180°.
        const float StartFlipMinTurnDeg = 150f;
        (int Floor, Quaternion Rotation)? _startPose;
        bool _needsStartHeadingCheck;
        int? _startHeadingAttempt;
        float _nextSignRecoveryAt;
        SignFirstLocalizer _signFirst;
        IndoorFloorArrivalAlignment _floorArrival;
        readonly HashSet<int> _sessionAttempts = new HashSet<int>();
        const float ConnectorFailureHoldS = 3f;
        float _connectorFailureUntil;
        IndoorStairsLeg _stairs;
        IndoorRoutePlan _plan;
        readonly IndoorFloorRefinement _floorRefinement = new IndoorFloorRefinement();
        // Keep the snap within one step of the lobby marker to limit the map shift.
        const float ElevatorExitSnapRadiusM = 1.1f;
        bool _elevatorExitPending;
        bool _automaticExitRequestOutstanding;
        // AR tracking dropped while the elevator leg awaited its exit: the heading is unknown until a fresh pose.
        bool _elevatorTrackingLost;
        bool _elevatorSawPressureTravel;
        // Supported floors, parsed once per session: routing and both pose gates read them every frame.
        Dictionary<int, IndoorWalkGrid> _grids;
        (int Floor, float Y)[] _floorHeights;
        // Diagnostics DX2 to DX6: fixed-label lines from counts and enums, never a position.
        readonly FrozenCameraDetector _frozenCamera = new FrozenCameraDetector();
        readonly FloorTransitionTracker _floorTransitions = new FloorTransitionTracker();
        readonly LimitedEpisodeTracker _limited = new LimitedEpisodeTracker();
        readonly WaypointChurnMeter _churn = new WaypointChurnMeter();
        readonly RouteBlockTracker _routeBlock = new RouteBlockTracker();
        ARCameraManager _cameraFrames;
        int _frameCount;
        string _limitedReason;
        Vector3 _lastPinnedMapPosition;
        Quaternion _lastPinnedMapRotation;
        bool _pinnedMapSeen;

        /// <summary>Receives each DX line. Unset, the line goes to the console on a device and nowhere in the editor.</summary>
        public Action<string> DiagnosticSink { get; set; }
        internal Action StartPressureSampling { get; set; } = IndoorArPressure.Start;
        internal Action StopPressureSampling { get; set; } = IndoorArPressure.Stop;
        internal delegate bool PressureRead(out float hpa, out double capturedAtS);
        internal PressureRead ReadPressure { get; set; } = IndoorArPressure.TryRead;
        internal Func<string, bool> CanLoadScene { get; set; } = Application.CanStreamedLevelBeLoaded;
        internal Func<double> RouteClock { get; set; } = () => Time.realtimeSinceStartupAsDouble;
        internal Func<float> FrameDeltaS { get; set; } = () => Time.unscaledDeltaTime;
        // Platform reachability: interface state only, so a captive portal reads as online and hits the VPS timeout.
        internal Func<bool> NetworkReachable { get; set; } = () => Application.internetReachability != NetworkReachability.NotReachable;

        public void Configure(MonoBehaviour localizer, GameObject pinPrefab, Camera camera)
        {
            localizerBehaviour = localizer;
            doorPinPrefab = pinPrefab;
            arCamera = camera;
        }

        public void SetLocalizationMode(IndoorLocalizationMode mode) => localizationMode = mode;

        /// <summary>Replaces the bundled sign calibration. Call before Start.</summary>
        public void SetSignCalibration(IndoorSignCalibration calibration) => _signCalibration = calibration;

        IEnumerator Start()
        {
            _localizer = (IIndoorArLocalizer)localizerBehaviour;
            var signFirst = localizationMode == IndoorLocalizationMode.SignFirst;
            if (signLocalization || signFirst)
                _signCalibration ??= IndoorSignCalibration.Parse(Resources.Load<TextAsset>("IndoorSignCalibration")?.text);
            if (signFirst || signLocalization && _signCalibration.CanPose(SystemInfo.deviceModel))
                _localizer = _signFirst = new SignFirstLocalizer(_localizer, _signCalibration, signFirst && signLocalization)
                    { CandidatePoseValidator = IsCandidateSignPoseAllowed };
            if (localizerBehaviour is MultiSetLocalizer multiSet)
            {
                var trackingReady = multiSet.TrackingReady;
                // The SDK can drain a queued request before this runner's Update notices lost reachability.
                multiSet.TrackingReady = () => trackingReady()
                    && (!(_elevatorExitPending || _floorRefinement.Active) || NetworkReachable());
            }
            _localizer.CandidatePoseValidator = IsCandidateMultiSetPoseAllowed;
            _localizer.HintProvider = FloorHint;
            ArCameraDiagnostics.Attach();
            _cameraFrames = arCamera != null ? arCamera.GetComponent<ARCameraManager>() : null;
            if (_cameraFrames != null) _cameraFrames.frameReceived += OnCameraFrame;
            _mlKitOcr = GetComponent<IndoorRoomOcrDemo>();
            _iosOcr = GetComponent<IndoorRoomMlKitOcr>();
            if (_mlKitOcr != null) _mlKitOcr.Result += OnSignRead;
            if (_iosOcr != null) _iosOcr.Result += OnSignRead;
            UpdateSignOcr();
            if (!Application.isEditor)
                Debug.Log($"[IndoorAr] mode={localizationMode} signLocalization={signLocalization}");
            var json = IndoorArBridge.ReadRequestJson();
            if (ArSessionLifecycle.StartNeedsLoader(Application.isEditor, ArSessionLifecycle.LoaderActive,
                IndoorArRouterHold.Holds(json)))
            {
                // A scene reloaded after the last exit finds the loader torn down; nothing else would start it.
                _armingEntry = true;
                var init = ArSessionLifecycle.InitializeOnEntry(true);
                while (init.MoveNext()) yield return init.Current;
                _armingEntry = false;
                ArSessionLifecycle.RestartArComponents();
                json = IndoorArBridge.ReadRequestJson();
            }
            // A scene reloaded while a restarted loader still runs has a fresh pose driver with the same fault.
            ArSessionLifecycle.DriveCameraFromXrInput();
            BeginSession(json);
            if (_session == null || _session.State == IndoorArState.Done) yield break;
            var started = _session;
            yield return ARSession.CheckAvailability();
            if (_session != started) yield break; // a restart already authenticated the newer session
            // Editor smoke must never authenticate or consume VPS quota.
            _session.OnArSupport(!Application.isEditor && ARSession.state != ARSessionState.Unsupported);
            NoteArReady();
            if (_session.State == IndoorArState.Auth) _localizer.Authenticate();
        }

        // A host that only unpauses the player keeps this object. The launch
        // JSON is the new session; the previous door and the delivered flag are not.
        void BeginSession(string json)
        {
            var restart = _started;
            _started = true;
            _sessionStarted = Time.realtimeSinceStartup;
            _stateLogged = false;
            EndLimitedEpisode(LimitedEpisodeEnd.SessionReplaced);
            ReleaseSession();
            _requestJson = json;
            _delivered = false;
            _pinnedFor = 0f;
            _floorBanner = new IndoorFloorBanner();
            _scanPoseReady = false;
            _slowHoldLeft = 0f;
            _signs = new IndoorSignTracker();
            _recoverySign = default;
            _signRecoveryPending = false;
            _conflictingPlate = default;
            _acceptedPoseFloor = 0;
            _nextSignRecoveryAt = 0f;
            _signPoseStatus = null;
            _frozenCamera.Reset();
            _floorTransitions.Reset();
            _floorArrival = new IndoorFloorArrivalAlignment();
            _limited.Reset();
            _churn.Reset();
            _routeBlock.Reset();
            _pinnedMapSeen = false;
            _statusSessionId = System.Guid.NewGuid().ToString("N");
            _statusSeq = 0;
            _statusSent = null;
            _sessionAttempts.Clear();
            _localizeWhenTracking = false;
            // Localizers outlive a warm launch; nothing they held belongs to this session's AR world.
            _signFirst?.Reset();
            if (restart) _localizer.AbandonPending();
            if (!IndoorArContract.TryParseRequest(json, out var request))
            {
                Deliver(IndoorArContract.Error(IndoorArContract.BadRequest, 0, 0));
                return;
            }
            if (request.OutdoorOnly)
            {
                // The outdoor scene reads the same request and answers it. Exports without that scene say so.
                if (CanLoadScene(IndoorArContract.OutdoorScene))
                    SceneManager.LoadScene(IndoorArContract.OutdoorScene);
                else
                    Deliver(IndoorArContract.Unavailable(0, 0));
                return;
            }
            if (!Application.isEditor && ArSessionLifecycle.LoaderActive) ArXrInputProbe.Probe();
            _session = new IndoorArSession(request, _localizer.MapCode,
                failureHoldS: Application.isEditor ? 0f : IndoorArSession.FailureHoldS);
            _dispatchedHintFloor = 0;
            _heldStartPose = null;
            _startPose = null;
            _needsStartHeadingCheck = false;
            _startHeadingAttempt = null;
            if (_session.State == IndoorArState.Done) return; // MAP_MISMATCH, delivered in Update
            _session.PressureSamplingStopped += StopPressureSampling;
            _session.Retrying += OnLocalizationRetry;
            if (_session.PressureSamplingAllowed) StartPressureSampling();
            _grids = IndoorWalkGrid.LoadFloors(Resources.Load<TextAsset>("IndoorWalkGrid")?.text);
            _floorHeights = _grids.Select(entry => (entry.Key, entry.Value.FloorY)).ToArray();
            _stairs = new IndoorStairsLeg(Resources.Load<TextAsset>("IndoorStairs")?.text);
            ResetRoutePlan(CreateRoutePlan(IndoorConnectorPreference.Automatic));
            _baseline = new IndoorArBaseline();
            _baselineLog = null;
            _baseline.NoteSessionOpened(NowMs());
            AttachHud();
            _session.LocalizeRequested += RequestLocalization;
            _session.FallbackStopped += StopMultiSetFallback;
            _localizer.CandidateLocalized += OnMultiSetCandidateLocalized;
            _localizer.Authenticated += _session.OnAuthenticated;
            _localizer.AuthFailed += _session.OnAuthFailed;
            _localizer.AttemptStarted += OnAttemptStarted;
            _localizer.Localized += OnLocalizedObserved;
            _localizer.NotLocalized += OnNotLocalized;
            if (!restart || Application.isEditor) return;
            ArSessionLifecycle.SetArComponents(true);
            var ar = UnityEngine.Object.FindAnyObjectByType<ARSession>();
            if (ar != null) ar.Reset();
            _session.OnArSupport(ARSession.state != ARSessionState.Unsupported);
            NoteArReady();
            if (_session.State == IndoorArState.Auth) _localizer.Authenticate();
        }

        void Update()
        {
            if (_localizer != null && !_armingEntry)
            {
                var json = IndoorArBridge.ReadRequestJson();
                if (json != null && json != _requestJson)
                {
                    if (Application.isEditor || !ArSessionLifecycle.ShouldInitialize(ArSessionLifecycle.LoaderActive))
                        BeginSession(json);
                    else
                    {
                        _armingEntry = true;
                        StartCoroutine(ArmEntry(json));
                    }
                }
            }
            UpdateSignOcr();
            if (_session == null || _delivered) return;
            if (_session.PressureSamplingAllowed && ReadPressure(out var hpa, out var capturedAtS))
                _session.OnPressure(hpa, capturedAtS);
            if (BackPressed()) OnHudExit();
            if (_session.State != IndoorArState.Init) NoteArReady();
            var tracking = ARSession.state == ARSessionState.SessionTracking;
            if (!tracking && _plan?.ElevatorLeg is { AwaitingExit: true }
                && (_elevatorSawPressureTravel || _session.FloorTrend != IndoorFloorTrend.None))
                _elevatorTrackingLost = true;
            if (tracking) TryAutoSnapElevatorExit();
            if (_session.State == IndoorArState.Localizing
                && (_localizeWhenTracking && tracking
                    || _elevatorExitPending && _session.ElevatorExitOffline == NetworkReachable()
                    || !_elevatorExitPending && NeedsElevatorExitFix()))
                RequestLocalization();
            var pinnedBeforeLoss = _session.State == IndoorArState.Pinned;
            if (pinnedBeforeLoss && !tracking)
            {
                var decision = _floorRefinement.On(RefinementSignal.TrackingLost);
                if (decision.Kind != RefinementAction.KeepPin)
                {
                    ApplyFloorRefinement(decision);
                    _session.OnTrackingLost();
                    _baseline?.NoteTrackingLost();
                    LogBaseline();
                }
            }
            if (tracking && _session.State == IndoorArState.Pinned && NeedsElevatorExitFix())
                _session.OnElevatorArrival();
            NoteLimitedTracking(tracking, pinnedBeforeLoss);
            NoteFrozenCamera(tracking);
            if (_session.State == IndoorArState.Pinned)
            {
                TickFloorRefinement(tracking);
                _pinnedFor += FrameDeltaS();
                var cameraY = CameraInMap().y;
                // Keep the departure pressure anchor while the tracked pose passes other storeys.
                if (_plan.ElevatorLeg is not { AwaitingExit: true } elevator
                    || _session.PoseFloor(cameraY, _floorHeights) == elevator.From)
                    _session.OnTrackedPose(cameraY, _floorHeights);
                _lastPinnedMapPosition = _localizer.MapSpace.position;
                _lastPinnedMapRotation = _localizer.MapSpace.rotation;
                _pinnedMapSeen = true;
                if (tracking) TryCheckStartHeading(cameraY);
            }
            else
            {
                _pinnedFor = 0f;
                CancelStartHeadingCheck();
            }
            _session.Tick(FrameDeltaS());
            _signFirst?.Tick(FrameDeltaS());
            if (!_stateLogged || _loggedState != _session.State)
            {
                _loggedState = _session.State;
                _stateLogged = true;
                if (!Application.isEditor)
                    Debug.Log($"[IndoorAr] state={_loggedState} elapsedMs={(long)((Time.realtimeSinceStartup - _sessionStarted) * 1000)} attempts={_session.Queries} multisetFallback={_localizer.FallbackStatus}");
            }
            UpdateHud();
            PostStatus();
            if (_session.ReadyToDeliver) Deliver(_session.ResultJson);
        }

        void AttachHud()
        {
            var hudObject = new GameObject("Indoor HUD");
            hudObject.transform.SetParent(_localizer.MapSpace, false);
            _hud = hudObject.AddComponent<IndoorHud>();
            _hud.Initialize(arCamera);
            _hud.DiagnosticSink = Diag;
            _hud.ExitRequested += OnHudExit;
            _hud.HereRequested += OnHudHere;
            _hud.SwitchConnectorRequested += OnSwitchConnector;
            _hud.ElevatorExitRequested += OnHudFloorConfirmation;
            _hud.DoneRequested += OnHudDone;
            _hud.RetryRequested += OnHudRetry;
            if (EventSystem.current == null)
            {
                var events = new GameObject("HUD EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
                events.transform.SetParent(transform, false);
            }
        }

        void OnHudExit()
        {
            _session?.Cancel();
            _localizer?.DropQueuedFallback();
        }

        void RequestLocalization()
        {
            CancelStartHeadingCheck();
            CancelElevatorExitRefinement();
            _elevatorExitPending |= NeedsElevatorExitFix();
            if (_elevatorExitPending && !NetworkReachable())
            {
                _localizeWhenTracking = false;
                _automaticExitRequestOutstanding = false;
                if (!_session.ElevatorExitOffline)
                {
                    _session.SetElevatorExitOffline(true);
                    if (_signFirst != null) _signFirst.LocalizeElevatorExit(false);
                    else _localizer.DropQueuedFallback();
                }
                return;
            }
            // MultiSet must wait for tracking. After an offline exit, keep the sign window open until VPS can start.
            _localizeWhenTracking = ARSession.state != ARSessionState.SessionTracking;
            if (_localizeWhenTracking) return;
            _session.SetElevatorExitOffline(false);
            _automaticExitRequestOutstanding = _elevatorExitPending;
            StartLocalization(_elevatorExitPending);
        }

        void RetireFloorRefinement(int attemptId)
        {
            _sessionAttempts.Remove(attemptId);
            _automaticExitRequestOutstanding = false;
        }

        void ClearElevatorExitRefinement() =>
            RetireFloorRefinement(_floorRefinement.On(RefinementSignal.Cancel).AttemptId);

        void CancelElevatorExitRefinement() => ApplyFloorRefinement(_floorRefinement.On(RefinementSignal.Cancel));

        void TickFloorRefinement(bool tracking)
        {
            if (!_floorRefinement.Active) return;
            ApplyFloorRefinement(_floorRefinement.Tick(RouteClock(), tracking,
                tracking && NetworkReachable(), _localizer.FallbackAvailable));
        }

        bool ApplyFloorRefinement(IndoorFloorRefinement.Decision decision, float? confidence = null)
        {
            switch (decision.Kind)
            {
                case RefinementAction.Request:
                    StartLocalization(elevatorExit: true);
                    return true;
                case RefinementAction.Reject:
                    if (_sessionAttempts.Remove(decision.AttemptId)) LogFloorRefinement(decision);
                    return true;
                case RefinementAction.Accept:
                    LogFloorRefinement(decision);
                    RetireFloorRefinement(decision.AttemptId);
                    _elevatorTrackingLost = false;
                    _session.OnLocalized(confidence, background: true);
                    _acceptedPoseFloor = _session.PoseFloor(CameraInMap().y, _floorHeights);
                    NoteRepin();
                    LogBaseline();
                    return true;
                case RefinementAction.GiveUp:
                    RetireFloorRefinement(decision.AttemptId);
                    _localizer.DropQueuedFallback();
                    return true;
                default:
                    return false;
            }
        }

        void LogFloorRefinement(IndoorFloorRefinement.Decision decision)
        {
            var (confidence, shiftM, turnDeg, attempt) = decision.Result;
            Diag(IndoorArDiagnostics.RefinementResultLine(decision.Kind == RefinementAction.Accept, confidence, shiftM, turnDeg, attempt,
                decision.Override));
        }

        void StartLocalization(bool elevatorExit)
        {
            _baseline?.NoteAttemptStarted(NowMs());
            if (!Application.isEditor)
                Debug.Log($"[IndoorAr] localization attempt={_session.Queries + 1} elapsedMs={(long)((Time.realtimeSinceStartup - _sessionStarted) * 1000)}");
            if (elevatorExit) _localizer.LocalizeElevatorExit();
            else _localizer.Localize();
            LogBaseline();
        }

        void TryCheckStartHeading(float cameraY)
        {
            if (!_needsStartHeadingCheck || _floorRefinement.Active || !NetworkReachable()
                || !_localizer.FallbackAvailable) return;
            _needsStartHeadingCheck = false;
            if (_startPose is not { Floor: var floor } || _session.PoseFloor(cameraY, _floorHeights) != floor
                || _session.PoseConflictsWithSign(cameraY, _floorHeights)) return;
            _startHeadingAttempt = 0; // The SDK assigns the attempt ID at dispatch.
            ((IIndoorArLocalizer)localizerBehaviour).Localize();
        }

        void CancelStartHeadingCheck()
        {
            _needsStartHeadingCheck = false;
            if (!_startHeadingAttempt.HasValue) return;
            _startHeadingAttempt = null;
            _localizer.DropQueuedFallback();
        }

        void OnAttemptStarted(int attemptId)
        {
            if (_startHeadingAttempt.HasValue)
            {
                _startHeadingAttempt = attemptId;
                _session.OnAttemptStarted(background: true);
                return;
            }
            _sessionAttempts.Add(attemptId);
            _floorRefinement.On(RefinementSignal.AttemptStarted, attemptId);
            _session?.OnAttemptStarted(background: _floorRefinement.Active);
        }

        void OnNotLocalized(int attemptId)
        {
            if (_startHeadingAttempt == attemptId)
            {
                _startHeadingAttempt = null;
                return;
            }
            if (_floorRefinement.Active && ApplyFloorRefinement(
                _floorRefinement.On(RefinementSignal.NotLocalized, attemptId, RouteClock()))) return;
            if (!_sessionAttempts.Remove(attemptId)) return;
            if (_automaticExitRequestOutstanding && !_floorRefinement.Active)
                _automaticExitRequestOutstanding = false;
            _session?.OnNotLocalized();
        }

        void OnLocalizedObserved(float? confidence)
        {
            if (_session.State == IndoorArState.Pinned
                && ApplyFloorRefinement(_floorRefinement.On(RefinementSignal.Localized), confidence)) return;
            var fromSigns = _signFirst?.FromSigns == true;
            var cameraInMap = CameraInMap();
            if (fromSigns)
            {
                LogLocalizationResult(cameraInMap.y, "unavailable", confidence);
                NoteStartPoseTurn(_localizer.MapSpace.rotation, "sign");
            }
            else if (_startHeadingAttempt.HasValue && _session.State == IndoorArState.Pinned)
            {
                _startHeadingAttempt = null;
                _session.OnLocalized(confidence, background: true);
                ResetRoutePlan();
                NoteRepin();
                return;
            }
            else
            {
                if (_session.ElevatorExitOffline) return;
                if (RejectMultiSetFloorConflict(cameraInMap)) return;
            }
            var wasPinned = _session.WasPinned;
            var wasLocalizing = _session.State == IndoorArState.Localizing;
            _session.OnLocalized(confidence);
            if (wasLocalizing && _session.State == IndoorArState.Pinned)
            {
                _signRecoveryPending = false;
                _acceptedPoseFloor = _session.PoseFloor(cameraInMap.y, _floorHeights);
            }
            if (_session.State == IndoorArState.Pinned) _elevatorTrackingLost = false;
            if (wasPinned && wasLocalizing && _session.State == IndoorArState.Pinned)
            {
                // Target-floor evidence was confirmed when the exit became pending.
                if (_elevatorExitPending && _plan.ElevatorLeg is { } elevator
                    && elevator.ConfirmExit(elevator.To, _session.PoseFloor(cameraInMap.y, _floorHeights)))
                {
                    _elevatorExitPending = _automaticExitRequestOutstanding = false;
                    if (fromSigns) _floorArrival.MarkUsed(elevator.To);
                }
                if (_plan.StartFloor > 0) _pinnedFor = LiveDoorHud.LocationFoundHoldS;
                NoteRepin();
            }
            if (!wasPinned && _session.WasPinned)
            {
                _heldStartPose = null;
                _startPose = (_acceptedPoseFloor, _localizer.MapSpace.rotation);
                if (fromSigns) _needsStartHeadingCheck = false;
                _baseline?.NotePoseAccepted(NowMs(), fromSigns);
            }
            LogBaseline();
        }

        void OnMultiSetCandidateLocalized(Transform candidate, string mapHash, float? confidence)
        {
            if (_session == null || arCamera == null) return;
            LogLocalizationResult(candidate.InverseTransformPoint(arCamera.transform.position).y, mapHash, confidence);
            NoteStartPoseTurn(candidate.rotation, "MultiSet");
        }

        void NoteStartPoseTurn(Quaternion rotation, string source)
        {
            if (_startPose is { } start)
                Diag(IndoorArDiagnostics.StartPoseTurnLine(source, Quaternion.Angle(start.Rotation, rotation)));
        }

        void LogLocalizationResult(float poseY, string mapHash, float? confidence)
        {
            Diag(IndoorArDiagnostics.LocalizationResultLine(mapHash,
                _session.PoseFloor(poseY, _floorHeights), poseY, _floorHeights, confidence));
        }

        // OCR keeps reading while pinned so a confirmed reread can refresh floor evidence and recover sign alignment.
        void UpdateSignOcr()
        {
            var on = signLocalization && !_delivered && _session != null
                && _session.State is IndoorArState.Init or IndoorArState.Auth or IndoorArState.Localizing or IndoorArState.Pinned;
            if (_mlKitOcr != null) _mlKitOcr.enabled = on;
            if (_iosOcr != null) _iosOcr.enabled = on;
        }

        void OnSignRead(string text, IndoorRoomMatch match, float recognitionStarted, IndoorSignObservation observation)
        {
            if (!signLocalization || _session == null || _delivered || _signs == null
                || recognitionStarted < _sessionStarted) return;
            var now = Time.unscaledTime;
            var ocrMs = (long)((Time.realtimeSinceStartup - recognitionStarted) * 1000);
            _baseline?.NoteOcrRead(ocrMs);
            IndoorSignFloor.TryFrameFloor(text, out var floor, out var label, out var plate);
            // Log only derived OCR data so the recognized text stays private.
            if (!Application.isEditor)
                Debug.Log($"[IndoorAr] sign read status={match?.Status} room={match?.Landmark?.Id ?? "none"} floor={floor} label={label} ocrMs={ocrMs} corners={observation != null}");
            if (floor == 0) return; // No labeled room or conflicting floors.
            if (_signs.Observe(match, now))
            {
                if (!Application.isEditor) Debug.Log($"[IndoorAr] sign confirmed room={_signs.Confirmed.Id}");
                _baseline?.NoteSignConfirmed(NowMs());
                LogBaseline();
            }
            var floorBefore = _signs.Floor;
            if (!_signs.ObserveFloor(floor, now, plate, out var confirmedPlate)) return;
            // A directory room confirmed in this frame is preferred: it also names the room and its position.
            var roomInView = match?.Status == IndoorRoomMatchStatus.Matched && _signs.InView(now)
                && match.Landmark.Id == _signs.Confirmed.Id;
            if (floorBefore != floor && !Application.isEditor)
                Debug.Log($"[IndoorAr] sign floor confirmed floor={floor} room={(roomInView ? _signs.Confirmed.Id : "none")}");
            var room = roomInView ? _signs.Confirmed : null;
            var corroborated = confirmedPlate != null && _conflictingPlate.Floor == floor
                && _conflictingPlate.Plate != confirmedPlate;
            if (!corroborated && ConflictsWithFreshFloorFix(floor))
            {
                if (confirmedPlate != null) _conflictingPlate = (floor, confirmedPlate);
                return;
            }
            _conflictingPlate = default;
            var sameRecoverySign = _recoverySign.Floor == floor && _recoverySign.Room == room?.Id
                && now - _recoverySign.SeenAt <= IndoorSignTracker.ReadWindowS;
            if (sameRecoverySign) _recoverySign.SeenAt = now;
            if (roomInView) _session.OnSignConfirmed(room);
            else _session.OnSignFloor(floor);
            if (_session.State == IndoorArState.Arrived)
            {
                UpdateSignOcr();
                UpdateHud();
                return;
            }
            if (roomInView && observation?.RoomId == room.Id
                && TryAlignOnArrival(floor, observation, recognitionStarted)) return;
            if (_session.State == IndoorArState.Pinned)
            {
                var cameraInMap = CameraInMap();
                var climbing = ARSession.state == ARSessionState.SessionTracking
                    && _plan.StairProgressAt(cameraInMap).OnStairs;
                if (NeedsElevatorExitFix()) _session.OnElevatorArrival();
                else if (!climbing
                    && (localizationMode == IndoorLocalizationMode.MultiSet || _signFirst?.FromSigns != true)
                    && (RejectMultiSetFloorConflict(cameraInMap)
                        || (!sameRecoverySign && now >= _nextSignRecoveryAt && SignSuggestsPoseDrift(cameraInMap, room))))
                {
                    // Continuous reads of this sign can refresh the hint without starting another recovery.
                    _recoverySign = (floor, room?.Id, now);
                    _nextSignRecoveryAt = now + SignRecoveryCooldownS;
                    ResetRoutePlan();
                    _signRecoveryPending = true;
                    _session.OnTrackingLost();
                }
            }
            else if (_session.State == IndoorArState.Localizing && !_elevatorExitPending && NeedsElevatorExitFix())
                RequestLocalization();
            _session.OnSignInView();
            if (roomInView && _signFirst != null && observation != null && observation.RoomId == _signs.Confirmed.Id
                && (localizationMode == IndoorLocalizationMode.SignFirst || _elevatorExitPending))
                ObserveSignPose(observation);
        }

        bool TryAlignOnArrival(int floor, IndoorSignObservation observation, float recognitionStarted)
        {
            if (_session.State != IndoorArState.Pinned || !_floorArrival.Handles(floor)
                || ARSession.state != ARSessionState.SessionTracking
                || _session.PoseFloor(CameraInMap().y, _floorHeights) != floor
                || !_floorArrival.TryAlign(_localizer.MapSpace, _signCalibration, observation,
                    RouteClock() - (Time.realtimeSinceStartup - recognitionStarted),
                    y => _session.PoseFloor(y, _floorHeights))) return false;
            CancelElevatorExitRefinement();
            _elevatorTrackingLost = false;
            _plan.RebuildArrivalRoute(_session, CameraInMap());
            return true;
        }

        bool ConflictsWithFreshFloorFix(int floor)
        {
            var fusion = _session.Fusion;
            // The planned exit sign can confirm the ride even when pressure never settles.
            if (floor == fusion.SignFloor || _plan?.ElevatorLeg is { AwaitingExit: true } exit && floor == exit.To)
                return false;
            return _acceptedPoseFloor == fusion.SignFloor && fusion.SignValid(_session.PressureClock());
        }

        // A door plate is only legible from a few metres; a pose farther from that door is wrong.
        const float SignReadRangeM = 8f;

        bool SignSuggestsPoseDrift(Vector3 cameraInMap, IndoorRoomLandmark room)
        {
            if (room == null || _plan.ElevatorLeg is { AwaitingExit: true }) return false;
            var offset = cameraInMap - room.DoorPositionInMap;
            return offset.x * offset.x + offset.z * offset.z > SignReadRangeM * SignReadRangeM;
        }

        bool RejectMultiSetFloorConflict(Vector3 cameraInMap)
        {
            if (!_session.PoseConflictsWithSign(cameraInMap.y, _floorHeights)) return false;
            var poseFloor = _session.PoseFloor(cameraInMap.y, _floorHeights);
            var pose = poseFloor == -1 ? "unsupported" : poseFloor == 0 ? "unknown" : poseFloor.ToString();
            Debug.Log($"[IndoorAr] floor conflict sign={(_session.FloorSign == null ? "none" : _session.FloorSign.Floor.ToString())} pose={pose}");
            if (_session.State == IndoorArState.Localizing) _session.OnNotLocalized();
            return true;
        }

        // A sign pose may pose the map only while the session wants or holds a pose, and only on the sign's floor.
        bool IsCandidateSignPoseAllowed(Vector3 cameraInMap)
        {
            if (_floorRefinement.Active || _session == null
                || _session.State is not (IndoorArState.Localizing or IndoorArState.Pinned)) return false;
            if (_elevatorExitPending)
                return _session.PoseFloor(cameraInMap.y, _floorHeights) == _plan.ElevatorLeg.To;
            return localizationMode == IndoorLocalizationMode.SignFirst
                && !NeedsElevatorExitFix() && !_session.PoseConflictsWithSign(cameraInMap.y, _floorHeights);
        }

        // "I'm on Floor X" after tracking was lost in the elevator: no route until a fresh pose lands.
        bool FindingWayAfterElevator => _elevatorTrackingLost && _plan?.ElevatorLeg is { AwaitingExit: false };

        bool NeedsElevatorExitFix() => _plan?.ElevatorLeg is { AwaitingExit: true } elevator
            && _session.Fusion.TryHint(_session.PressureClock(), out var floor, out _) && floor == elevator.To;

        MultiSetHint? FloorHint()
        {
            if (_session == null) return null;
            _dispatchedHintFloor = 0;
            if (_floorRefinement.Hint is { } hint) return hint;
            var floor = _session.HintFloor(out var position);
            if (_startHeadingAttempt.HasValue && _session.State == IndoorArState.Pinned && _startPose is { } start)
                floor = start.Floor;
            else if (floor == 0 && !_session.WasPinned && _heldStartPose is { } held)
                floor = held.Floor;
            // Leave the retry open to other floors when the entry guess yields no pose.
            else if (floor == 0 && _session.CanHintEntryFloor)
                floor = VecEntryFloor;
            var grid = floor is >= IndoorFloorFusion.MinFloor and <= IndoorFloorFusion.MaxFloor ? Grid(floor) : null;
            _dispatchedHintFloor = grid == null ? 0 : floor;
            return grid == null ? null : new MultiSetHint(grid.FloorY, position, floor: floor);
        }

        IndoorWalkGrid Grid(int floor) => _grids.GetValueOrDefault(floor);

        bool IsCandidateMultiSetPoseAllowed(Transform candidateMapSpace)
        {
            if (_session == null || arCamera == null) return false;
            if (localizerBehaviour is MultiSetLocalizer multiSet && !multiSet.FloorHintSent)
                _dispatchedHintFloor = 0;
            var confidence = _localizer.LastConfidence;
            var confident = confidence >= IndoorFloorRefinement.MultiSetMinConfidence;
            // The first fix has no prior map to jump-check, so a weak answer must not move the map at all.
            if (!_session.WasPinned && _session.State == IndoorArState.Localizing && !confident)
            {
                Diag(IndoorArDiagnostics.StartPoseRejectedLine(confidence));
                return false;
            }
            var cameraPosition = arCamera.transform.position;
            var cameraInMap = candidateMapSpace.InverseTransformPoint(cameraPosition);
            if (_session.State == IndoorArState.Pinned && _floorRefinement.Active)
            {
                var poseFloor = _session.PoseFloor(cameraInMap.y, _floorHeights);
                var decision = _floorRefinement.On(RefinementSignal.Candidate,
                    pose: (cameraPosition, cameraInMap, candidateMapSpace.rotation, confidence, poseFloor));
                if (decision.WrongFloor is { } wrongFloor)
                    Diag(IndoorArDiagnostics.RefinementWrongFloorLine(wrongFloor.Kind, wrongFloor.Target, wrongFloor.Actual));
                return decision.Kind == RefinementAction.AllowPose;
            }
            if (_session.State == IndoorArState.Pinned && _startHeadingAttempt.HasValue)
                return AllowsStartFlip(candidateMapSpace.rotation, cameraInMap, confidence);
            if (_session.State != IndoorArState.Localizing) return false;
            if (_elevatorExitPending && (!NetworkReachable()
                || _session.PoseFloor(cameraInMap.y, _floorHeights) != _plan.ElevatorLeg.To)) return false;
            if (_signRecoveryPending) return AllowsRecoveryRepin(candidateMapSpace.rotation, cameraInMap, confidence);
            if (!_session.WasPinned)
            {
                var poseFloor = _session.PoseFloor(cameraInMap.y, _floorHeights);
                if (poseFloor > 0 && !ConfirmsStartPose(candidateMapSpace, cameraPosition, cameraInMap, poseFloor))
                {
                    Diag(IndoorArDiagnostics.StartPoseHeldLine(poseFloor, confidence));
                    return false;
                }
            }
            if (RejectMultiSetFloorConflict(cameraInMap)) return false;
            if (!_session.WasPinned) _needsStartHeadingCheck = _dispatchedHintFloor > 0;
            return true;
        }

        bool ConfirmsStartPose(Transform candidate, Vector3 cameraPosition, Vector3 cameraInMap, int floor)
        {
            if (_dispatchedHintFloor == 0)
            {
                var evidence = _session.EvidenceFloor;
                if (evidence == 0 || evidence == floor)
                    _heldStartPose = (floor, candidate.worldToLocalMatrix, candidate.rotation);
                return false;
            }
            if (_dispatchedHintFloor != floor)
            {
                _heldStartPose = null;
                return false;
            }
            var held = _heldStartPose;
            _heldStartPose = null;
            // A real floor source can supersede a guess on another floor.
            return held == null || held.Value.Floor != floor
                || (Vector3.Distance(held.Value.WorldToMap.MultiplyPoint3x4(cameraPosition), cameraInMap) <= StartAgreementMaxShiftM
                    && Quaternion.Angle(held.Value.Rotation, candidate.rotation) <= StartAgreementMaxTurnDeg);
        }

        // A recovery runs because a sign says the pin is wrong, so a large shift is expected; gate on confidence and floor.
        bool AllowsRecoveryRepin(Quaternion rotation, Vector3 cameraInMap, float? confidence)
        {
            var (currentFloor, poseFloor, shiftM, turnDeg) = RepinDelta(rotation, cameraInMap);
            var barometerFloor = _session.SettledBarometerFloor;
            var disagreesWithBoth = currentFloor > 0 && barometerFloor > 0
                && poseFloor != currentFloor && poseFloor != barometerFloor;
            if (confidence >= IndoorFloorRefinement.MultiSetMinConfidence && !disagreesWithBoth
                && !RejectMultiSetFloorConflict(cameraInMap)) return true;
            Diag(IndoorArDiagnostics.RepinRejectedLine(confidence, shiftM, turnDeg, poseFloor));
            return false;
        }

        // Only a very sure, same-floor fix that flips the start heading replaces a pin the user is following.
        bool AllowsStartFlip(Quaternion rotation, Vector3 cameraInMap, float? confidence)
        {
            var (currentFloor, poseFloor, shiftM, turnDeg) = RepinDelta(rotation, cameraInMap);
            var sameFloor = _startPose is { } start && _dispatchedHintFloor == start.Floor
                && currentFloor == start.Floor && poseFloor == currentFloor;
            if (sameFloor && IndoorFloorRefinement.PassesPoseGate(confidence, shiftM, turnDeg, out _)
                && !RejectMultiSetFloorConflict(cameraInMap)) return turnDeg > StartFlipMinTurnDeg;
            Diag(IndoorArDiagnostics.RepinRejectedLine(confidence, shiftM, turnDeg, poseFloor));
            return false;
        }

        (int CurrentFloor, int PoseFloor, float ShiftM, float TurnDeg) RepinDelta(Quaternion rotation, Vector3 cameraInMap)
        {
            var before = CameraInMap();
            return (_session.PoseFloor(before.y, _floorHeights), _session.PoseFloor(cameraInMap.y, _floorHeights),
                Vector3.Distance(before, cameraInMap), Quaternion.Angle(_localizer.MapSpace.rotation, rotation));
        }

        // Poses the map from a sign validated on this device. Logs the status and solve time, never the pose.
        void ObserveSignPose(IndoorSignObservation observation)
        {
            var status = _signFirst.ObservePose(observation);
            if (status == IndoorSignPoseStatus.Ok)
            {
                _baseline?.NotePoseEstimate(_signFirst.LastSolveUs);
                LogBaseline();
            }
            if (Application.isEditor) return;
            if (_signPoseStatus != status)
                Debug.Log($"[IndoorAr] sign pose room={observation.RoomId} status={status} solveUs={_signFirst.LastSolveUs}");
            _signPoseStatus = status;
            // Development builds only: survey input for the calibration importer. Intrinsics and corner pixels of the
            // image, no position and no text.
            if (Debug.isDebugBuild && status is IndoorSignPoseStatus.NoCalibration or IndoorSignPoseStatus.Unvalidated
                    or IndoorSignPoseStatus.OtherDevice)
                Debug.Log(IndoorSignSurvey.CaptureLine(observation));
        }

        void NoteArReady()
        {
            _baseline?.NoteArReady(NowMs());
            LogBaseline();
        }

        void LogBaseline()
        {
            if (Application.isEditor || _baseline == null) return;
            var line = _baseline.LogLine();
            if (line == _baselineLog) return;
            _baselineLog = line;
            Debug.Log(line);
        }

        // Tells the host what the session knows, once per change. The pose rides along only once localized; never log it.
        void PostStatus()
        {
            if (_session == null || _delivered) return;
            var localized = _session.State == IndoorArState.Pinned
                || _session.State == IndoorArState.Arrived && !_session.ArrivedBySign;
            var tracking = ARSession.state == ARSessionState.SessionTracking;
            var fallback = _session.State is not (IndoorArState.Done or IndoorArState.Arrived)
                && _localizer.FallbackAvailable;
            var room = _session.SignRoom;
            var key = $"{_session.State}|{tracking}|{room?.Id}|{localized}|{fallback}";
            if (key == _statusSent) return;
            _statusSent = key;
            var map = _localizer.MapSpace;
            var source = !localized ? null
                : _signFirst != null && _signFirst.FromSigns ? "sign" : "multiset";
            IndoorArBridge.PostStatus(IndoorArContract.Status(_statusSessionId, ++_statusSeq, _localizer.MapCode,
                _session.State, tracking, room?.Id, room?.Floor ?? 0, localized, fallback, source,
                CameraInMap(), Quaternion.Inverse(map.rotation) * arCamera.transform.rotation));
        }

        long NowMs() => (long)(Time.realtimeSinceStartup * 1000f);

        void OnHudHere()
        {
            if (_session == null || _session.Request.stepFree && (_plan?.Route == null || _plan.WrongFloor)) return;
            _session.ImHere(CameraInMap());
        }
        void OnHudDone() => _session?.ConfirmArrival();
        void OnHudRetry() => _session?.RetryLocalization();
        // A failed attempt pair starts over in AR: release whatever the localizers still hold from it.
        void OnLocalizationRetry()
        {
            _sessionAttempts.Clear();
            _localizer.AbandonPending();
            _signFirst?.Restart();
            StopPressureSampling();
            StartPressureSampling();
        }

        void UpdateHud()
        {
            if (_hud == null || _delivered) return;
            if (_session.State == IndoorArState.Done
                && !LiveDoorHud.AuthFailed(_session)
                && !LiveDoorHud.StepFreeUnavailable(_session))
            {
                if (_pin != null) _pin.gameObject.SetActive(false);
                _path?.Hide();
                return;
            }
            var cameraInMap = CameraInMap();
            var route = Route(ref cameraInMap);
            if (_session.State is IndoorArState.Pinned or IndoorArState.Arrived) NoteFloor(cameraInMap.y);
            var pathVisible = _hud.AdvancePathVisibility(FrameDeltaS());
            var currentFloor = _session.State == IndoorArState.Pinned || _session.State == IndoorArState.Arrived
                ? _session.CurrentFloor(cameraInMap.y, _floorHeights) : 0;
            var grid = Grid(_plan.Floor);
            var frame = new IndoorGuidanceFrame(_session, cameraInMap, CameraForwardInMap(), _pinnedFor, currentFloor)
            {
                Leg = new IndoorGuidanceLeg(_plan, grid, cameraInMap),
                StoredStairExit = _plan.ManualStairExitConfirmed && _floorRefinement.Active
                    && ARSession.state == ARSessionState.SessionTracking ? _plan.StairsRoute.Exit : null,
                CameraFrozen = _frozenCamera.Frozen,
                PoseFloor = _session.PoseFloor(cameraInMap.y, _floorHeights),
                PathVisible = pathVisible,
                HasSignLocalizer = localizationMode == IndoorLocalizationMode.SignFirst,
                ElevatorExitPending = _elevatorExitPending && _session.State == IndoorArState.Localizing,
                ElevatorExitOffline = _session.ElevatorExitOffline,
                FindingWayAfterElevator = FindingWayAfterElevator,
                SignsCanPose = signLocalization && _signFirst?.SignsCanPose == true,
                ScanTooFast = SampleScanMotion(),
            };
            frame.ElevatorBarometerFloor = ElevatorBarometerFloor(frame.FloorTrend);
            frame.FloorBanner = _floorBanner.Update(frame.CurrentFloor, FrameDeltaS());
            var view = LiveDoorHud.Compose(frame);
            var otherConnector = OtherConnector;
            view.SwitchConnectorLabel = LiveDoorHud.SwitchConnectorLabel(otherConnector);
            var confirmationFloor = FloorConfirmationTarget(cameraInMap);
            view.ElevatorExitLabel = confirmationFloor > 0 ? LiveDoorHud.ElevatorExitLabel(confirmationFloor) : null;
            if (otherConnector is { } connector && Time.unscaledTime < _connectorFailureUntil)
                view.Detail = LiveDoorHud.ConnectorUnavailableDetail(connector);
            NoteRoute(view);
            UpdatePath(view, grid, cameraInMap);
            UpdatePin(view, route == null ? frame.CurrentFloor : _plan.Floor);
            if (view.State != IndoorHudState.Scanning)
            {
                _scanPoseReady = false;
                _slowHoldLeft = 0f;
            }
            if (view.State == IndoorHudState.Straight && !view.RouteBlocked && _baseline is { ArrowShownMs: null } baseline)
            {
                baseline.NoteArrowShown(NowMs());
                Diag(IndoorArDiagnostics.StartLine(baseline.ArrowShownMs.Value));
                LogBaseline();
            }
            _hud.Show(view, _path);
        }

        int ElevatorBarometerFloor(IndoorFloorTrend trend)
        {
            if (_plan.ElevatorLeg is not { AwaitingExit: true } elevator) return 0;
            var floor = _session.SettledBarometerFloor;
            // Slow pressure drift can mimic a settled storey change without a travel trend.
            _elevatorSawPressureTravel = floor != elevator.From
                && (_elevatorSawPressureTravel || trend != IndoorFloorTrend.None);
            return floor == elevator.From || _elevatorSawPressureTravel ? floor : 0;
        }

        IndoorRoutePlan CreateRoutePlan(IndoorConnectorPreference preference) =>
            new IndoorRoutePlan(_stairs, _grids, _floorHeights, _session.Request.floor, () => DirectoryJson, preference);

        IndoorConnectorPreference? OtherConnector
        {
            get
            {
                if (_session.State != IndoorArState.Pinned || _session.Request.stepFree || _frozenCamera.Frozen
                    || !_plan.WrongFloor || _plan.Floor <= 0) return null;
                if (_plan.ElevatorLeg is { AwaitingExit: true }) return IndoorConnectorPreference.Stairs;
                return _plan.StairsRoute.Points != null ? IndoorConnectorPreference.Elevator : null;
            }
        }

        void OnSwitchConnector()
        {
            if (OtherConnector is not { } preference) return;
            if (!_plan.TryReplan(_session, CameraInMap(), preference, out var candidate) || candidate.FloorChange == null)
            {
                _connectorFailureUntil = Time.unscaledTime + ConnectorFailureHoldS;
                return;
            }
            ResetRoutePlan(candidate);
            LogRoutePlan();
        }

        void ResetRoutePlan(IndoorRoutePlan replacement = null)
        {
            CancelElevatorExitRefinement();
            if (replacement == null) _plan.Reset();
            else _plan = replacement;
            _connectorFailureUntil = 0f;
            _elevatorExitPending = _elevatorTrackingLost = _automaticExitRequestOutstanding = false;
            _elevatorSawPressureTravel = false;
        }

        Vector3[] Route(ref Vector3 cameraInMap)
        {
            var planned = _plan.StartFloor > 0;
            var tracking = ARSession.state == ARSessionState.SessionTracking;
            _plan.Update(_session, cameraInMap, tracking, _hud.ConnectorPicked);
            if (_plan.StairLandingDiagnostic is { } landingDiagnostic) Diag(landingDiagnostic);
            if (_plan.StairExitReady)
            {
                SnapFloorExit(_plan.StairLandingFloor, automatic: true);
                cameraInMap = CameraInMap();
                _plan.Update(_session, cameraInMap, tracking, _hud.ConnectorPicked);
            }
            var trackedFloor = _session.State == IndoorArState.Pinned && tracking
                ? _session.PoseFloor(cameraInMap.y, _floorHeights) : 0;
            _floorArrival.Observe(_plan.StartFloor, trackedFloor, _plan.IsArrivalHallway(trackedFloor),
                arCamera.transform.position, RouteClock());
            var replacement = _plan.ReplanAfterDrift(_session, cameraInMap,
                trackedFloor > 0 && trackedFloor == _plan.Floor && !_frozenCamera.Frozen && !FindingWayAfterElevator, RouteClock());
            if (replacement != _plan)
            {
                ResetRoutePlan(replacement);
                LogRouteStairwell("drift-replan");
            }
            if (!planned && _plan.StartFloor > 0) LogRoutePlan();
            return _plan.Route;
        }

        void LogRoutePlan()
        {
            var connector = _plan.ElevatorLeg != null ? IndoorRoutePlan.Elevator
                : _plan.StairsRoute.Points != null ? IndoorRoutePlan.Stairs : "door";
            Diag(IndoorArDiagnostics.RoutePlannedLine(_plan.StartFloor, _session.Request.floor, connector));
            LogRouteStairwell("plan");
        }

        void LogRouteStairwell(string reason)
        {
            if (_plan.StairsRoute.Points != null)
                Diag(IndoorArDiagnostics.RouteStairwellLine(_plan.StairsRoute.Stairwell, reason));
        }

        string DirectoryJson => _iosOcr != null ? _iosOcr.DirectoryJson : _mlKitOcr != null ? _mlKitOcr.DirectoryJson : null;

        bool SampleScanMotion()
        {
            var pose = arCamera.transform;
            var tooFast = _scanPoseReady && GuidanceCue.ScanTooFast(
                Vector3.Distance(_scanPos, pose.position),
                Quaternion.Angle(_scanRot, pose.rotation),
                FrameDeltaS());
            _scanPos = pose.position;
            _scanRot = pose.rotation;
            _scanPoseReady = true;
            _slowHoldLeft = GuidanceCue.HoldSlowScan(_slowHoldLeft, tooFast, FrameDeltaS());
            return _slowHoldLeft > 0f;
        }

        // The floor path follows the same clear route the arrow would aim along; with none, nothing is drawn.
        void UpdatePath(IndoorHudView view, IndoorWalkGrid grid, Vector3 cameraInMap)
        {
            if (!view.FollowingRoute || view.RouteBlocked || view.State != IndoorHudState.Straight)
            {
                _path?.Hide();
                return;
            }
            _path ??= new IndoorRoutePath(_localizer.MapSpace);
            // Store this frame's stairs first: the hallway's hand-off bend reads them, then the stair strip follows it.
            _path.StoreStairs(view.FloorChange == IndoorRoutePlan.Stairs ? _plan.StairsRoute.Points : null);
            if (view.RouteProgress.OnStairs) _path.HideHallway();
            else _path.PlaceHallway(cameraInMap, view.RouteProgress, grid);
            _path.BuildStairs();
        }

        /// <summary>Stairs are a development landmark only; release users still see the elevator and the room pin.</summary>
        public static bool ConnectorPinVisible(string floorChange, bool debugBuild) =>
            floorChange != IndoorRoutePlan.Stairs || debugBuild;

        void UpdatePin(IndoorHudView view, int currentFloor)
        {
            var request = _session.Request;
            var door = request.position;
            var showing = (_session.State == IndoorArState.Pinned || _session.State == IndoorArState.Arrived && !_session.ArrivedBySign)
                && !request.LocalizeOnly && door != null && (currentFloor > 0 || _plan.StairProgress.OnStairs) && _plan.DestinationGrid != null
                && !_frozenCamera.Frozen // a camera that no longer follows the phone would draw the pin in the wrong place
                && !FindingWayAfterElevator; // so would an unknown heading
            var connector = showing && (_plan.FloorChange != null || _session.IsWrongFloor(currentFloor));
            if (connector && !ConnectorPinVisible(_plan.FloorChange, Debug.isDebugBuild)) showing = false;
            if ((connector || _plan.ElevatorLeg is { AwaitingExit: true }) && view.FloorChange == null) showing = false;
            WatchMapSpace(showing);
            if (!showing)
            {
                if (_pin != null) _pin.gameObject.SetActive(false);
                return;
            }

            var mapPoint = connector ? _plan.ConnectorPosition : new Vector3(door.x, door.y, door.z);
            var at = _localizer.MapSpace.TransformPoint(mapPoint);
            if (_pin == null || _pinFloor != currentFloor || _pinMapPoint != mapPoint)
            {
                _pin ??= CreatePin(null, out _pinAmberMaterial, out _pinCoreMaterial);
                _pinMotion = _pin.GetComponent<IndoorPinMotion>();
                _pin.position = _pinTarget = at;
                _pinVelocity = Vector3.zero;
                _pinFloor = currentFloor;
                _pinMapPoint = mapPoint;
            }
            _pin.position = IndoorHud.EasePin(_pin.position, at, ref _pinTarget, ref _pinVelocity, FrameDeltaS());
            _pinMotion ??= _pin.GetComponent<IndoorPinMotion>();
            if (_pinMotion != null) _pinMotion.Apply(Time.unscaledTime);
            view.WorldPin = _pin;
            view.LabelAnchor = PinLabelAnchor(_pin);
        }

        void Diag(string line)
        {
            if (DiagnosticSink != null) DiagnosticSink(line);
            else if (!Application.isEditor) Debug.Log(line);
        }

        void OnCameraFrame(ARCameraFrameEventArgs args) => _frameCount++;

        // DX2: the camera transform did not change while frames kept arriving and the session tracked.
        void NoteFrozenCamera(bool tracking)
        {
            if (arCamera == null) return;
            var pose = arCamera.transform;
            if (_frozenCamera.Observe(FrameDeltaS(), pose.position, pose.rotation, _frameCount, tracking))
                Diag(IndoorArDiagnostics.CameraFrozenLine(_frozenCamera.Frozen, _frozenCamera.StillMs, _frameCount));
        }

        // DX3: a change of the floor the session reads while pinned, with the eye height bucket and no position.
        void NoteFloor(float cameraY)
        {
            var floor = _session.CurrentFloor(cameraY, _floorHeights);
            if (!_floorTransitions.Observe(floor, out var from)) return;
            var fusion = _session.Fusion;
            var now = _session.PressureClock();
            string source;
            if (floor == 0) source = "unknown";
            else if (fusion.SignValid(now))
                source = fusion.LandingFix ? "landing" : fusion.UserFloor ? "user" : "sign";
            else source = fusion.SettledBarometerFloor(now) == floor ? "barometer" : "pose";
            Diag(IndoorArDiagnostics.FloorChangeLine(from, floor,
                IndoorArDiagnostics.EyeHeightBucket(cameraY, floor, _floorHeights), source));
        }

        // DX4: how long tracking stayed Limited after a pin, and whether the session went back to localizing.
        void NoteLimitedTracking(bool tracking, bool wasPinned)
        {
            var phase = _limited.Observe(tracking, wasPinned, _session.State == IndoorArState.Localizing, Time.realtimeSinceStartup);
            if (phase == LimitedEpisodePhase.Begin)
            {
                _limitedReason = ARSession.notTrackingReason.ToString();
                Diag(IndoorArDiagnostics.TrackingLimitedBeginLine(_limitedReason));
            }
            else if (phase == LimitedEpisodePhase.End)
                LogLimitedEnd(LimitedEpisodeEnd.TrackingRestored);
        }

        void LogLimitedEnd(LimitedEpisodeEnd end) =>
            Diag(IndoorArDiagnostics.TrackingLimitedEndLine(_limited.DurationMs, _limited.Relocalized, _limitedReason, end));

        void EndLimitedEpisode(LimitedEpisodeEnd end)
        {
            if (!_limited.Active) return;
            _limited.End(Time.realtimeSinceStartup);
            LogLimitedEnd(end);
            _limited.Reset();
        }

        // DX5: waypoint index changes per second, and route-blocked transitions with the cause.
        void NoteRoute(IndoorHudView view)
        {
            if (_routeBlock.Observe(view.RouteBlocked, view.RouteBlockedCause))
                Diag(IndoorArDiagnostics.RouteBlockedLine(view.RouteBlocked, view.RouteBlockedCause));
            if (_churn.Observe(view.RouteWaypointIndex, FrameDeltaS(), out var changesPerS))
                Diag(IndoorArDiagnostics.WaypointChurnLine(changesPerS));
        }

        // DX6: how far MapSpace moved between the last pinned frame and the pose a re-localization just applied.
        void NoteRepin()
        {
            if (!_pinnedMapSeen) return;
            var map = _localizer.MapSpace;
            MapShifted(_lastPinnedMapPosition, _lastPinnedMapRotation, map.position, map.rotation, out var meters, out var degrees);
            Diag(IndoorArDiagnostics.RepinJumpLine(meters, degrees));
        }

        public const float MapShiftMeters = 0.02f;
        public const float MapShiftDegrees = 0.5f;

        /// <summary>Thresholds for logging changes to the MapSpace alignment.</summary>
        public static bool MapShifted(Vector3 was, Quaternion wasRotation, Vector3 now, Quaternion nowRotation,
            out float meters, out float degrees)
        {
            meters = Vector3.Distance(was, now);
            degrees = Quaternion.Angle(wasRotation, nowRotation);
            return meters > MapShiftMeters || degrees > MapShiftDegrees;
        }

        Vector3 _mapPosition;
        Quaternion _mapRotation;
        bool _mapWatched;

        // Logs the size of any MapSpace move while the pin is shown, never where MapSpace is.
        void WatchMapSpace(bool pinned)
        {
            if (!pinned) { _mapWatched = false; return; }
            var map = _localizer.MapSpace;
            if (_mapWatched && MapShifted(_mapPosition, _mapRotation, map.position, map.rotation, out var meters, out var degrees)
                && !Application.isEditor)
                Debug.Log($"[IndoorAr] map space moved after pin shiftM={meters:0.00} turnDeg={degrees:0.0}");
            _mapPosition = map.position;
            _mapRotation = map.rotation;
            _mapWatched = true;
        }

        int FloorConfirmationTarget(Vector3 cameraInMap) => _session.State is IndoorArState.Pinned or IndoorArState.Localizing
            ? _plan.ElevatorLeg is { AwaitingExit: true } elevator ? elevator.To : _plan.PendingStairLandingFloor(cameraInMap)
            : 0;

        void TryAutoSnapElevatorExit()
        {
            if (_plan?.ElevatorLeg is not { AwaitingExit: true } elevator || _elevatorTrackingLost
                || !(_session.State == IndoorArState.Pinned || _elevatorExitPending && _session.State == IndoorArState.Localizing))
                return;

            var camera = CameraInMap();
            if (_session.PoseFloor(camera.y, _floorHeights) != elevator.To
                || _session.ConnectorPressureConflictsWith(elevator.To)) return;

            var exit = elevator.ExitMarker;
            var offset = new Vector2(camera.x - exit.x, camera.z - exit.z);
            // The exit lobby is on the walk grid. A pose in the car can be nearby without being on it.
            if (offset.sqrMagnitude > ElevatorExitSnapRadiusM * ElevatorExitSnapRadiusM
                || !Grid(elevator.To).LineIsClear(camera, exit)) return;

            SnapFloorExit(elevator.To, automatic: true);
        }

        // "I'm on Floor X": show the exit route while a fresh pose refines it.
        void OnHudFloorConfirmation()
        {
            var targetFloor = FloorConfirmationTarget(CameraInMap());
            if (targetFloor == 0) return;
            SnapFloorExit(targetFloor, automatic: false);
            UpdateHud();
            TickFloorRefinement(ARSession.state == ARSessionState.SessionTracking);
        }

        void SnapFloorExit(int targetFloor, bool automatic)
        {
            CancelStartHeadingCheck();
            _signRecoveryPending = false;
            var elevator = _plan.ElevatorLeg;
            var stairs = elevator == null;
            var exit = elevator?.ExitMarker ?? _plan.StairsRoute.Points[^1];
            if (stairs) _plan.ConfirmStairLanding(manual: !automatic);
            else
            {
                if (!automatic)
                {
                    var barometer = _session.SettledBarometerFloor;
                    if (barometer > 0 && barometer != targetFloor)
                        Debug.Log($"[IndoorAr] elevator exit tap floor={targetFloor} barometer={barometer}");
                }
                elevator.ConfirmExit();
            }
            if (_session.State == IndoorArState.Localizing || _floorRefinement.Active)
            {
                // A request already in flight may carry a different hint.
                _localizer.DropQueuedFallback();
                ClearElevatorExitRefinement();
            }
            _elevatorExitPending = false;
            var now = RouteClock();
            if (!automatic || !stairs) _session.OnFloorConfirmation(targetFloor, automatic ? exit : null);
            _conflictingPlate = default;
            _pinnedFor = Mathf.Max(_pinnedFor, LiveDoorHud.LocationFoundHoldS);
            // A pose on a flight cannot give an eye height relative to a floor.
            var cameraInMap = CameraInMap();
            var poseFloor = _session.PoseFloor(cameraInMap.y, _floorHeights);
            var eye = !stairs && poseFloor > 0 && Grid(poseFloor) is { } from
                ? cameraInMap.y - from.FloorY : IndoorRouteProgress.EyeHeightM;
            var map = _localizer.MapSpace;
            var wasPosition = map.position;
            var wasRotation = map.rotation;
            var floorY = Grid(targetFloor).FloorY;
            var exitY = stairs ? exit.y : floorY;
            map.position += arCamera.transform.position - map.TransformPoint(new Vector3(exit.x, exitY + eye, exit.z));
            _floorRefinement.Begin(targetFloor, floorY, exit, stairs, map.worldToLocalMatrix, map.rotation, now);
            Diag(IndoorArDiagnostics.FloorTapLine(stairs ? IndoorRoutePlan.Stairs : IndoorRoutePlan.Elevator,
                Vector3.Distance(wasPosition, map.position), Quaternion.Angle(wasRotation, map.rotation), automatic));
            _acceptedPoseFloor = targetFloor;
        }

        Vector3 CameraInMap() => _localizer.MapSpace.InverseTransformPoint(arCamera.transform.position);

        Vector3 CameraForwardInMap() => _localizer.MapSpace.InverseTransformDirection(arCamera.transform.forward);

        /// <summary>World point just above the pin head, where the HUD floats the room label.</summary>
        public static Vector3 PinLabelAnchor(Transform pin) => pin.TransformPoint(0f, .45f, 0f);

        // Static so the editor HUD preview shows the same pin. The caller owns both materials.
        public static Transform CreatePin(Transform parent, out Material amber, out Material coreMaterial)
        {
            var root = new GameObject("Destination pin").transform;
            root.SetParent(parent, false);
            amber = new Material(Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard"));
            amber.color = new Color32(245, 166, 35, 255);
            coreMaterial = new Material(amber) { color = Color.white };
            var head = new GameObject("Amber pin");
            head.transform.SetParent(root, false);
            head.AddComponent<MeshFilter>().sharedMesh = TeardropMesh();
            head.AddComponent<MeshRenderer>().sharedMaterial = amber;
            var core = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            core.name = "White core";
            core.transform.SetParent(root, false);
            core.transform.localPosition = new Vector3(0, .25f, -.12f);
            core.transform.localScale = Vector3.one * .09f;
            core.GetComponent<Renderer>().sharedMaterial = coreMaterial;
            DestroyOwned(core.GetComponent<Collider>());
            root.gameObject.AddComponent<IndoorPinMotion>().Bind();
            return root;
        }

        // A rounded head that tapers to a point: a teardrop map-pin, revolved around Y.
        static Mesh TeardropMesh()
        {
            var profile = new[]
            {
                new Vector2(.001f, 0f), new Vector2(.02f, .035f), new Vector2(.06f, .065f),
                new Vector2(.1f, .09f), new Vector2(.15f, .115f), new Vector2(.2f, .13f),
                new Vector2(.25f, .135f), new Vector2(.29f, .13f), new Vector2(.33f, .11f),
                new Vector2(.365f, .07f), new Vector2(.38f, .001f)
            };
            const int segments = 24;
            var vertices = new Vector3[profile.Length * segments];
            for (var ring = 0; ring < profile.Length; ring++)
                for (var segment = 0; segment < segments; segment++)
                {
                    var angle = segment * Tau / segments;
                    vertices[ring * segments + segment] = new Vector3(
                        Mathf.Cos(angle) * profile[ring].y, profile[ring].x, Mathf.Sin(angle) * profile[ring].y);
                }
            var triangles = new int[(profile.Length - 1) * segments * 6];
            var index = 0;
            for (var ring = 0; ring < profile.Length - 1; ring++)
                for (var segment = 0; segment < segments; segment++)
                {
                    var next = (segment + 1) % segments;
                    var a = ring * segments + segment;
                    var b = ring * segments + next;
                    var c = (ring + 1) * segments + segment;
                    var d = (ring + 1) * segments + next;
                    triangles[index++] = a; triangles[index++] = c; triangles[index++] = b;
                    triangles[index++] = b; triangles[index++] = c; triangles[index++] = d;
                }
            var mesh = new Mesh { name = "Teardrop pin" };
            mesh.vertices = vertices;
            mesh.triangles = triangles;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        const float Tau = Mathf.PI * 2f;

        void OnDestroy()
        {
            EndLimitedEpisode(LimitedEpisodeEnd.Destroyed);
            if (_mlKitOcr != null) _mlKitOcr.Result -= OnSignRead;
            if (_iosOcr != null) _iosOcr.Result -= OnSignRead;
            if (_cameraFrames != null) _cameraFrames.frameReceived -= OnCameraFrame;
            ReleaseSession();
        }

        void ReleaseSession()
        {
            _session?.StopPressureSampling();
            if (_session != null) StopMultiSetFallback();
            Unhook();
            if (_hud != null)
            {
                DestroyOwned(_hud.gameObject);
                _hud = null;
            }
            if (_pin != null)
            {
                DestroyOwned(_pin.gameObject);
                _pin = null;
                _pinMotion = null;
            }
            _path?.Dispose();
            _path = null;
            DestroyOwned(_pinAmberMaterial);
            DestroyOwned(_pinCoreMaterial);
            _pinAmberMaterial = null;
            _pinCoreMaterial = null;
            _session = null;
            _baseline = null;
            _baselineLog = null;
        }

        void Unhook()
        {
            if (_hud != null)
            {
                _hud.ExitRequested -= OnHudExit;
                _hud.HereRequested -= OnHudHere;
                _hud.SwitchConnectorRequested -= OnSwitchConnector;
                _hud.ElevatorExitRequested -= OnHudFloorConfirmation;
                _hud.DoneRequested -= OnHudDone;
                _hud.RetryRequested -= OnHudRetry;
            }
            if (_session == null || _localizer == null) return;
            _localizer.CandidateLocalized -= OnMultiSetCandidateLocalized;
            _session.LocalizeRequested -= RequestLocalization;
            _session.FallbackStopped -= StopMultiSetFallback;
            _session.PressureSamplingStopped -= StopPressureSampling;
            _session.Retrying -= OnLocalizationRetry;
            _localizer.Authenticated -= _session.OnAuthenticated;
            _localizer.AuthFailed -= _session.OnAuthFailed;
            _localizer.AttemptStarted -= OnAttemptStarted;
            _localizer.Localized -= OnLocalizedObserved;
            _localizer.NotLocalized -= OnNotLocalized;
        }

        static void DestroyOwned(UnityEngine.Object obj)
        {
            if (Application.isPlaying) Destroy(obj);
            else DestroyImmediate(obj);
        }

        IEnumerator ArmEntry(string json)
        {
            var init = ArSessionLifecycle.InitializeOnEntry(true);
            while (init.MoveNext()) yield return init.Current;
            _armingEntry = false;
            BeginSession(json);
        }

        void Deliver(string resultJson)
        {
            if (_delivered) return;
            EndLimitedEpisode(LimitedEpisodeEnd.SessionEnded);
            _delivered = true;
            _path?.Hide();
            _requestJson = null;
            StopMultiSetFallback();
            if (Application.isPlaying) StopAllCoroutines();
            ArSessionLifecycle.StopSessionsAndTearDown(keepLoader: true);
            IndoorArBridge.Deliver(resultJson);
        }

        void StopMultiSetFallback()
        {
            ClearElevatorExitRefinement();
            _localizer?.StopFallback();
        }

        // Android's back button arrives as Escape.
        public static bool BackPressed()
        {
#if ENABLE_INPUT_SYSTEM
            return Keyboard.current != null && Keyboard.current.escapeKey.wasPressedThisFrame;
#else
            return Input.GetKeyDown(KeyCode.Escape);
#endif
        }
    }
}
