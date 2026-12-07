using System;
using UnityEngine;

namespace IndoorAr
{
    internal struct IndoorGuidanceLeg
    {
        public Vector3[] Points;
        public float? StairsApproachM;
        public float? ElevatorApproachM;
        public IndoorWalkGrid Grid;
        public int Floor;
        public int StartFloor;
        public int StairLandingFloor;
        public bool FloorUnknown;
        public bool WrongFloor;
        public string FloorChange;
        public IndoorRouteProgress StairProgress;
        public string Connector;
        public bool AwaitingElevatorExit;
        public bool UsingStairs;
        public bool AtElevator;
        // The merged elevator pin sits between the two cars: anywhere in the lobby is "at the elevator" (#166).
        public bool InElevatorLobby => AwaitingElevatorExit && AtElevator;

        public IndoorGuidanceLeg(IndoorRoutePlan plan, IndoorWalkGrid grid) : this(plan, grid, null) { }

        public IndoorGuidanceLeg(IndoorRoutePlan plan, IndoorWalkGrid grid, Vector3? camera)
        {
            Points = plan.Route;
            UsingStairs = camera is { } onStairs && plan.UsingStairs(onStairs);
            AtElevator = camera is { } atElevator && plan.AtElevator(atElevator);
            StairsApproachM = plan.StairsApproachM;
            ElevatorApproachM = plan.ElevatorApproachM;
            Grid = grid;
            Floor = plan.Floor;
            StartFloor = plan.StartFloor;
            StairLandingFloor = plan.StairLandingFloor;
            FloorUnknown = plan.FloorUnknown;
            WrongFloor = plan.WrongFloor;
            FloorChange = plan.FloorChange;
            StairProgress = plan.StairProgress;
            Connector = plan.ElevatorLeg != null ? IndoorRoutePlan.Elevator
                : plan.StairsRoute.Points != null ? IndoorRoutePlan.Stairs : null;
            AwaitingElevatorExit = plan.ElevatorLeg is { AwaitingExit: true };
        }
    }

    /// <summary>Session and pose facts sampled before composing the guidance view.</summary>
    internal struct IndoorGuidanceFrame
    {
        public IndoorArState State;
        public string Destination;
        public int? Floor;
        int _currentFloor;
        public int CurrentFloor
        {
            get => State == IndoorArState.Pinned && Leg.Connector == IndoorRoutePlan.Stairs ? Leg.Floor : _currentFloor;
            set => _currentFloor = value;
        }
        public int PoseFloor;
        public IndoorFloorTrend FloorTrend;
        public bool LocalizeOnly;
        public bool StepFree;
        public bool HasDoor;
        public bool LocalizationFailed;
        public bool AuthFailed;
        public bool StepFreeUnavailable;
        public IndoorRoomLandmark SignRoom;
        public bool ArrivedBySign;
        public Vector3 Camera;
        public Vector3 Forward;
        public float PinnedForS;
        public IndoorGuidanceLeg Leg;
        public Vector3[] StoredStairExit;
        public bool CameraFrozen;
        public bool FloorBanner;
        public bool HasSignLocalizer;
        public bool ElevatorExitPending;
        public bool ElevatorExitOffline;
        public bool FindingWayAfterElevator;
        public int ElevatorBarometerFloor;
        public bool SignsCanPose;
        public bool ScanTooFast;
        /// <summary>The ribbon covers enough of the screen to guide on its own; the arrow then stays hidden.</summary>
        public bool PathVisible;

        public IndoorGuidanceFrame(IndoorArSession session, Vector3 camera, Vector3 forward, float pinnedForS, int currentFloor = 0)
        {
            this = default;
            State = session.State;
            Destination = LiveDoorHud.Destination(session.Request);
            Floor = int.TryParse(session.Request.floor, out var floor) ? floor : (int?)null;
            var evidenceFloor = session.EvidenceFloor;
            CurrentFloor = evidenceFloor > 0 ? evidenceFloor : currentFloor;
            FloorTrend = session.FloorTrend;
            LocalizeOnly = session.Request.LocalizeOnly;
            StepFree = session.Request.stepFree;
            HasDoor = session.Request.position != null;
            LocalizationFailed = session.LocalizationFailed;
            AuthFailed = LiveDoorHud.AuthFailed(session);
            StepFreeUnavailable = LiveDoorHud.StepFreeUnavailable(session);
            SignRoom = session.SignRoom;
            ArrivedBySign = session.ArrivedBySign;
            Camera = camera;
            Forward = forward;
            PinnedForS = pinnedForS;
        }
    }

