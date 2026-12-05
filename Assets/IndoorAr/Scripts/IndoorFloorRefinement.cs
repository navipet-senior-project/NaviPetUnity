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
        const float ElevatorExitMaxShiftM = 5f;
        // Reject turns that could point guidance down the wrong hallway.
        const float ElevatorExitMaxTurnDeg = 20f;
        // Give a failed or rejected exit check time to see a new frame before asking again.
        const float ElevatorExitRetryS = 3f;

        double _nextRequestAt;
        (int Floor, MultiSetHint Hint, Matrix4x4 WorldToMap, Quaternion Rotation) _tap;
        int _attemptId;

        internal bool Active { get; private set; }
        internal bool RequestOutstanding { get; private set; }
        internal bool KeepsPinOnTrackingLoss => Active && !RequestOutstanding;
        internal MultiSetHint? Hint => RequestOutstanding ? _tap.Hint : null;
        internal int AttemptId => _attemptId;
        internal (float? Confidence, float? ShiftM, float? TurnDeg, int Attempt) Result { get; private set; }

        internal void Begin(int floor, float floorY, Vector3 exit, bool stairs,
            Matrix4x4 worldToMap, Quaternion rotation, double now)
        {
            var kind = stairs ? IndoorArDiagnostics.LocalizationHint.StairLanding
                : IndoorArDiagnostics.LocalizationHint.ElevatorExit;
            _tap = (floor, new MultiSetHint(floorY, exit, ElevatorExitHintRadiusM, kind), worldToMap, rotation);
            Active = true;
            _nextRequestAt = now;
        }

        internal bool CanRequest(double now) => Active && !RequestOutstanding && now >= _nextRequestAt;

        internal void OnRequestStarted() => RequestOutstanding = true;

        internal void OnAttemptStarted(int attemptId)
        {
            if (!RequestOutstanding) return;
            _attemptId = attemptId;
            Result = (null, null, null, Result.Attempt + 1);
        }

        internal bool IsOutstandingAttempt(int attemptId) => RequestOutstanding && attemptId == _attemptId;

        internal (bool Allowed, int TargetFloor) EvaluateCandidate(Vector3 cameraPosition, Vector3 candidateCameraInMap,
            Quaternion candidateRotation, float? confidence, int poseFloor)
        {
            var shiftM = Vector3.Distance(_tap.WorldToMap.MultiplyPoint3x4(cameraPosition), candidateCameraInMap);
            var turnDeg = Quaternion.Angle(_tap.Rotation, candidateRotation);
            Result = (confidence, shiftM, turnDeg, Result.Attempt);
            var allowed = poseFloor == _tap.Floor && confidence >= MultiSetMinConfidence
                && shiftM <= ElevatorExitMaxShiftM && turnDeg <= ElevatorExitMaxTurnDeg;
            return (allowed, _tap.Floor);
        }

        internal void Retry(double now)
        {
            _attemptId = 0;
            RequestOutstanding = false;
            _nextRequestAt = now + ElevatorExitRetryS;
        }

        internal int Clear()
        {
            var attemptId = _attemptId;
            _attemptId = 0;
            Result = default;
            _tap = default;
            Active = RequestOutstanding = false;
            return attemptId;
        }
    }
}
