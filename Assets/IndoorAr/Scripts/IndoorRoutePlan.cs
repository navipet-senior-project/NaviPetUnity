using System;
using System.Collections.Generic;
using UnityEngine;

namespace IndoorAr
{
    public enum IndoorConnectorPreference { Automatic, Stairs, Elevator }

    /// <summary>
    /// Plans the walk to the door once per session (hallway, stairs or elevator) and answers, for each
    /// pose, which leg to show. Planning retries until it succeeds, after the user moves 0.5 m or changes
    /// floor; a step-free request with no elevator ends the session as unverified.
    /// </summary>
    public sealed class IndoorRoutePlan
    {
        public const string Stairs = "stairs";
        public const string Elevator = "elevator";
        const float RerouteM = .5f;

        readonly IndoorStairsLeg _stairs;
        readonly Dictionary<int, IndoorWalkGrid> _grids;
        readonly (int Floor, float Y)[] _floorHeights;
        readonly int _destinationFloor;
        readonly Func<string> _directory;
        readonly IndoorConnectorPreference _preference;
        readonly IndoorArPath.OffRouteTracker _offRoute = new IndoorArPath.OffRouteTracker();
        Vector3 _routeFrom;
        Vector3[] _pickerStairs;
        Vector3? _stairsEntry, _elevatorEntry;
        Vector3 _distanceFrom;
        bool _routeTried;
        bool _stairExitSnapped;
        bool _stairExitPressureConflict;
        Vector3[] _lastStairPoints;
        Vector3 _lastStairCamera;
        IndoorRouteProgress _lastStairProgress;

        public IndoorRoutePlan(IndoorStairsLeg stairs, Dictionary<int, IndoorWalkGrid> grids,
            (int Floor, float Y)[] floorHeights, string destinationFloor, Func<string> directory,
            IndoorConnectorPreference preference = IndoorConnectorPreference.Automatic)
        {
            _stairs = stairs;
            _grids = grids;
            _floorHeights = floorHeights;
            _destinationFloor = int.TryParse(destinationFloor, out var floor) ? floor : 0;
            _directory = directory;
            _preference = preference;
        }

        /// <summary>Walk grid of the door's floor; null when that floor has none.</summary>
        public IndoorWalkGrid DestinationGrid => _grids.GetValueOrDefault(_destinationFloor);
        /// <summary>Leg shown for the last pose, or null.</summary>
        public Vector3[] Route { get; private set; }
        /// <summary>Floor the last pose was routed on; 0 when unknown.</summary>
        public int Floor { get; private set; }
        /// <summary>Floor the plan was made on; 0 until a plan exists.</summary>
        public int StartFloor { get; private set; }
        public bool WrongFloor { get; private set; }
        public bool FloorUnknown { get; private set; }
        /// <summary><see cref="Stairs"/>, <see cref="Elevator"/>, or null for a same-floor walk.</summary>
        public string FloorChange { get; private set; }
        public float StairsApproachM { get; private set; } = float.NaN;
        public float ElevatorApproachM { get; private set; } = float.NaN;
        // About one car depth plus the lobby step: close enough that a pressure trend there is the ride itself.
        const float ElevatorReachM = 3f;
        internal bool AtElevator(Vector3 camera) => _elevatorEntry is { } entry
            && new Vector2(camera.x - entry.x, camera.z - entry.z).sqrMagnitude <= ElevatorReachM * ElevatorReachM;
        internal bool UsingStairs(Vector3 camera) => _pickerStairs != null && IndoorRouteProgress.Stairs(_pickerStairs, camera).OnStairs;
        internal IndoorRouteProgress StairProgress { get; private set; }
        internal int StairLandingFloor { get; private set; }
        internal bool StairExitReady { get; private set; }
        internal bool ManualStairExitConfirmed { get; private set; }
        internal string StairLandingDiagnostic { get; private set; }
        internal int PendingStairLandingFloor(Vector3 camera)
        {
            if (StairProgress.OnStairs && StairProgressAt(camera).OnStairs) return _destinationFloor;
            return !_stairExitSnapped && StairLandingFloor == _destinationFloor && StairsRoute.Points is { } points
                && IndoorStairsLeg.WithinLandingReach(camera, points[^1]) ? _destinationFloor : 0;
        }
        public IndoorStairsLeg.Route StairsRoute { get; private set; }
        public IndoorElevatorLeg ElevatorLeg { get; private set; }
        /// <summary>Directory marker of the stairs or elevator the plan leads to.</summary>
        public Vector3 ConnectorPosition { get; private set; }
        // Test seam: the same-floor hallway leg.
        internal Vector3[] Hallway { get; set; }