    /// <summary>
    /// Maps the door-verifier session onto IndoorHudView.
    /// The guide arrow follows a route only with grid clearance from the camera; an obstructed route hides it.
    /// </summary>
    public static class LiveDoorHud
    {
        public const float LocationFoundHoldS = 1.5f;
        // Reach distance for advancing from a corner to the following waypoint.
        public const float RouteLookAheadM = 1f;
        public const string CameraFrozenTitle = "Camera stopped updating";
        public const string CameraFrozenDetail = "Close AR and open it again to restart.";

        public const string PointAtSignDetail = "Point camera at a room sign";
        public const string FindingWayTitle = "Step out of the elevator";
        public const string FindingWayDetail = "Finding your way…";
        public const string NoConnectionDetail = "No connection — reconnect to continue the route";

        internal static string ElevatorExitLabel(int floor) => $"I'm on Floor {floor}";

        internal static string SwitchConnectorLabel(IndoorConnectorPreference? preference) =>
            ConnectorName(preference) is { } name ? $"Use {name}" : null;

        internal static string ConnectorUnavailableDetail(IndoorConnectorPreference preference) =>
            $"No {ConnectorName(preference)} route from here";

        static string ConnectorName(IndoorConnectorPreference? preference) => preference switch
        {
            IndoorConnectorPreference.Stairs => IndoorRoutePlan.Stairs,
            IndoorConnectorPreference.Elevator => IndoorRoutePlan.Elevator,
            _ => null,
        };

        public static bool LocalizationFailed(IndoorArSession session) => session.LocalizationFailed;

        public static bool AuthFailed(IndoorArSession session) =>
            session.ErrorCode == IndoorArContract.MultisetAuth;

        public static bool StepFreeUnavailable(IndoorArSession session) =>
            session.ErrorCode == IndoorArContract.StepFreeUnverified;

