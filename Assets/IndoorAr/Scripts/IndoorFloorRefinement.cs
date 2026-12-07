using UnityEngine;

namespace IndoorAr
{
    /// <summary>Decides when to request, retry, or accept a pose after a floor confirmation tap.</summary>
    internal sealed class IndoorFloorRefinement
    {
        // Limit the exit check to frames near the lobby pin.
        const int ElevatorExitHintRadiusM = 5;
        // Weak matches in similar hallways can misplace both the first fix and an exit refinement.
        internal const float MultiSetMinConfidence = .6f;
        // Keep the refinement near the placement the user confirmed at the lobby pin.
        const float PoseMaxShiftM = 5f;
        // Reject turns that could point guidance down the wrong hallway.
        const float PoseMaxTurnDeg = 20f;
        // A very sure match may fix a heading the tap kept wrong (Walk 1: 0.93 at 180°), so it skips the turn gate.
        const float PoseOverrideConfidence = .9f;
        // The override still keeps the pose near the lobby the user confirmed.
        const float PoseOverrideMaxShiftM = 10f;
        // Give a failed or rejected exit check time to see a new frame before asking again.
        const float ElevatorExitRetryS = 3f;

        internal enum Signal { AttemptStarted, Candidate, Localized, NotLocalized, TrackingLost, Cancel }
        internal enum Action { None, Request, AllowPose, DenyPose, Accept, Reject, KeepPin, GiveUp }
        enum Phase { Inactive, Waiting, Requested }

        internal readonly struct Decision
        {
            internal readonly Action Kind;
            internal readonly int AttemptId;
            internal readonly (float? Confidence, float? ShiftM, float? TurnDeg, int Attempt) Result;
            internal readonly (IndoorArDiagnostics.LocalizationHint Kind, int Target, int Actual)? WrongFloor;
            internal readonly bool Override;

            internal Decision(Action kind, int attemptId = 0,
                (float? Confidence, float? ShiftM, float? TurnDeg, int Attempt) result = default,
                (IndoorArDiagnostics.LocalizationHint Kind, int Target, int Actual)? wrongFloor = null,
                bool @override = false)
            {
                Kind = kind;
                AttemptId = attemptId;
                Result = result;
                WrongFloor = wrongFloor;
                Override = @override;
            }
        }

        Phase _phase;
        double _nextRequestAt;
        (int Floor, MultiSetHint Hint, Matrix4x4 WorldToMap, Quaternion Rotation) _tap;
        int _attemptId;
        (float? Confidence, float? ShiftM, float? TurnDeg, int Attempt) _result;
        bool _override;

        internal bool Active => _phase != Phase.Inactive;
        // The localizer reads the hint when it starts a queued request.
        internal MultiSetHint? Hint => _phase == Phase.Requested ? _tap.Hint : null;

        internal void Begin(int floor, float floorY, Vector3 exit, bool stairs,
            Matrix4x4 worldToMap, Quaternion rotation, double now)
        {
            var kind = stairs ? IndoorArDiagnostics.LocalizationHint.StairLanding
                : IndoorArDiagnostics.LocalizationHint.ElevatorExit;
            _tap = (floor, new MultiSetHint(floorY, exit, ElevatorExitHintRadiusM, kind, floor: floor), worldToMap, rotation);
            _phase = Phase.Waiting;
            _nextRequestAt = now;
        }

        internal Decision Tick(double now, bool tracking, bool online, bool fallbackAvailable)
        {
            if (_phase == Phase.Requested && !fallbackAvailable) return Retry(now);
            if (_phase == Phase.Waiting && tracking && online && now >= _nextRequestAt)
            {
                _phase = Phase.Requested;
                return new Decision(Action.Request);
            }
            return default;
        }

        internal Decision On(Signal signal, int attemptId = 0, double now = 0,
            (Vector3 CameraPosition, Vector3 CameraInMap, Quaternion Rotation, float? Confidence, int Floor) pose = default)
        {
            switch (signal)
            {
                case Signal.AttemptStarted when _phase == Phase.Requested:
                    _attemptId = attemptId;
                    _result = (null, null, null, _result.Attempt + 1);
                    return default;
                // The localizer confirms the outcome after it validates the candidate and applies an accepted pose.
                case Signal.Candidate when _phase == Phase.Requested:
                    return Evaluate(pose.CameraPosition, pose.CameraInMap, pose.Rotation, pose.Confidence, pose.Floor);
                case Signal.Localized when _phase == Phase.Requested:
                    return Finish(Action.Accept);
                case Signal.NotLocalized when _phase == Phase.Requested && attemptId == _attemptId:
                    return Retry(now);
                case Signal.TrackingLost when _phase == Phase.Waiting:
                    return new Decision(Action.KeepPin);
                case Signal.TrackingLost when _phase == Phase.Requested:
                case Signal.Cancel when Active:
                    return Finish(Action.GiveUp);
                default:
                    return default;
            }
        }

        internal static bool PassesPoseGate(float? confidence, float shiftM, float turnDeg, out bool @override)
        {
            var withinBounds = confidence >= MultiSetMinConfidence && shiftM <= PoseMaxShiftM && turnDeg <= PoseMaxTurnDeg;
            @override = !withinBounds && confidence >= PoseOverrideConfidence && shiftM <= PoseOverrideMaxShiftM;
            return withinBounds || @override;
        }

        Decision Evaluate(Vector3 cameraPosition, Vector3 candidateCameraInMap,
            Quaternion candidateRotation, float? confidence, int poseFloor)
        {
            var shiftM = Vector3.Distance(_tap.WorldToMap.MultiplyPoint3x4(cameraPosition), candidateCameraInMap);
            var turnDeg = Quaternion.Angle(_tap.Rotation, candidateRotation);
            _result = (confidence, shiftM, turnDeg, _result.Attempt);
            if (poseFloor != _tap.Floor)
                return new Decision(Action.DenyPose, wrongFloor: (_tap.Hint.PositionKind, _tap.Floor, poseFloor));
            var allowed = PassesPoseGate(confidence, shiftM, turnDeg, out _override);
            return new Decision(allowed ? Action.AllowPose : Action.DenyPose);
        }

        Decision Retry(double now)
        {
            var decision = new Decision(Action.Reject, _attemptId, _result);
            _attemptId = 0;
            _phase = Phase.Waiting;
            _nextRequestAt = now + ElevatorExitRetryS;
            return decision;
        }

        Decision Finish(Action action)
        {
            var decision = new Decision(action, _attemptId, _result, @override: _override);
            _attemptId = 0;
            _result = default;
            _override = false;
            _tap = default;
            _phase = Phase.Inactive;
            return decision;
        }
    }
}
