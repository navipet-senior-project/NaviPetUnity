using System;
using System.Collections.Generic;
using UnityEngine;

namespace IndoorAr
{
    internal sealed class IndoorFloorArrivalAlignment
    {
        const float WalkLimitM = 10f;
        const float MinWalkStepM = .05f;
        const float RedrawShiftM = .5f;
        const float MaxShiftM = 3f;

        readonly HashSet<int> _usedFloors = new();
        int _arrivalFloor;
        float _arrivedAt;
        float _walkedM;
        Vector2? _lastPosition;

        public void Observe(int startFloor, int poseFloor, bool onArrivalHallway, Vector3 cameraWorld, float now)
        {
            if (onArrivalHallway && poseFloor != startFloor && poseFloor != _arrivalFloor)
            {
                _arrivalFloor = poseFloor;
                _arrivedAt = now;
                _walkedM = 0f;
                _lastPosition = null;
            }

            if (!Handles(poseFloor) || _usedFloors.Contains(poseFloor))
            {
                _lastPosition = null;
                return;
            }

            // Measure walking in the AR world so a map correction is never counted as a step.
            var position = new Vector2(cameraWorld.x, cameraWorld.z);
            if (_lastPosition is { } last)
            {
                var step = Vector2.Distance(last, position);
                if (step < MinWalkStepM) return;
                _walkedM += step;
            }
            _lastPosition = position;
            if (_walkedM >= WalkLimitM) _usedFloors.Add(poseFloor);
        }

        public bool Handles(int floor) => floor > 0 && floor == _arrivalFloor;

        public void MarkUsed(int floor) => _usedFloors.Add(floor);

        public bool TryAlign(Transform map, IndoorSignCalibration calibration, IndoorSignObservation observation,
            float capturedAt, Func<float, int> poseFloor, out bool redraw)
        {
            redraw = false;
            if (observation == null || capturedAt < _arrivedAt || _usedFloors.Contains(_arrivalFloor))
                return false;

            var solved = IndoorSignPose.Solve(observation, calibration?.Find(observation.RoomId));
            if (solved.Status != IndoorSignPoseStatus.Ok || poseFloor(solved.CameraPositionInMap.y) != _arrivalFloor)
                return false;

            MarkUsed(_arrivalFloor);
            // Compare at exposure time, so head motion during OCR does not inflate the correction.
            var shift = Vector3.Distance(map.TransformPoint(solved.CameraPositionInMap), observation.CameraWorldPosition);
            if (shift > MaxShiftM) return false;

            IndoorSignPose.Place(map, observation.CameraWorldPosition, observation.CameraWorldRotation,
                solved.CameraPositionInMap, solved.CameraRotationInMap);
            redraw = shift > RedrawShiftM;
            return true;
        }
    }
}