        internal void ConfirmStairLanding(bool manual)
        {
            StairLandingFloor = _destinationFloor;
            _stairExitSnapped = true;
            ManualStairExitConfirmed = manual;
        }

        public void Reset()
        {
            StairsRoute = default;
            _pickerStairs = null;
            _stairsEntry = _elevatorEntry = null;
            StairProgress = default;
            StairLandingFloor = 0;
            _stairExitSnapped = false;
            ManualStairExitConfirmed = false;
            _stairExitPressureConflict = false;
            StairExitReady = false;
            StairLandingDiagnostic = null;
            _lastStairPoints = null;
            _lastStairProgress = default;
            Route = null;
            Hallway = null;
            StartFloor = 0;
            _routeTried = false;
            FloorChange = null;
            Floor = 0;
            WrongFloor = false;
            FloorUnknown = false;
            ElevatorLeg = null;
            StairsApproachM = ElevatorApproachM = float.NaN;
        }

        /// <summary>Plans if still needed, then returns the leg to show for this pose (also kept in <see cref="Route"/>).</summary>
        public Vector3[] Update(IndoorArSession session, Vector3 cameraInMap, bool tracking = true) =>
            Update(session, cameraInMap, tracking, connectorPicked: false);

        internal Vector3[] Update(IndoorArSession session, Vector3 cameraInMap, bool tracking, bool connectorPicked,
            bool reportUnavailable = true)
        {
            Route = null;
            StairProgress = default;
            FloorChange = null;
            FloorUnknown = false;
            WrongFloor = false;
            StairLandingDiagnostic = null;
            StairExitReady = false;
            if (session.State != IndoorArState.Pinned || session.Request.LocalizeOnly) return null;

            var trackingStairs = tracking && StairsRoute.Points != null;
            var onLanding = false;
            var withinDestinationDrift = false;
            var poseFloor = 0;
            int currentFloor;
            if (trackingStairs)
            {
                currentFloor = StairLandingFloor > 0 ? StairLandingFloor : StartFloor;
                onLanding = _stairs.TryMatchLanding(StairsRoute.Stairwell, cameraInMap, out var floor, out var landing);
                poseFloor = session.PoseFloor(cameraInMap.y, _floorHeights);
                var destinationLanding = StairsRoute.Points[^1];
                // Allow low drift at the destination when pose height does not identify a different floor.
                withinDestinationDrift = (poseFloor <= 0 || poseFloor == _destinationFloor)
                    && IndoorStairsLeg.WithinLowLandingDrift(cameraInMap.y, destinationLanding.y);
                if (!onLanding && withinDestinationDrift && IndoorStairsLeg.WithinLandingReach(cameraInMap, destinationLanding))
                {
                    onLanding = true;
                    floor = _destinationFloor;
                    landing = destinationLanding;
                }
                var atExit = onLanding && floor == _destinationFloor;
                var pressureConflict = atExit && !_stairExitSnapped && session.ConnectorPressureConflictsWith(floor);
                if (onLanding && floor != currentFloor)
                {
                    // Keep any disagreement from before the landing fix re-anchors pressure.
                    _stairExitPressureConflict = pressureConflict;
                    currentFloor = StairLandingFloor = floor;
                    ManualStairExitConfirmed = false;
                    session.OnStairLanding(floor, landing);
                    StairLandingDiagnostic = IndoorArDiagnostics.StairLandingLine(floor, StairsRoute.Stairwell,
                        cameraInMap.y - IndoorRouteProgress.EyeHeightM - landing.y);
                }
                StairExitReady = atExit && !_stairExitSnapped && !_stairExitPressureConflict && !pressureConflict
                    && (poseFloor == floor || withinDestinationDrift) && !StairProgressAt(cameraInMap).OnStairs;
            }
            else currentFloor = session.CurrentFloor(cameraInMap.y, _floorHeights);
            var floorChanged = currentFloor != Floor;
            Floor = currentFloor;
            WrongFloor = session.IsWrongFloor(currentFloor);
            FloorUnknown = currentFloor == 0;

            if (tracking && WrongFloor && currentFloor == StartFloor
                && !connectorPicked && _preference == IndoorConnectorPreference.Automatic
                && _stairsEntry is { } stairsEntry && _elevatorEntry is { } elevatorEntry
                && (cameraInMap - _distanceFrom).sqrMagnitude >= RerouteM * RerouteM
                && !UsingStairs(cameraInMap) && !(AtElevator(cameraInMap) && session.FloorTrend != IndoorFloorTrend.None))
            {
                var approachGrid = _grids[currentFloor];
                if (approachGrid.TryCentredRoute(cameraInMap, stairsEntry, out var stairsPath))
                    StairsApproachM = IndoorWalkGrid.LengthM(stairsPath);
                if (approachGrid.TryCentredRoute(cameraInMap, elevatorEntry, out var elevatorPath))
                    ElevatorApproachM = IndoorWalkGrid.LengthM(elevatorPath);
                _distanceFrom = cameraInMap;
            }

            if (StartFloor == 0 && currentFloor > 0)
            {
                // Until a plan is possible, retry at a different walk-grid position or floor.
                var moved = new Vector2(cameraInMap.x - _routeFrom.x, cameraInMap.z - _routeFrom.z).magnitude;
                if (!_routeTried || floorChanged || moved >= RerouteM) Plan(session, cameraInMap, currentFloor, reportUnavailable);
            }

            if (WrongFloor) StairProgress = StairProgressAt(cameraInMap);
            if (StairProgress.HasTarget)
            {
                FloorChange = Stairs;
                FloorUnknown = false;
                WrongFloor = true;
                return Route = StairsRoute.Points;
            }

            // Keep the exit route through the same low drift after the user walks beyond landing reach.
            if (trackingStairs && !onLanding && poseFloor != currentFloor
                && !(StairLandingFloor == _destinationFloor && withinDestinationDrift
                    && session.CurrentFloor(cameraInMap.y, _floorHeights) == _destinationFloor))
                return null;
            var grid = _grids.GetValueOrDefault(currentFloor);
            if (grid == null || !grid.TryApproach(cameraInMap, out _)) return null;
            if (ElevatorLeg != null)
            {
                if (session.PoseFloor(cameraInMap.y, _floorHeights) != currentFloor) return null;
                Route = currentFloor == ElevatorLeg.To && !ElevatorLeg.AwaitingExit && Hallway != null
                    ? Hallway : ElevatorLeg.PathForFloor(currentFloor);
                if (Route != null && ElevatorLeg.AwaitingExit) FloorChange = Elevator;
                return Route;
            }

            if (currentFloor == StartFloor)
            {
                if (StairsRoute.Points != null) FloorChange = Stairs;
                return Route = StairsRoute.Approach ?? Hallway;
            }
            if (!WrongFloor) return Route = Hallway ?? StairsRoute.Exit;
            return null;
        }

