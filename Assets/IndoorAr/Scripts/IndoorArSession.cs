using System;
using System.Collections.Generic;
using UnityEngine;

namespace IndoorAr
{
    public enum IndoorArState { Init, Auth, Localizing, Pinned, Arrived, Done }

    /// <summary>
    /// Door verifier state machine. Pure C# so EditMode tests can drive it:
    /// IndoorArRunner feeds it AR, MultiSet and frame-time events and delivers
    /// ResultJson when ReadyToDeliver is true.
    /// </summary>
    public sealed class IndoorArSession
    {
        internal const float FailureHoldS = 4f;
        public const float StartupTimeoutS = 20f;
        public const float LocalizeTimeoutS = 30f;
        // Retry after this delay or at the existing timeout, whichever comes first.
        public const float NoPoseRetryS = 3f;
        public const float MinEyeHeightM = 1f;
        public const float MaxEyeHeightM = 2.2f;

        readonly float _failureHoldS;
        float _failureHoldLeftS;
        float _elapsedS;
        float _localizingS;
        float _retryAtS = LocalizeTimeoutS;
        float _startupS;
        bool _retried;
        bool _noPose;
        float? _confidence;
        float _arrivalDistance;
        // Supported floor of the accepted pose while tracking stays continuous; 0 until sampled.
        int _trackedFloor;
        readonly float _firstFixWaitS;
        // Time left before the first request goes out unhinted; 0 when not waiting for a sign.
        float _signWaitS;
        bool _pressureStopped;
        // The user's confirmed floor, trusted only with settled unchanged pressure. Weaker than a sign: it lapses when a
        // sign is read, tracked motion or pressure shows another level, or two attempts in a row land on another floor.
        bool _startSuperseded;
        // The user's confirmed floor and the host's signed settled pressure change since then, kept only when pressure
        // had already moved at launch (no start-floor veto then).
        int _confirmedFloor;
        double _hostDeltaHpa;
        int _lastConflictQueries = -1;
        int _startConflicts;
        const int MaxStartConflicts = 2;

        /// <param name="firstFixWaitS">How long the first request waits for a sign; 0 without OCR.</param>
        /// <param name="failureHoldS">Time to show a terminal failure card before delivering the result.</param>
        public IndoorArSession(IndoorArRequest request, string buildMapCode,
            float firstFixWaitS = 0f, float failureHoldS = 0f)
        {
            Request = request;
            _firstFixWaitS = firstFixWaitS;
            _failureHoldS = failureHoldS;
            if (!IndoorArContract.CheckMap(request, buildMapCode))
            {
                FinishError(IndoorArContract.MapMismatch);
                return;
            }
            var pressure = request.pressureSinceStart;
            if (request.schemaVersion == IndoorArContract.SchemaVersionV2
                && request.floorEvidenceVersion == IndoorArContract.FloorEvidenceVersion && pressure != null
                && int.TryParse(request.startFloor, out var floor) && floor > 0
                && request.startFloorAgeS is >= 0f and <= IndoorFloorBarometer.MaxAnchorAgeS
                && pressure.sampleAgeS is >= 0f and <= IndoorFloorBarometer.MaxSampleGapS)
            {
                Barometer = new IndoorFloorBarometer();
                if (pressure.settled && !pressure.moved) StartFloor = floor;
                else if (pressure.settled && pressure.moved && pressure.deltaValid)
                {
                    _confirmedFloor = floor;
                    _hostDeltaHpa = pressure.deltaHpa;
                }
            }
        }

        /// <summary>Raised when the localizer must start a localization attempt.</summary>
        public event Action LocalizeRequested;
        public event Action FallbackStopped;
        /// <summary>Raised when a failed attempt pair is followed by a fresh one, before it is requested.</summary>
        internal event Action Retrying;
        internal event Action PressureSamplingStopped;