        internal static IndoorHudView Compose(IndoorGuidanceFrame frame)
        {
            var leg = frame.Leg;
            var route = frame.CameraFrozen || frame.FindingWayAfterElevator ? null : leg.Points;
            var floor = route != null && leg.Floor > 0 ? leg.Floor : frame.CurrentFloor;
            var wrongFloor = leg.WrongFloor || floor > 0 && frame.Floor.HasValue && floor != frame.Floor.Value;
            var progress = default(IndoorRouteProgress);
            var cause = IndoorRouteBlockedCause.NoRoute;
            // On the wrong floor only a route to stairs or an elevator helps; one to the door would cross floors.
            if (frame.State == IndoorArState.Pinned && frame.HasDoor && route is { Length: >= 2 }
                && !frame.LocalizeOnly && !leg.FloorUnknown && wrongFloor == (leg.FloorChange != null))
            {
                if (leg.StairProgress.HasTarget) progress = leg.StairProgress;
                else if (leg.Grid != null)
                {
                    progress = IndoorRouteProgress.Hallway(route, frame.Camera, leg.Grid);
                    if (!progress.HasTarget)
                        cause = leg.Grid.IsWalkableAt(frame.Camera) ? IndoorRouteBlockedCause.NoClearLine : IndoorRouteBlockedCause.CameraCellBlocked;
                }
            }
            var showingStoredExit = false;
            if (!progress.HasTarget && frame.State == IndoorArState.Pinned && frame.HasDoor
                && !frame.CameraFrozen && !frame.FindingWayAfterElevator && !frame.LocalizeOnly
                && frame.StoredStairExit is { Length: >= 2 } exit && leg.Grid != null)
            {
                // Draw from the planned landing while the camera cannot supply a clear waypoint.
                progress = IndoorRouteProgress.Hallway(exit, exit[0], leg.Grid);
                if (progress.HasTarget)
                {
                    route = exit;
                    showingStoredExit = true;
                }
            }
            var following = progress.HasTarget;
            var routeBlocked = frame.State == IndoorArState.Pinned && !frame.LocalizeOnly && !following && !frame.CameraFrozen
                && !frame.FindingWayAfterElevator;
            // The lobby can include a car door outside the walkable grid.
            var inLobby = frame.State == IndoorArState.Pinned && !frame.CameraFrozen && !frame.FindingWayAfterElevator
                && leg.InElevatorLobby && leg.StartFloor > 0 && leg.Floor == leg.StartFloor
                && frame.PoseFloor == leg.StartFloor;
            // The ribbon carries the route; the arrow only steps in when the ribbon is out of view.
            var guideFromCamera = following && !inLobby && !showingStoredExit;
            var offRoute = guideFromCamera && !progress.HasDriftConnector && progress.OffRouteDistanceM > GuidanceCue.OffRouteM;
            var showArrow = guideFromCamera && !frame.PathVisible;
            var arrowYaw = guideFromCamera
                ? GuidanceCue.ArrowYawDegrees(frame.Forward, frame.Camera, offRoute || progress.HasDriftConnector ? progress.Foot : progress.NextTarget) : 0f;
            var view = new IndoorHudView
            {
                State = StateFor(frame),
                Destination = frame.Destination,
                CurrentFloor = frame.CurrentFloor,
                FloorTrend = frame.FloorTrend,
                Floor = frame.Floor.GetValueOrDefault(),
                ArrowYaw = arrowYaw,
                LocalizeOnly = frame.LocalizeOnly,
                StepFree = frame.StepFree,
                RoutePoints = route,
                StairsApproachM = leg.StairsApproachM ?? float.NaN,
                ElevatorApproachM = leg.ElevatorApproachM ?? float.NaN,
                WrongFloor = !frame.LocalizeOnly && frame.HasDoor && wrongFloor,
                FollowingRoute = following,
                ShowArrow = showArrow,
                OffRoute = offRoute,
                RouteBlocked = routeBlocked,
                RouteProgress = progress,
                RouteWaypointIndex = following ? progress.WaypointIndex : -1,
                RouteBlockedCause = routeBlocked ? cause : IndoorRouteBlockedCause.None,
                FloorChange = following ? leg.FloorChange : null,
                ConnectorUsed = leg.UsingStairs || leg.StairLandingFloor > 0 && leg.StairLandingFloor != leg.StartFloor
                    ? IndoorRoutePlan.Stairs
                    : inLobby || leg.Connector == IndoorRoutePlan.Elevator && frame.ElevatorBarometerFloor > 0
                        && frame.ElevatorBarometerFloor != leg.StartFloor
                    // A stairs plan has no elevator leg: moving pressure at the elevator door means a ride.
                    || leg.AtElevator && frame.FloorTrend != IndoorFloorTrend.None ? IndoorRoutePlan.Elevator : null,
                DistanceM = following && !showingStoredExit ? progress.RemainingDistanceM : double.NaN,
                ShowRetry = frame.LocalizationFailed,
            };
            view.PinLabel = view.FloorChange == null ? view.Destination
                : (view.FloorChange == IndoorRoutePlan.Stairs ? "Stairs" : "Elevator") + " · to Floor " + view.Floor
                    + " · " + IndoorHudText.DistanceLabel(view.DistanceM);
            SetText(frame, view, inLobby);
            return view;
        }