        internal bool IsArrivalHallway(int trackedFloor) =>
            StartFloor > 0 && trackedFloor > 0 && trackedFloor == Floor && !WrongFloor
            && FloorChange == null && ElevatorLeg is not { AwaitingExit: true };

        internal void RebuildArrivalRoute(IndoorArSession session, Vector3 cameraInMap)
        {
            var door = session.Request.position;
            if (door != null && DestinationGrid is { } grid
                && grid.TryCentredRoute(cameraInMap, new Vector3(door.x, door.y, door.z), out var hallway))
                Hallway = hallway;
        }

        internal bool TryReplan(IndoorArSession session, Vector3 camera, IndoorConnectorPreference preference,
            out IndoorRoutePlan candidate)
        {
            candidate = new IndoorRoutePlan(_stairs, _grids, _floorHeights, session.Request.floor, _directory, preference);
            return candidate.Update(session, camera, tracking: true, connectorPicked: false, reportUnavailable: false) != null;
        }

        internal IndoorRoutePlan ReplanAfterDrift(IndoorArSession session, Vector3 camera, bool trackingOnFloor, double now)
        {
            if (StairLandingFloor > 0 && WrongFloor) return this;
            var hallway = trackingOnFloor && !StairProgress.HasTarget ? Route : null;
            if (!_offRoute.NeedsReplan(hallway, camera, now)) return this;
            if (!TryReplan(session, camera, _preference, out var candidate))
            {
                _offRoute.RetryAfterFailure(now);
                return this;
            }

            if (Floor == StartFloor || WrongFloor) return candidate;
            // Keep the completed connector and its arrival state while replacing the destination-floor walk.
            Route = Hallway = candidate.Route;
            return this;
        }