        public IndoorArRequest Request { get; }
        internal bool PressureSamplingAllowed => !_pressureStopped;
        internal Func<double> PressureClock { get; set; } = IndoorArPressure.Now;
        public IndoorArState State { get; private set; } = IndoorArState.Init;
        public int Queries { get; private set; }
        public bool WasPinned { get; private set; }
        /// <summary>The last attempt pair found no pose. The HUD shows the failure card while the next pair runs.</summary>
        public bool LocalizationFailed { get; private set; }
        internal bool ElevatorExitOffline { get; private set; }
        public bool ReadyToDeliver => State == IndoorArState.Done && _failureHoldLeftS <= 0f;
        public string ErrorCode { get; private set; }
        public string ResultJson { get; private set; }
        /// <summary>Last room sign confirmed by OCR. Room identity only; never a camera pose.</summary>
        public IndoorRoomLandmark SignRoom { get; private set; }
        public bool ArrivedBySign { get; private set; }
        /// <summary>
        /// SignRoom while it is still floor evidence. Tracking or a settled pressure change can supersede it
        /// until the next confirmation.
        /// </summary>
        public IndoorRoomLandmark FloorSign =>
            SignRoom != null && Fusion.SignFloor == SignRoom.Floor && Fusion.SignValid(PressureClock()) ? SignRoom : null;
        /// <summary>On-device floor evidence: signs, barometer, provisional pose fix.</summary>
        internal IndoorFloorFusion Fusion { get; } = new IndoorFloorFusion();
        /// <summary>True while the first request waits for a sign (the HUD asks the user to look at room signs).</summary>
        internal bool AwaitingSign => _signWaitS > 0f;
        internal int EvidenceFloor => Fusion.Floor(PressureClock());
        /// <summary>Up or Down while pressure is moving between floors.</summary>
        internal IndoorFloorTrend FloorTrend => Fusion.Trend(PressureClock());
        /// <summary>Relative pressure for releasing a stale host start-floor veto; only with legacy host evidence.</summary>
        IndoorFloorBarometer Barometer { get; set; }

        /// <summary>Confirmed starting floor the host vouched for with settled, unchanged pressure; 0 when absent or distrusted.</summary>
        int StartFloor { get; set; }
        /// <summary>StartFloor while it is still evidence of the user's floor, else 0. A sign takes precedence.</summary>
        public int TrustedStartFloor => _startSuperseded ? 0 : StartFloor;

        /// <summary>
        /// Floor (and directory sign position) to hint the next MultiSet request with, or 0 for no hint.
        /// On-device evidence comes first; the legacy host start floor only hints the first request.
        /// </summary>
        /// <param name="secondsSinceLaunch">Host evidence age added since launch, or null when unknown.</param>
        internal int HintFloor(double secondsSinceLaunch) => HintFloor(secondsSinceLaunch, out _);

        internal int HintFloor(double? secondsSinceLaunch, out Vector3? positionInMap)
        {
            positionInMap = null;
            if (State != IndoorArState.Localizing) return 0;
            if (Fusion.TryHint(PressureClock(), out var fused, out positionInMap)) return fused;
            positionInMap = null;
            if (secondsSinceLaunch is not double sinceLaunch || Queries != 0 || _retried || _startSuperseded
                || Request.pressureSinceStart is not { deltaValid: true } pressure
                || Request.startFloorAgeS + sinceLaunch > IndoorFloorBarometer.MaxAnchorAgeS
                || pressure.sampleAgeS + sinceLaunch > IndoorFloorBarometer.MaxSampleGapS)
                return 0;
            if (TrustedStartFloor > 0) return TrustedStartFloor;
            if (_confirmedFloor <= 0
                || !IndoorFloorBarometer.TryStoreyOffset(_hostDeltaHpa, out var offset))
                return 0;
            return Math.Max(0, _confirmedFloor + offset);
        }

        long ElapsedMs => (long)(_elapsedS * 1000f);

        public void OnArSupport(bool supported)
        {
            if (State != IndoorArState.Init) return;
            if (supported)
            {
                State = IndoorArState.Auth;
                _startupS = 0f;
            }
            else FinishError(IndoorArContract.ArcoreUnsupported);
        }

        public void OnAuthenticated()
        {
            if (State == IndoorArState.Auth) StartLocalizing();
        }

