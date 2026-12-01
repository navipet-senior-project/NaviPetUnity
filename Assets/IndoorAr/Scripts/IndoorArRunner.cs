using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.SceneManagement;
using UnityEngine.XR.ARFoundation;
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
        // The shipped scene gets its pose from MultiSet. SignFirst remains available for calibration.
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
        Vector3 _connectorPosition;
        IndoorHud _hud;
        IndoorRoutePath _path;
        float _pinnedFor;
        float _failureLeft = -1f;
        bool _failureRelease;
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
        double _requestObservedAt;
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
        IndoorSignTracker _signs;
        SignFirstLocalizer _signFirst;
        readonly HashSet<int> _sessionAttempts = new HashSet<int>();
        const float RerouteM = .5f;
        IndoorWalkGrid _walkGrid;
        IndoorStairsLeg _stairs;
        IndoorStairsLeg.Route _stairsRoute;
        int _stairWaypoint = -1;
        Vector3[] _route;
        Vector3[] _cachedHallway;
        int _routeStartFloor;
        Vector3 _routeFrom;
        bool _routeTried;
        // The hallway leg runs on the current floor, including when it leads to stairs or an elevator.
        int _routeFloor;
        bool _routeWrongFloor;
        string _floorChange;
        bool _floorUnknown;
        IndoorElevatorLeg _elevator;
        int _elevatorHintFloor;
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
        internal Func<double> RequestClock { get; set; } = IndoorArBridge.RequestClock;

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
            if (localizerBehaviour is MultiSetLocalizer multiSet)
            {
                multiSet.CandidatePoseValidator = IsCandidateMultiSetPoseAllowed;
                multiSet.HintProvider = FloorHint;
            }
            if (localizationMode == IndoorLocalizationMode.SignFirst)
            {
                _signCalibration ??= IndoorSignCalibration.Parse(Resources.Load<TextAsset>("IndoorSignCalibration")?.text);
                _localizer = _signFirst = new SignFirstLocalizer(_localizer, _signCalibration, signLocalization)
                    { CandidatePoseValidator = IsCandidateSignPoseAllowed };
            }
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
            var observedAt = RequestClock();
            if (ArSessionLifecycle.StartNeedsLoader(Application.isEditor, ArSessionLifecycle.LoaderActive,
                IndoorArRouterHold.Holds(json)))
            {
                // A scene reloaded after the last exit finds the loader torn down; nothing else would start it.
                _armingEntry = true;
                var init = ArSessionLifecycle.InitializeOnEntry(true);
                while (init.MoveNext()) yield return init.Current;
                _armingEntry = false;
                ArSessionLifecycle.RestartArComponents();
                var latest = IndoorArBridge.ReadRequestJson();
                if (latest != json)
                {
                    json = latest;
                    observedAt = RequestClock();
                }
            }
            // A scene reloaded while a restarted loader still runs has a fresh pose driver with the same fault.
            ArSessionLifecycle.DriveCameraFromXrInput();
            BeginSession(json, observedAt);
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
        void BeginSession(string json, double observedAt)
        {
            var restart = _started;
            _started = true;
            _sessionStarted = Time.realtimeSinceStartup;
            _requestObservedAt = observedAt;
            _stateLogged = false;
            EndLimitedEpisode(LimitedEpisodeEnd.SessionReplaced);
            ReleaseSession();
            _requestJson = json;
            _delivered = false;
            _pinnedFor = 0f;
            _failureLeft = -1f;
            _failureRelease = false;
            _floorBanner = new IndoorFloorBanner();
            _scanPoseReady = false;
            _slowHoldLeft = 0f;
            _signs = new IndoorSignTracker();
            _signPoseStatus = null;
            _frozenCamera.Reset();
            _floorTransitions.Reset();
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
            if (restart && localizerBehaviour is MultiSetLocalizer multiSet) multiSet.AbandonPending();
            if (!IndoorArContract.TryParseRequest(json, out var request))
            {
                Deliver(IndoorArContract.Error(IndoorArContract.BadRequest, 0, 0));
                return;
            }
            if (request.OutdoorOnly)
            {
                // The outdoor scene reads the same request and answers it. Exports without that scene say so.
                if (Application.CanStreamedLevelBeLoaded(IndoorArContract.OutdoorScene))
                    SceneManager.LoadScene(IndoorArContract.OutdoorScene);
                else
                    Deliver(IndoorArContract.Unavailable(0, 0));
                return;
            }
            if (!Application.isEditor && ArSessionLifecycle.LoaderActive) ArXrInputProbe.Probe();
            var signWaitS = signLocalization && (_mlKitOcr != null || _iosOcr != null) ? IndoorFloorFusion.FirstFixWaitS : 0f;
            _session = new IndoorArSession(request, _localizer.MapCode, signWaitS);
            if (_session.State == IndoorArState.Done) return; // MAP_MISMATCH, delivered in Update
            _session.PressureSamplingStopped += StopPressureSampling;
            _session.Retrying += OnLocalizationRetry;
            if (_session.PressureSamplingAllowed) StartPressureSampling();
            _stairs = new IndoorStairsLeg(Resources.Load<TextAsset>("IndoorStairs")?.text);
            _grids = IndoorWalkGrid.LoadFloors(Resources.Load<TextAsset>("IndoorWalkGrid")?.text);
            _floorHeights = _grids.Select(entry => (entry.Key, entry.Value.FloorY)).ToArray();
            _walkGrid = int.TryParse(request.floor, out var floor) ? Grid(floor) : null;
            ResetRoutePlan();
            _baseline = new IndoorArBaseline();
            _baselineLog = null;
            _baseline.NoteSessionOpened(NowMs());
            AttachHud();
            _session.LocalizeRequested += RequestLocalization;
            _session.FallbackStopped += StopMultiSetFallback;
            if (localizerBehaviour is MultiSetLocalizer candidateLocalizer)
                candidateLocalizer.CandidateLocalized += OnMultiSetCandidateLocalized;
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
                    var observedAt = RequestClock();
                    if (Application.isEditor || !ArSessionLifecycle.ShouldInitialize(ArSessionLifecycle.LoaderActive))
                        BeginSession(json, observedAt);
                    else
                    {
                        _armingEntry = true;
                        StartCoroutine(ArmEntry(json, observedAt));
                    }
                }
            }
            UpdateSignOcr();
            if (_session == null || _delivered) return;
            if (_session.PressureSamplingAllowed && ReadPressure(out var hpa, out var capturedAtS))
                _session.OnPressure(hpa, capturedAtS);
            if (BackPressed()) OnHudExit();
            if (_session.State != IndoorArState.Init) NoteArReady();
            if (_localizeWhenTracking && _session.State == IndoorArState.Localizing
                && ARSession.state == ARSessionState.SessionTracking) RequestLocalization();
            var tracking = ARSession.state == ARSessionState.SessionTracking;
            var pinnedBeforeLoss = _session.State == IndoorArState.Pinned;
            if (pinnedBeforeLoss && !tracking)
            {
                _session.OnTrackingLost();
                _baseline?.NoteTrackingLost();
                LogBaseline();
            }
            if (tracking && _session.State == IndoorArState.Pinned && NeedsElevatorExitFix())
                _session.OnElevatorArrival();
            NoteLimitedTracking(tracking, pinnedBeforeLoss);
            NoteFrozenCamera(tracking);
            if (_session.State == IndoorArState.Pinned)
            {
                _pinnedFor += Time.unscaledDeltaTime;
                var cameraY = CameraInMap().y;
                // Keep the departure pressure anchor while the tracked pose passes other storeys.
                if (_elevator is not { AwaitingExit: true } elevator
                    || _session.PoseFloor(cameraY, _floorHeights) == elevator.From)
                    _session.OnTrackedPose(cameraY, _floorHeights);
                NoteFloor(cameraY);
                _lastPinnedMapPosition = _localizer.MapSpace.position;
                _lastPinnedMapRotation = _localizer.MapSpace.rotation;
                _pinnedMapSeen = true;
            }
            else _pinnedFor = 0f;
            _session.Tick(Time.unscaledDeltaTime);
            _signFirst?.Tick(Time.unscaledDeltaTime);
            if (!_stateLogged || _loggedState != _session.State)
            {
                _loggedState = _session.State;
                _stateLogged = true;
                if (!Application.isEditor)
                    Debug.Log($"[IndoorAr] state={_loggedState} elapsedMs={(long)((Time.realtimeSinceStartup - _sessionStarted) * 1000)} attempts={_session.Queries} multisetFallback={MultiSetFallbackStatus()}");
            }
            // shortcut: hold the failure card 4s on device so it can be read before the activity closes.
            if ((LiveDoorHud.AuthFailed(_session) || LiveDoorHud.StepFreeUnavailable(_session)) && _failureLeft < 0f)
                _failureLeft = Application.isEditor ? 0f : 4f;
            var holdingFailure = _failureLeft > 0f && !_failureRelease;
            if (holdingFailure) _failureLeft -= Time.unscaledDeltaTime;
            UpdateHud();
            PostStatus();
            var keepFailure = _failureLeft > 0f && !_failureRelease;
            if (_session.State == IndoorArState.Done && !keepFailure) Deliver(_session.ResultJson);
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
            _hud.DoneRequested += OnHudDone;
            if (EventSystem.current == null)
            {
                var events = new GameObject("HUD EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
                events.transform.SetParent(transform, false);
            }
        }

        void OnHudExit()
        {
            _failureRelease = true;
            _session?.Cancel();
            DropQueuedMultiSetFallback();
        }

        void RequestLocalization()
        {
            // On device MultiSet never answered a frame sent before ARKit tracked, and that query holds the process lock.
            // The session timeouts keep running while this waits, so a session that never tracks still fails on schedule.
            _localizeWhenTracking = ARSession.state != ARSessionState.SessionTracking;
            if (_localizeWhenTracking) return;
            _baseline?.NoteAttemptStarted(NowMs());
            if (!Application.isEditor)
                Debug.Log($"[IndoorAr] localization attempt={_session.Queries + 1} elapsedMs={(long)((Time.realtimeSinceStartup - _sessionStarted) * 1000)}");
            var elevatorExit = NeedsElevatorExitFix();
            if (localizerBehaviour is not MultiSetLocalizer)
                _elevatorHintFloor = elevatorExit ? _elevator.To : 0;
            if (elevatorExit && _signFirst != null) _signFirst.LocalizeElevatorExit();
            else _localizer.Localize();
            LogBaseline();
        }

        void OnAttemptStarted(int attemptId)
        {
            _sessionAttempts.Add(attemptId);
            _session?.OnAttemptStarted();
        }

        void OnNotLocalized(int attemptId)
        {
            if (_sessionAttempts.Remove(attemptId)) _session?.OnNotLocalized();
        }

        void OnLocalizedObserved(float? confidence)
        {
            if (localizerBehaviour is not MultiSetLocalizer || (_signFirst != null && _signFirst.FromSigns))
                LogLocalizationResult(CameraInMap().y, _signFirst != null && _signFirst.FromSigns ? "unavailable" : _localizer.LastMapHash, confidence);
            if (RejectMultiSetFloorConflict(CameraInMap())) return;
            var wasPinned = _session.WasPinned;
            var wasLocalizing = _session.State == IndoorArState.Localizing;
            _session.OnLocalized(confidence);
            if (wasPinned && wasLocalizing && _session.State == IndoorArState.Pinned)
            {
                if (_signFirst?.FromSigns != true)
                    _elevator?.ConfirmExit(_elevatorHintFloor, _session.PoseFloor(CameraInMap().y, _floorHeights));
                if (_routeStartFloor > 0) _pinnedFor = LiveDoorHud.LocationFoundHoldS;
                NoteRepin();
            }
            if (!wasPinned && _session.WasPinned)
                _baseline?.NotePoseAccepted(NowMs(), _signFirst != null && _signFirst.FromSigns);
            LogBaseline();
        }

        void OnMultiSetCandidateLocalized(Transform candidate, string mapHash, float? confidence)
        {
            if (_session != null && arCamera != null)
                LogLocalizationResult(candidate.InverseTransformPoint(arCamera.transform.position).y, mapHash, confidence);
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
            IndoorSignFloor.TryFrameFloor(text, out var floor, out var label);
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
            if (!_signs.ObserveFloor(floor, now)) return;
            // A directory room confirmed in this frame is preferred: it also names the room and its position.
            var roomInView = match?.Status == IndoorRoomMatchStatus.Matched && _signs.InView(now)
                && match.Landmark.Id == _signs.Confirmed.Id;
            if (floorBefore != floor && !Application.isEditor)
                Debug.Log($"[IndoorAr] sign floor confirmed floor={floor} room={(roomInView ? _signs.Confirmed.Id : "none")}");
            if (roomInView) _session.OnSignConfirmed(_signs.Confirmed);
            else _session.OnSignFloor(floor);
            if (_session.State == IndoorArState.Arrived)
            {
                UpdateSignOcr();
                UpdateHud();
                return;
            }
            if (_session.State == IndoorArState.Pinned)
            {
                var cameraInMap = CameraInMap();
                var climbing = ARSession.state == ARSessionState.SessionTracking
                    && IndoorStairsLeg.TryNextWaypoint(_stairsRoute.Points, cameraInMap, out _);
                if (!climbing && RejectMultiSetFloorConflict(cameraInMap))
                {
                    // A corrected starting floor needs a new plan. The anticipated elevator exit reuses its saved leg.
                    if (!NeedsElevatorExitFix()) ResetRoutePlan();
                    _session.OnTrackingLost();
                }
            }
            _session.OnSignInView();
            if (roomInView && _signFirst != null && observation != null && observation.RoomId == _signs.Confirmed.Id)
                ObserveSignPose(observation);
        }

        bool RejectMultiSetFloorConflict(Vector3 cameraInMap)
        {
            var fromMultiSet = localizationMode == IndoorLocalizationMode.MultiSet
                || _signFirst != null && !_signFirst.FromSigns;
            if (!fromMultiSet) return false;
            if (!_session.PoseConflictsWithSign(cameraInMap.y, _floorHeights)) return false;
            var poseFloor = _session.PoseFloor(cameraInMap.y, _floorHeights);
            if (poseFloor > 0 && _session.TrustedStartFloor > 0)
            {
                _session.NoteStartFloorConflict();
                if (!_session.PoseConflictsWithSign(cameraInMap.y, _floorHeights)) return false;
            }
            var pose = poseFloor == -1 ? "unsupported" : poseFloor == 0 ? "unknown" : poseFloor.ToString();
            Debug.Log($"[IndoorAr] floor conflict sign={(_session.FloorSign == null ? "none" : _session.FloorSign.Floor.ToString())} pose={pose}");
            if (_session.State == IndoorArState.Localizing) _session.OnNotLocalized();
            return true;
        }

        // A sign pose may pose the map only while the session wants or holds a pose, and only on the sign's floor.
        bool IsCandidateSignPoseAllowed(Vector3 cameraInMap)
        {
            if (_session == null || _session.State is not (IndoorArState.Localizing or IndoorArState.Pinned)) return false;
            return !NeedsElevatorExitFix() && !_session.PoseConflictsWithSign(cameraInMap.y, _floorHeights);
        }

        bool NeedsElevatorExitFix() => _elevator is { AwaitingExit: true } elevator
            && _session.Fusion.TryHint(_session.PressureClock(), out var floor, out _) && floor == elevator.To;

        // Every MultiSet request (first and relocalizations) asks the session; host evidence age is optional.
        MultiSetHint? FloorHint()
        {
            if (_session == null) return null;
            double? sinceLaunch = null;
            if (_session.Request.RequestSentAtBootS is double sentAt && sentAt <= _requestObservedAt)
            {
                var now = RequestClock();
                if (double.IsFinite(now) && now >= _requestObservedAt) sinceLaunch = now - sentAt;
            }
            var floor = _session.HintFloor(sinceLaunch, out var position);
            var grid = floor is >= IndoorFloorFusion.MinFloor and <= IndoorFloorFusion.MaxFloor ? Grid(floor) : null;
            _elevatorHintFloor = grid == null ? 0 : floor;
            return grid == null ? null : new MultiSetHint(grid.FloorY, position);
        }

        IndoorWalkGrid Grid(int floor) => _grids.GetValueOrDefault(floor);

        bool IsCandidateMultiSetPoseAllowed(Transform candidateMapSpace)
        {
            if (_session == null || _session.State != IndoorArState.Localizing || arCamera == null) return false;
            return !RejectMultiSetFloorConflict(candidateMapSpace.InverseTransformPoint(arCamera.transform.position));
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

        string MultiSetFallbackStatus()
        {
            if (_signFirst != null) return _signFirst.FallbackStatus;
            return localizerBehaviour is MultiSetLocalizer multiSet ? multiSet.FallbackStatus : "unavailable";
        }

        // Tells the host what the session knows, once per change. The pose rides along only once localized; never log it.
        void PostStatus()
        {
            if (_session == null || _delivered) return;
            var localized = _session.State == IndoorArState.Pinned
                || _session.State == IndoorArState.Arrived && !_session.ArrivedBySign;
            var tracking = ARSession.state == ARSessionState.SessionTracking;
            var fallback = _session.State is not (IndoorArState.Done or IndoorArState.Arrived)
                && (_signFirst != null
                ? _signFirst.FallbackAvailable : localizerBehaviour is MultiSetLocalizer multiSet && multiSet.FallbackAvailable);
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
            if (_session == null || _session.Request.stepFree && (_route == null || _routeWrongFloor)) return;
            _session.ImHere(CameraInMap());
        }
        void OnHudDone() => _session?.ConfirmArrival();
        // A failed attempt pair starts over in AR: release whatever the localizers still hold from it.
        void OnLocalizationRetry()
        {
            _sessionAttempts.Clear();
            if (localizerBehaviour is MultiSetLocalizer multiSet) multiSet.AbandonPending();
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
            var route = Route(cameraInMap);
            var currentFloor = _session.State == IndoorArState.Pinned || _session.State == IndoorArState.Arrived
                ? _session.CurrentFloor(cameraInMap.y, _floorHeights) : 0;
            var grid = Grid(_routeFloor);
            var view = LiveDoorHud.Compose(_session, cameraInMap, CameraForwardInMap(), _pinnedFor, route,
                _floorChange, _floorUnknown, _routeWrongFloor, grid, currentFloor, _frozenCamera.Frozen, _stairWaypoint, _routeFloor);
            if (_routeStartFloor > 0 && !_frozenCamera.Frozen && (_session.State == IndoorArState.Localizing
                || _elevator is { AwaitingExit: true } && route == null))
                ShowRouteInstruction(view);
            view.FloorBanner = _floorBanner.Update(view.CurrentFloor, Time.unscaledDeltaTime);
            NoteRoute(view);
            UpdatePath(view, route, grid, cameraInMap);
            UpdatePin(view, route == null ? currentFloor : _routeFloor);
            if (view.State == IndoorHudState.Scanning && _signFirst != null && _session.SignRoom == null)
                view.DetailOverride ??= "Point the camera at room signs as you walk";
            if (view.State == IndoorHudState.Scanning)
            {
                view.ScanTooFast = SampleScanMotion();
                if (view.ScanTooFast && !_session.AwaitingSign)
                    view.TitleOverride = view.DetailOverride = null;
            }
            else
            {
                _scanPoseReady = false;
                _slowHoldLeft = 0f;
            }
            if (view.State == IndoorHudState.Straight && !view.RouteBlocked)
            {
                _baseline?.NoteArrowShown(NowMs());
                LogBaseline();
            }
            _hud.Show(view, _path);
        }

        void ResetRoutePlan()
        {
            _stairsRoute = default;
            _route = null;
            _cachedHallway = null;
            _routeStartFloor = 0;
            _routeTried = false;
            _floorChange = null;
            _routeFloor = 0;
            _routeWrongFloor = false;
            _floorUnknown = false;
            _elevator = null;
            _elevatorHintFloor = 0;
        }

        // Bake the plan from the first usable pose. Select its visible leg on each frame.
        Vector3[] Route(Vector3 cameraInMap)
        {
            _route = null;
            _stairWaypoint = -1;
            _floorChange = null;
            _floorUnknown = false;
            _routeWrongFloor = false;
            if (_session.State != IndoorArState.Pinned || _session.Request.LocalizeOnly) return null;

            var currentFloor = _stairsRoute.Points != null
                ? Mathf.Max(0, _session.PoseFloor(cameraInMap.y, _floorHeights))
                : _session.CurrentFloor(cameraInMap.y, _floorHeights);
            var floorChanged = currentFloor != _routeFloor;
            _routeFloor = currentFloor;
            _routeWrongFloor = _session.IsWrongFloor(currentFloor);
            _floorUnknown = currentFloor == 0;

            if (_routeStartFloor == 0 && currentFloor > 0)
            {
                // Until a plan is possible, retry at a different walk-grid position or floor.
                var moved = new Vector2(cameraInMap.x - _routeFrom.x, cameraInMap.z - _routeFrom.z).magnitude;
                if (!_routeTried || floorChanged || moved >= RerouteM) PlanRoute(cameraInMap, currentFloor);
            }

            if (IndoorStairsLeg.TryNextWaypoint(_stairsRoute.Points, cameraInMap, out _stairWaypoint))
            {
                _floorChange = "stairs";
                _floorUnknown = false;
                _routeWrongFloor = true;
                return _route = _stairsRoute.Points;
            }

            var grid = Grid(currentFloor);
            if (grid == null || !grid.TryApproach(cameraInMap, out _)) return null;
            if (_elevator != null)
            {
                if (_session.PoseFloor(cameraInMap.y, _floorHeights) != currentFloor) return null;
                _route = _elevator.PathForFloor(currentFloor);
                if (_route != null && _elevator.AwaitingExit) _floorChange = "elevator";
                return _route;
            }

            if (currentFloor == _routeStartFloor)
            {
                if (_stairsRoute.Points != null) _floorChange = "stairs";
                return _route = _stairsRoute.Approach ?? _cachedHallway;
            }
            if (!_routeWrongFloor) return _route = _stairsRoute.Exit;
            return null;
        }

        void PlanRoute(Vector3 cameraInMap, int currentFloor)
        {
            _routeFrom = cameraInMap;
            _routeTried = true;
            var door = _session.Request.position;
            if (door != null && _walkGrid != null)
            {
                if (_routeWrongFloor) RouteToFloorChange(cameraInMap, currentFloor);
                else _walkGrid.TryRoute(cameraInMap, new Vector3(door.x, door.y, door.z), out _cachedHallway);
            }

            if (_elevator != null || _stairsRoute.Points != null || _cachedHallway != null)
            {
                _routeStartFloor = currentFloor;
                if (!Application.isEditor)
                    Debug.Log($"[IndoorAr] route planned from={currentFloor} destination={_session.Request.floor} connector={_floorChange ?? "door"}");
            }
            else if (_session.Request.stepFree)
            {
                _session.OnStepFreeUnverified();
                _failureLeft = Application.isEditor ? 0f : 4f;
            }
        }

        void ShowRouteInstruction(IndoorHudView view)
        {
            var connector = _elevator != null ? "elevator" : _stairsRoute.Points != null ? "stairs" : null;
            var continuing = connector == null || _elevator is { AwaitingExit: false }
                || _stairsRoute.Points != null && _routeFloor == view.Floor;
            view.State = IndoorHudState.NotFound;
            var instruction = continuing ? "Continue to " + view.Destination
                : "Go " + (view.Floor > _routeStartFloor ? "up" : "down") + " to Floor " + view.Floor;
            view.TitleOverride = _session.LocalizationFailed ? null : instruction;
            view.DetailOverride = _session.LocalizationFailed ? "Point at a room sign · " + instruction
                : continuing ? "Point at a room sign to recover your position"
                : connector == "stairs" ? "Follow stairs" : "Take the elevator";
        }

        string DirectoryJson => _iosOcr != null ? _iosOcr.DirectoryJson : _mlKitOcr != null ? _mlKitOcr.DirectoryJson : null;

        /// <summary>Shortest scan-grid route on the user's floor to a directory stairs or elevator marker.</summary>
        void RouteToFloorChange(Vector3 cameraInMap, int here)
        {
            var hereGrid = Grid(here);
            var door = _session.Request.position;
            if (hereGrid == null || _walkGrid == null || door == null) return;
            var destinationFloor = int.Parse(_session.Request.floor);
            var destination = new Vector3(door.x, door.y, door.z);
            IndoorElevatorLeg.TryPlan(DirectoryJson, here, destinationFloor, cameraInMap, destination,
                hereGrid, _walkGrid, out var elevator);
            if (_session.Request.stepFree
                || !_stairs.TryPlan(here, destinationFloor, cameraInMap, destination, hereGrid, _walkGrid, out var stairs)
                || elevator != null && IndoorWalkGrid.LengthM(elevator.Approach) < IndoorWalkGrid.LengthM(stairs.Approach))
            {
                if (elevator == null) return;
                _elevator = elevator;
                _floorChange = "elevator";
                _connectorPosition = elevator.EntryMarker;
                return;
            }

            var id = "VECstairsF" + here + stairs.Stairwell;
            var marker = IndoorRoomIdentityMatcher.FloorConnectors(DirectoryJson, here).Find(c => c.Id == id);
            _stairsRoute = stairs;
            _floorChange = "stairs";
            _connectorPosition = marker.Id == null ? stairs.Points[0] : marker.PositionInMap;
        }

        bool SampleScanMotion()
        {
            var pose = arCamera.transform;
            var tooFast = _scanPoseReady && GuidanceCue.ScanTooFast(
                Vector3.Distance(_scanPos, pose.position),
                Quaternion.Angle(_scanRot, pose.rotation),
                Time.unscaledDeltaTime);
            _scanPos = pose.position;
            _scanRot = pose.rotation;
            _scanPoseReady = true;
            _slowHoldLeft = GuidanceCue.HoldSlowScan(_slowHoldLeft, tooFast, Time.unscaledDeltaTime);
            return _slowHoldLeft > 0f;
        }

        // The floor path follows the same clear route the arrow would aim along; with none, nothing is drawn.
        void UpdatePath(IndoorHudView view, Vector3[] route, IndoorWalkGrid grid, Vector3 cameraInMap)
        {
            if (!view.FollowingRoute || view.RouteBlocked || view.State != IndoorHudState.Straight)
            {
                _path?.Hide();
                return;
            }
            _path ??= new IndoorRoutePath(_localizer.MapSpace);
            if (_stairWaypoint >= 0) _path.HideHallway();
            else _path.PlaceHallway(cameraInMap, route, grid);
            _path.SetStairs(view.FloorChange == "stairs" ? _stairsRoute.Points : null);
        }

        void UpdatePin(IndoorHudView view, int currentFloor)
        {
            var request = _session.Request;
            var door = request.position;
            var showing = (_session.State == IndoorArState.Pinned || _session.State == IndoorArState.Arrived && !_session.ArrivedBySign)
                && !request.LocalizeOnly && door != null && (currentFloor > 0 || _stairWaypoint >= 0) && _walkGrid != null
                && !_frozenCamera.Frozen; // a camera that no longer follows the phone would draw the pin in the wrong place
            var connector = showing && (_floorChange != null || _session.IsWrongFloor(currentFloor));
            if ((connector || _elevator is { AwaitingExit: true }) && view.FloorChange == null) showing = false;
            WatchMapSpace(showing);
            if (!showing)
            {
                if (_pin != null) _pin.gameObject.SetActive(false);
                return;
            }

            var mapPoint = connector ? _connectorPosition : new Vector3(door.x, door.y, door.z);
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
            _pin.position = IndoorHud.EasePin(_pin.position, at, ref _pinTarget, ref _pinVelocity, Time.unscaledDeltaTime);
            _pinMotion ??= _pin.GetComponent<IndoorPinMotion>();
            if (_pinMotion != null) _pinMotion.Apply(Time.unscaledTime);
            view.WorldPin = _pin;
            view.LabelAnchor = PinLabelAnchor(_pin);
            if (connector)
                view.PinLabel = (view.FloorChange == "stairs" ? "Stairs" : "Elevator") + " · to Floor " + view.Floor
                    + " · " + IndoorHud.DistanceLabel(view.DistanceM);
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
            if (_frozenCamera.Observe(Time.unscaledDeltaTime, pose.position, pose.rotation, _frameCount, tracking))
                Diag(IndoorArDiagnostics.CameraFrozenLine(_frozenCamera.Frozen, _frozenCamera.StillMs, _frameCount));
        }

        // DX3: a change of the floor the session reads while pinned, with the eye height bucket and no position.
        void NoteFloor(float cameraY)
        {
            var floor = _session.CurrentFloor(cameraY, _floorHeights);
            if (_floorTransitions.Observe(floor, out var from))
                Diag(IndoorArDiagnostics.FloorChangeLine(from, floor, IndoorArDiagnostics.EyeHeightBucket(cameraY, floor, _floorHeights)));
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
            if (_churn.Observe(view.RouteWaypointIndex, Time.unscaledDeltaTime, out var changesPerS))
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
                _hud.DoneRequested -= OnHudDone;
            }
            if (localizerBehaviour is MultiSetLocalizer multiSet)
                multiSet.CandidateLocalized -= OnMultiSetCandidateLocalized;
            if (_session == null || _localizer == null) return;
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

        IEnumerator ArmEntry(string json, double observedAt)
        {
            var init = ArSessionLifecycle.InitializeOnEntry(true);
            while (init.MoveNext()) yield return init.Current;
            _armingEntry = false;
            BeginSession(json, observedAt);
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

        void DropQueuedMultiSetFallback()
        {
            if (_localizer is MultiSetLocalizer multiSet) multiSet.DropQueuedFallback();
            else if (_localizer is SignFirstLocalizer signFirst) signFirst.DropQueuedFallback();
        }

        void StopMultiSetFallback()
        {
            if (_signFirst != null) _signFirst.StopFallback();
            else if (_localizer is SignFirstLocalizer signFirst) signFirst.StopFallback();
            else DropQueuedMultiSetFallback();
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