        static void SetText(IndoorGuidanceFrame frame, IndoorHudView view, bool inLobby)
        {
            var title = frame.CameraFrozen ? CameraFrozenTitle : frame.StepFreeUnavailable ? "Step-free route unavailable"
                : frame.AuthFailed ? "AR sign-in failed" : view.RouteBlocked ? "Route unavailable" : null;
            var detail = frame.CameraFrozen ? CameraFrozenDetail
                : frame.StepFreeUnavailable ? "A step-free route to this destination cannot be confirmed."
                : frame.Leg.FloorUnknown && frame.State == IndoorArState.Pinned ? "Your floor could not be confirmed."
                : view.RouteBlocked ? "No clear hallway route from your position."
                : frame.ArrivedBySign ? "Found the " + RoomLabel(frame.SignRoom.Id) + " sign · Floor " + frame.SignRoom.Floor
                : frame.AuthFailed ? "The session could not use the AR token." : null;
            if (frame.CameraFrozen || frame.StepFreeUnavailable || frame.AuthFailed
                || view.State == IndoorHudState.Arrived)
            {
                IndoorHudText.Apply(view, title, detail, frame.FloorBanner);
                return;
            }
            var slowScan = view.State == IndoorHudState.Scanning && frame.ScanTooFast;
            var elevatorFloor = frame.ElevatorBarometerFloor;
            var atDeparture = elevatorFloor > 0 && elevatorFloor == frame.Leg.StartFloor;
            if (!frame.LocalizationFailed && elevatorFloor > 0 && !atDeparture && elevatorFloor != view.Floor)
            {
                title = "Wrong floor";
                detail = IndoorHudText.WrongElevatorFloorLine(elevatorFloor, view.Floor);
            }
            else if (frame.FindingWayAfterElevator)
            {
                title = FindingWayTitle;
                detail = FindingWayDetail;
            }
            else if (view.State == IndoorHudState.Scanning)
            {
                if (view.WrongFloor) detail = view.Destination + " is on Floor " + view.Floor;
                if (frame.HasSignLocalizer && frame.SignRoom == null) detail ??= "Point the camera at room signs as you walk";
                if (slowScan) title = detail = null;
            }
            else if (frame.ElevatorExitPending && !frame.LocalizationFailed && !atDeparture)
            {
                title = "Finding your position";
                detail = frame.SignsCanPose ? PointAtSignDetail
                    : frame.ElevatorExitOffline ? NoConnectionDetail : "Move your phone slowly across the hallway";
            }
            else if (inLobby)
            {
                title = "Take the elevator";
                if (!view.FollowingRoute) detail = "Next: take the elevator to Floor " + view.Floor;
            }
            else if (NeedsRouteInstruction(frame))
            {
                var leg = frame.Leg;
                var continuing = leg.Connector == null
                    || leg.Connector == IndoorRoutePlan.Elevator && !leg.AwaitingElevatorExit
                    || leg.Connector == IndoorRoutePlan.Stairs && leg.Floor == view.Floor;
                var instruction = continuing ? "Continue to " + view.Destination
                    : "Go " + (view.Floor > leg.StartFloor ? "up" : "down") + " to Floor " + view.Floor;
                title = frame.LocalizationFailed ? null : instruction;
                detail = frame.LocalizationFailed ? "Point at a room sign · " + instruction
                    : continuing ? "Point at a room sign to recover your position"
                    : leg.Connector == IndoorRoutePlan.Stairs ? "Follow stairs" : "Take the elevator";
            }
            else if (frame.LocalizationFailed)
                title = "Still looking for your position";
            int? stairLandingFloor = frame.State == IndoorArState.Pinned && frame.Leg.Connector == IndoorRoutePlan.Stairs
                ? frame.Leg.StairLandingFloor : null;
            IndoorHudText.Apply(view, title, detail, frame.FloorBanner, slowScan, stairLandingFloor);
        }

        static bool NeedsRouteInstruction(IndoorGuidanceFrame frame) => frame.Leg.StartFloor > 0 && !frame.CameraFrozen
            && (frame.State == IndoorArState.Localizing || frame.Leg.AwaitingElevatorExit && frame.Leg.Points == null);

        public static string Destination(IndoorArRequest request)
        {
            var label = string.IsNullOrEmpty(request.room) ? request.doorKey : request.room;
            return RoomLabel(label);
        }

        /// <summary>"119", "VEC119", and "VEC 119" all show the searched label "VEC 119".</summary>
        public static string RoomLabel(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return raw;
            var trimmed = raw.Trim();
            if (trimmed.StartsWith("VEC", StringComparison.OrdinalIgnoreCase))
            {
                var body = trimmed.Substring(3).TrimStart();
                if (Digits(body)) return "VEC " + body;
                return trimmed;
            }
            return "VEC " + trimmed;
        }