        public void OnAuthFailed(bool offline)
        {
            if (State != IndoorArState.Auth) return;
            var code = offline ? IndoorArContract.Network : IndoorArContract.MultisetAuth;
            FinishError(code);
        }

        public void OnAttemptStarted()
        {
            // localizationQueries counts attempts: an upper bound when capture/blur/offline checks block a VPS call.
            if (State == IndoorArState.Localizing) Queries++;
        }

        public void OnLocalized(float? confidence = null)
        {
            if (State != IndoorArState.Localizing) return;
            State = IndoorArState.Pinned;
            ElevatorExitOffline = false;
            LocalizationFailed = false;
            _confidence = confidence;
            WasPinned = true;
        }

        public int CurrentFloor(float cameraY, IReadOnlyList<(int Floor, float Y)> floors)
        {
            var fused = Fusion.Floor(PressureClock());
            if (fused <= 0) return Mathf.Max(0, PoseFloor(cameraY, floors));
            foreach (var (floor, _) in floors)
                if (floor == fused) return floor;
            return 0;
        }

        /// <summary>A pose outside supported floors, or on a floor a sign, the barometer or the start floor contradicts.</summary>
        public bool PoseConflictsWithSign(float cameraY, IReadOnlyList<(int Floor, float Y)> floors)
        {
            var poseFloor = PoseFloor(cameraY, floors);
            return poseFloor <= 0 || Fusion.Contradicts(poseFloor, PressureClock())
                || TrustedStartFloor > 0 && poseFloor != TrustedStartFloor;
        }

        /// <summary>The unique floor in the camera's eye-height band. Gaps and overlaps give 0, outside gives -1.</summary>
        public int PoseFloor(float cameraY, IReadOnlyList<(int Floor, float Y)> floors)
        {
            var match = 0;
            var low = float.PositiveInfinity;
            var high = float.NegativeInfinity;
            foreach (var (floor, floorY) in floors)
            {
                low = Mathf.Min(low, floorY);
                high = Mathf.Max(high, floorY);
                var eyeHeight = cameraY - floorY;
                if (eyeHeight >= MinEyeHeightM && eyeHeight <= MaxEyeHeightM)
                {
                    if (match != 0) return 0;
                    match = floor;
                }
            }
            if (match == 0 && floors.Count > 0 && (cameraY < low + MinEyeHeightM || cameraY > high + MaxEyeHeightM))
                return -1;
            return match;
        }

        /// <summary>
        /// Camera height supplies a provisional floor when sign and pressure evidence are unavailable.
        /// Continuous tracking can also release the legacy host start-floor veto.
        /// </summary>
        public void OnTrackedPose(float cameraY, IReadOnlyList<(int Floor, float Y)> floors)
        {
            if (State != IndoorArState.Pinned) return;
            var floor = PoseFloor(cameraY, floors);
            if (floor <= 0) return;
            if (_trackedFloor > 0 && floor != _trackedFloor && StartFloor != floor) _startSuperseded = true;
            _trackedFloor = floor;
            Fusion.OnPoseFix(floor, PressureClock());
        }

        /// <summary>
        /// One reading from the device barometer (hPa). Compare using current time so a late reading
        /// cannot make a stale pressure window appear fresh.
        /// </summary>
        public void OnPressure(float hpa, double capturedAtS)
        {
            if (_pressureStopped) return;
            var now = PressureClock();
            Fusion.OnPressure(hpa, capturedAtS, now);
            if (Barometer == null) return;
            Barometer.Sample(hpa, capturedAtS);
            if (TrustedStartFloor > 0)
            {
                // Pressure at launch is the baseline for the host's "unchanged" claim; retry until it is settled.
                if (!Barometer.HasAnchor) Barometer.Anchor(now);
                else if (Barometer.Status(now) == IndoorBarometerStatus.Moved) _startSuperseded = true;
            }
        }