        internal IndoorRouteProgress StairProgressAt(Vector3 camera)
        {
            var points = StairsRoute.Points;
            if (points == null) return default;
            // OCR and the guidance update can ask about the same pose.
            if (!ReferenceEquals(points, _lastStairPoints) || !camera.Equals(_lastStairCamera))
            {
                _lastStairProgress = IndoorRouteProgress.Stairs(points, camera);
                _lastStairPoints = points;
                _lastStairCamera = camera;
            }
            return _lastStairProgress;
        }

        void Plan(IndoorArSession session, Vector3 cameraInMap, int currentFloor, bool reportUnavailable)
        {
            _routeFrom = cameraInMap;
            _routeTried = true;
            var door = session.Request.position;
            var destinationGrid = DestinationGrid;
            if (door != null && destinationGrid != null)
            {
                if (WrongFloor) PlanFloorChange(session, cameraInMap, currentFloor);
                else if (destinationGrid.TryCentredRoute(cameraInMap, new Vector3(door.x, door.y, door.z), out var hallway))
                    Hallway = hallway;
            }

            if (ElevatorLeg != null || StairsRoute.Points != null || Hallway != null) StartFloor = currentFloor;
            else if (reportUnavailable && session.Request.stepFree) session.OnStepFreeUnverified();
        }

        /// <summary>Shortest scan-grid route on the user's floor to a directory stairs or elevator marker.</summary>
        void PlanFloorChange(IndoorArSession session, Vector3 cameraInMap, int here)
        {
            var hereGrid = _grids.GetValueOrDefault(here);
            var door = session.Request.position;
            if (hereGrid == null) return;
            var directory = _directory();
            var destination = new Vector3(door.x, door.y, door.z);
            IndoorElevatorLeg.TryPlan(directory, here, _destinationFloor, cameraInMap, destination,
                hereGrid, DestinationGrid, out var elevator);
            IndoorStairsLeg.Route stairs = default;
            var stepFree = session.Request.stepFree;
            var hasStairs = !stepFree && _stairs != null && _stairs.TryPlan(here, _destinationFloor, cameraInMap,
                destination, hereGrid, DestinationGrid, out stairs);
            _pickerStairs = hasStairs ? stairs.Points : null;
            _stairsEntry = hasStairs ? stairs.Points[0] : (Vector3?)null;
            _elevatorEntry = elevator != null ? elevator.EntryMarker : (Vector3?)null;
            _distanceFrom = cameraInMap;
            StairsApproachM = hasStairs ? IndoorWalkGrid.LengthM(stairs.Approach) : float.NaN;
            ElevatorApproachM = elevator != null ? IndoorWalkGrid.LengthM(elevator.Approach) : float.NaN;

            var preference = stepFree ? IndoorConnectorPreference.Elevator : _preference;
            if (preference == IndoorConnectorPreference.Elevator
                || preference != IndoorConnectorPreference.Stairs && elevator != null
                    && (!hasStairs || ElevatorApproachM < StairsApproachM))
            {
                if (elevator == null) return;
                ElevatorLeg = elevator;
                FloorChange = Elevator;
                ConnectorPosition = elevator.EntryMarker;
                return;
            }

            if (!hasStairs) return;
            StairsRoute = stairs;
            FloorChange = Stairs;
            ConnectorPosition = TryStairsMarker(directory, here, stairs.Stairwell, out var marker) ? marker : stairs.Points[0];
        }

        /// <summary>Directory position of a stairwell's door on one floor.</summary>
        public static bool TryStairsMarker(string directory, int floor, string stairwell, out Vector3 position)
        {
            var id = "VECstairsF" + floor + stairwell;
            var marker = IndoorRoomIdentityMatcher.FloorConnectors(directory, floor).Find(c => c.Id == id);
            position = marker.PositionInMap;
            return marker.Id != null;
        }
    }
}