        static bool Digits(string value)
        {
            if (value.Length == 0) return false;
            foreach (var c in value)
                if (c < '0' || c > '9') return false;
            return true;
        }

        static IndoorHudState StateFor(IndoorGuidanceFrame frame)
        {
            if (frame.CameraFrozen) return IndoorHudState.Localized;
            if (frame.StepFreeUnavailable) return IndoorHudState.NotFound;
            if (frame.State == IndoorArState.Arrived) return IndoorHudState.Arrived;
            if (frame.FindingWayAfterElevator) return IndoorHudState.NotFound;
            if (NeedsRouteInstruction(frame))
            {
                // A normal ride uses guidance lines, which yield to the pet when it is present.
                if (frame.Leg.AwaitingElevatorExit && !frame.AuthFailed && !frame.LocalizationFailed)
                    return IndoorHudState.Localized;
                return IndoorHudState.NotFound;
            }
            if (frame.State == IndoorArState.Pinned)
                return frame.Leg.FloorUnknown || frame.LocalizeOnly || frame.PinnedForS < LocationFoundHoldS
                    ? IndoorHudState.Localized : IndoorHudState.Straight;
            if (frame.LocalizationFailed || frame.AuthFailed) return IndoorHudState.NotFound;
            return IndoorHudState.Scanning;
        }
    }

    /// <summary>The "You're on Floor N" banner: shown for ShowS after the known floor changes, not for the first one.</summary>
    internal sealed class IndoorFloorBanner
    {
        public const float ShowS = 2f;
        int _floor;
        float _left;

        /// <param name="floor">The floor the HUD shows; 0 (unknown or between floors) keeps the last one.</param>
        public bool Update(int floor, float dt)
        {
            _left = Mathf.Max(0f, _left - dt);
            if (floor > 0 && floor != _floor)
            {
                if (_floor > 0) _left = ShowS;
                _floor = floor;
            }
            return _left > 0f;
        }
    }

    public static class GuidanceCue
    {
        public const float LookAheadDegrees = 20f;
        // Off route only changes the HUD wording; the arrow still follows the ribbon's visibility.
        public const float OffRouteM = .5f;
        // shortcut: not measured in the VEC hallway; raise only if a slow scan still times out.
        public const float SlowScanMetersPerSecond = 0.75f;
        public const float SlowScanDegreesPerSecond = 45f;
        public const float SlowScanHoldS = 1f;

        /// <summary>Seconds the slow-scan reminder stays up: restarts on every too-fast frame, then counts down.</summary>
        public static float HoldSlowScan(float remaining, bool tooFast, float deltaSeconds) =>
            tooFast ? SlowScanHoldS : Mathf.Max(0f, remaining - deltaSeconds);

        /// <summary>Signed degrees from horizontal camera forward to the waypoint. 0 is ahead, positive is right.</summary>
        public static float ArrowYawDegrees(Vector3 cameraForward, Vector3 cameraPosition, Vector3 waypoint)
        {
            var forward = cameraForward;
            forward.y = 0f;
            var to = waypoint - cameraPosition;
            to.y = 0f;
            if (forward.sqrMagnitude < 1e-8f || to.sqrMagnitude < 1e-8f) return 0f;
            return Vector3.SignedAngle(forward, to, Vector3.up);
        }

        /// <summary>UI z rotation for an arrow that points up at yaw 0. Positive yaw (right) is clockwise.</summary>
        public static float ArrowScreenRotation(float yawDegrees) => -yawDegrees;

        public static bool FacingWaypoint(float yawDegrees) =>
            Mathf.Abs(Mathf.DeltaAngle(0f, yawDegrees)) <= LookAheadDegrees;

        public static bool ScanTooFast(float movedMeters, float turnedDegrees, float deltaSeconds)
        {
            if (deltaSeconds <= 0f) return false;
            return movedMeters / deltaSeconds > SlowScanMetersPerSecond
                || Mathf.Abs(turnedDegrees) / deltaSeconds > SlowScanDegreesPerSecond;
        }
    }
}