        /// <summary>
        /// Count one conflict per MultiSet attempt. The second conflicting attempt clears start-floor trust
        /// so its pose can be reconsidered immediately.
        /// </summary>
        public void NoteStartFloorConflict()
        {
            if (TrustedStartFloor == 0 || Queries == _lastConflictQueries) return;
            _lastConflictQueries = Queries;
            if (++_startConflicts >= MaxStartConflicts) _startSuperseded = true;
        }

        public void OnStepFreeUnverified() =>
            Finish(IndoorArContract.Unavailable(Queries, ElapsedMs, IndoorArContract.StepFreeUnverified),
                IndoorArContract.StepFreeUnverified);

        public void OnNotLocalized()
        {
            if (State != IndoorArState.Localizing || ElevatorExitOffline) return;
            _noPose = true;
            if (!_retried) _retryAtS = Math.Min(_retryAtS, _localizingS + NoPoseRetryS);
        }

        /// <summary>
        /// A confirmed floor read from a sign, the top-ranked floor evidence. positionInMap is the directory room's
        /// position in the MapSet frame (null for a room outside the directory). Releases a first request waiting
        /// for a sign. A pinned pose on another floor is the caller's to reject (see PoseConflictsWithSign).
        /// </summary>
        public void OnSignFloor(int floor, Vector3? positionInMap = null)
        {
            if (State is IndoorArState.Done or IndoorArState.Arrived
                || floor is < IndoorFloorFusion.MinFloor or > IndoorFloorFusion.MaxFloor) return;
            _startSuperseded = true;
            Fusion.OnSign(floor, positionInMap, PressureClock());
            if (!AwaitingSign) return;
            _signWaitS = 0f;
            LocalizeRequested?.Invoke();
        }

        public void OnSignConfirmed(IndoorRoomLandmark room)
        {
            if (State is IndoorArState.Done or IndoorArState.Arrived || room == null) return;
            SignRoom = room;
            OnSignFloor(room.Floor, room.DoorPositionInMap);
            _startSuperseded = true;
            if (State is not (IndoorArState.Auth or IndoorArState.Localizing or IndoorArState.Pinned)
                || Request.LocalizeOnly
                || !int.TryParse(Request.floor, out var floor) || room.Floor != floor
                || !string.Equals(LiveDoorHud.RoomLabel(Request.doorKey), LiveDoorHud.RoomLabel(room.Id),
                    StringComparison.OrdinalIgnoreCase)) return;
            // The sign identifies the destination itself. A host with the signArrival capability gets no distance;
            // a legacy host still requires the field, so it keeps getting 0. signRoom records the evidence and
            // confidence stays unset because this arrival has no distance measurement.
            _arrivalDistance = 0f;
            _confidence = null;
            ArrivedBySign = true;
            State = IndoorArState.Arrived;
            FallbackStopped?.Invoke();
        }

        /// <summary>
        /// A confirmed sign is in view, so the camera faces a mapped wall. If the open attempt
        /// already answered without a pose, spend the one retry now instead of at the timeout.
        /// </summary>
        public void OnSignInView()
        {
            if (State != IndoorArState.Localizing || ElevatorExitOffline || !_noPose || _retried) return;
            _retried = true;
            _noPose = false;
            _localizingS = 0f;
            LocalizeRequested?.Invoke();
        }

        // Recover the pose after a tracking interruption.
        public void OnTrackingLost()
        {
            if (State == IndoorArState.Pinned) StartLocalizing();
        }

        internal void OnElevatorArrival()
        {
            if (State == IndoorArState.Pinned) StartLocalizing();
        }

        internal void SetElevatorExitOffline(bool offline)
        {
            if (ElevatorExitOffline == offline) return;
            ElevatorExitOffline = offline;
            if (!offline) return;
            LocalizationFailed = false;
            ResetLocalizationRetry();
        }

        public void Tick(float dt)
        {
            AdvanceSession(dt);
            if (_failureHoldLeftS > 0f) _failureHoldLeftS -= dt;
        }

        void AdvanceSession(float dt)
        {
            if (State == IndoorArState.Done) return;
            _elapsedS += dt;
            if (State == IndoorArState.Init || State == IndoorArState.Auth)
            {
                _startupS += dt;
                if (_startupS >= StartupTimeoutS)
                {
                    // Auth already got past the offline check. Timing out here is an auth failure.
                    var code = State == IndoorArState.Auth
                        ? IndoorArContract.MultisetAuth
                        : IndoorArContract.Network;
                    FinishError(code);
                }
                return;
            }
            if (State != IndoorArState.Localizing || ElevatorExitOffline) return;
            if (AwaitingSign)
            {
                _signWaitS -= dt;
                if (AwaitingSign) return;
                _signWaitS = 0f;
                LocalizeRequested?.Invoke();
                return;
            }
            _localizingS += dt;
            if (_localizingS < (_retried ? LocalizeTimeoutS : _retryAtS)) return;
            if (_retried)
            {
                // Stay in AR: show the failure card and start the next attempt pair. Only Exit returns to the host.
                LocalizationFailed = true;
                _startSuperseded = true;
                _retryAtS = LocalizeTimeoutS;
                Retrying?.Invoke();
                _retried = false;
                _noPose = false;
                _localizingS = 0f;
                LocalizeRequested?.Invoke();
                return;
            }
            _retried = true;
            _noPose = false;
            _localizingS = 0f;
            LocalizeRequested?.Invoke();
        }

        /// <param name="cameraInMap">Camera position in the MapSet frame.</param>
        public void ImHere(Vector3 cameraInMap)
        {
            if (State != IndoorArState.Pinned || Request.LocalizeOnly || Request.position == null) return;
            _arrivalDistance = HorizontalDistance(cameraInMap);
            State = IndoorArState.Arrived;
        }

        public void ConfirmArrival()
        {
            if (State == IndoorArState.Arrived && ArrivedBySign && Request.SupportsSignArrival)
                Finish(IndoorArContract.ArrivedBySign(Queries, ElapsedMs));
            else if (State == IndoorArState.Arrived)
                Finish(IndoorArContract.Arrived(_arrivalDistance, Queries, ElapsedMs, _confidence));
        }

        public void Cancel()
        {
            if (State == IndoorArState.Done) _failureHoldLeftS = 0f;
            else Finish(IndoorArContract.Cancelled(Queries, ElapsedMs));
        }

        public float HorizontalDistance(Vector3 cameraInMap)
        {
            var door = Request.position;
            return new Vector2(cameraInMap.x - door.x, cameraInMap.z - door.z).magnitude;
        }

        public bool IsWrongFloor(int currentFloor) =>
            currentFloor > 0 && int.TryParse(Request.floor, out var floor) && currentFloor != floor;

        void StartLocalizing()
        {
            State = IndoorArState.Localizing;
            _trackedFloor = 0;
            ResetLocalizationRetry();
            // First fix: give a sign up to firstFixWaitS so the first request can be hinted.
            if (_firstFixWaitS > 0f && Queries == 0 && !WasPinned && Fusion.Floor(PressureClock()) <= 0)
            {
                _signWaitS = _firstFixWaitS;
                return;
            }
            LocalizeRequested?.Invoke();
        }

        void ResetLocalizationRetry()
        {
            _localizingS = 0f;
            _retried = false;
            _retryAtS = LocalizeTimeoutS;
            _noPose = false;
        }

        void FinishError(string code) => Finish(IndoorArContract.Error(code, Queries, ElapsedMs), code);

        void Finish(string resultJson, string errorCode = null)
        {
            ErrorCode = errorCode;
            if (errorCode is IndoorArContract.MultisetAuth or IndoorArContract.StepFreeUnverified)
                _failureHoldLeftS = _failureHoldS;
            ResultJson = IndoorArContract.WithSignRoom(resultJson, SignRoom?.Id);
            State = IndoorArState.Done;
            StartFloor = 0;
            StopPressureSampling();
            FallbackStopped?.Invoke();
        }

        internal void StopPressureSampling()
        {
            if (_pressureStopped) return;
            _pressureStopped = true;
            Barometer = null;
            PressureSamplingStopped?.Invoke();
        }
    }
}
