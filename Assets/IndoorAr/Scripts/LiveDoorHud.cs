using System;
using UnityEngine;

namespace IndoorAr
{
    internal struct IndoorGuidanceLeg
    {
        public Vector3[] Points;
        public IndoorWalkGrid Grid;
        public int Floor;
        public int StartFloor;
        public bool FloorUnknown;
        public bool WrongFloor;
        public string FloorChange;
        public int StairWaypoint;
        public string Connector;
        public bool AwaitingElevatorExit;

        public IndoorGuidanceLeg(IndoorRoutePlan plan, IndoorWalkGrid grid)
        {
            Points = plan.Route;
            Grid = grid;
            Floor = plan.Floor;
            StartFloor = plan.StartFloor;
            FloorUnknown = plan.FloorUnknown;
            WrongFloor = plan.WrongFloor;
            FloorChange = plan.FloorChange;
            StairWaypoint = plan.StairWaypoint;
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
        public int CurrentFloor;
        public IndoorFloorTrend FloorTrend;
        public bool LocalizeOnly;
        public bool HasDoor;
        public bool AwaitingSign;
        public bool LocalizationFailed;
        public bool AuthFailed;
        public bool StepFreeUnavailable;
        public IndoorRoomLandmark SignRoom;
        public bool ArrivedBySign;
        public Vector3 Camera;
        public Vector3 Forward;
        public float PinnedForS;
        public IndoorGuidanceLeg Leg;
        public bool CameraFrozen;
        public bool FloorBanner;
        public bool HasSignLocalizer;
        public bool ScanTooFast;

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
            HasDoor = session.Request.position != null;
            AwaitingSign = session.AwaitingSign;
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

        public const string LookAtSignsTitle = "Look around at room signs";

        public static bool LocalizationFailed(IndoorArSession session) => session.LocalizationFailed;

        public static bool AuthFailed(IndoorArSession session) =>
            session.State == IndoorArState.Done
            && session.ResultJson != null
            && session.ResultJson.Contains("\"errorCode\":\"MULTISET_AUTH\"");

        public static bool StepFreeUnavailable(IndoorArSession session) =>
            session.State == IndoorArState.Done && session.ResultJson != null
            && session.ResultJson.Contains("\"errorCode\":\"STEP_FREE_UNVERIFIED\"");

        internal static IndoorHudView Compose(IndoorGuidanceFrame frame)
        {
            var leg = frame.Leg;
            var route = frame.CameraFrozen ? null : leg.Points;
            var floor = route != null && leg.Floor > 0 ? leg.Floor : frame.CurrentFloor;
            var wrongFloor = leg.WrongFloor || floor > 0 && frame.Floor.HasValue && floor != frame.Floor.Value;
            var target = Vector3.zero;
            var origin = Vector3.zero;
            var waypointIndex = -1;
            var onStairs = route != null && leg.FloorChange == IndoorRoutePlan.Stairs
                && leg.StairWaypoint >= 1 && leg.StairWaypoint < route.Length;
            var cause = IndoorRouteBlockedCause.NoRoute;
            // On the wrong floor only a route to stairs or an elevator helps; one to the door would cross floors.
            if (frame.State != IndoorArState.Pinned || !frame.HasDoor || route == null || route.Length < 2
                || frame.LocalizeOnly || leg.FloorUnknown || wrongFloor != (leg.FloorChange != null)) route = null;
            else if (onStairs)
            {
                waypointIndex = leg.StairWaypoint;
                origin = route[waypointIndex - 1];
                target = route[waypointIndex];
            }
            else if (leg.Grid == null) route = null;
            else if (!leg.Grid.TryNextWaypoint(route, frame.Camera, RouteLookAheadM, out target, out waypointIndex, out origin))
            {
                route = null;
                cause = leg.Grid.IsWalkableAt(frame.Camera) ? IndoorRouteBlockedCause.NoClearLine : IndoorRouteBlockedCause.CameraCellBlocked;
            }
            var routeBlocked = frame.State == IndoorArState.Pinned && !frame.LocalizeOnly && route == null && !frame.CameraFrozen;
            // The ribbon carries the route; the arrow only reminds an off-path or turned-away walker.
            var offRoute = route != null && !GuidanceCue.OnRoute(frame.Camera, route);
            var showArrow = GuidanceCue.ArrowNeeded(frame.Camera, frame.Forward, route, origin, target);
            var arrowTarget = offRoute ? GuidanceCue.NearestPointOnRoute(frame.Camera, route) : target;
            var view = new IndoorHudView
            {
                State = StateFor(frame),
                Destination = frame.Destination,
                CurrentFloor = frame.CurrentFloor,
                FloorTrend = frame.FloorTrend,
                Floor = frame.Floor.GetValueOrDefault(),
                ArrowYaw = route == null ? 0f : GuidanceCue.ArrowYawDegrees(frame.Forward, frame.Camera, arrowTarget),
                LocalizeOnly = frame.LocalizeOnly,
                WrongFloor = !frame.LocalizeOnly && frame.HasDoor && wrongFloor,
                FollowingRoute = route != null,
                ShowArrow = showArrow,
                OffRoute = offRoute,
                RouteBlocked = routeBlocked,
                RouteWaypointIndex = waypointIndex,
                RouteBlockedCause = routeBlocked ? cause : IndoorRouteBlockedCause.None,
                FloorChange = route == null ? null : leg.FloorChange,
                DistanceM = route == null ? double.NaN : RemainingDistanceM(route, frame.Camera,
                    onStairs ? waypointIndex : IndoorWalkGrid.FirstAhead(route, frame.Camera)),
            };
            view.PinLabel = view.FloorChange == null ? view.Destination
                : (view.FloorChange == IndoorRoutePlan.Stairs ? "Stairs" : "Elevator") + " · to Floor " + view.Floor
                    + " · " + IndoorHudText.DistanceLabel(view.DistanceM);
            SetText(frame, view);
            return view;
        }

        static void SetText(IndoorGuidanceFrame frame, IndoorHudView view)
        {
            var title = frame.CameraFrozen ? CameraFrozenTitle : frame.StepFreeUnavailable ? "Step-free route unavailable"
                : frame.AuthFailed ? "AR sign-in failed" : view.RouteBlocked ? "Route unavailable" : null;
            var detail = frame.CameraFrozen ? CameraFrozenDetail
                : frame.StepFreeUnavailable ? "A step-free route to this destination cannot be confirmed."
                : frame.Leg.FloorUnknown && frame.State == IndoorArState.Pinned ? "Your floor could not be confirmed."
                : view.RouteBlocked ? "No clear hallway route from your position."
                : frame.ArrivedBySign ? "Found the " + RoomLabel(frame.SignRoom.Id) + " sign · Floor " + frame.SignRoom.Floor
                : frame.AuthFailed ? "The session could not use the AR token." : null;
            var slowScan = view.State == IndoorHudState.Scanning && frame.ScanTooFast;
            if (view.State == IndoorHudState.Scanning)
            {
                if (frame.AwaitingSign) title = LookAtSignsTitle;
                if (view.WrongFloor) detail = view.Destination + " is on Floor " + view.Floor;
                if (frame.HasSignLocalizer && frame.SignRoom == null) detail ??= "Point the camera at room signs as you walk";
                if (slowScan && !frame.AwaitingSign) title = detail = null;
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
            IndoorHudText.Apply(view, title, detail, frame.FloorBanner, slowScan);
        }

        static bool NeedsRouteInstruction(IndoorGuidanceFrame frame) => frame.Leg.StartFloor > 0 && !frame.CameraFrozen
            && (frame.State == IndoorArState.Localizing || frame.Leg.AwaitingElevatorExit && frame.Leg.Points == null);

        static float RemainingDistanceM(Vector3[] route, Vector3 camera, int next)
        {
            // The arrow can look past a corner before the walker reaches it.
            var foot = GuidanceCue.ClosestPointOnSegment(camera, route[next - 1], route[next]);
            var remaining = new Vector2(route[next].x - foot.x, route[next].z - foot.z).magnitude;
            for (var i = next + 1; i < route.Length; i++)
                remaining += new Vector2(route[i].x - route[i - 1].x, route[i].z - route[i - 1].z).magnitude;
            return remaining;
        }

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
            if (frame.StepFreeUnavailable || NeedsRouteInstruction(frame)) return IndoorHudState.NotFound;
            if (frame.State == IndoorArState.Arrived) return IndoorHudState.Arrived;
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
        // The ribbon is the guide. The arrow only returns as a reminder.
        public const float OffRouteM = .5f;
        public const float FacingAwayDegrees = 60f;
        // shortcut: not measured in the VEC hallway; raise only if a slow scan still times out.
        public const float SlowScanMetersPerSecond = 0.75f;
        public const float SlowScanDegreesPerSecond = 45f;
        public const float SlowScanHoldS = 1f;

        /// <summary>Horizontal distance from a position to the nearest point on the route.</summary>
        public static float DistanceToRoute(Vector3 position, Vector3[] route)
        {
            if (route == null || route.Length < 2) return 0f;
            var best = float.PositiveInfinity;
            for (var i = 1; i < route.Length; i++)
                best = Mathf.Min(best, DistanceToSegment(position, route[i - 1], route[i]));
            return float.IsInfinity(best) ? 0f : best;
        }

        /// <summary>The point on the route nearest the position, used as the arrow's way back.</summary>
        public static Vector3 NearestPointOnRoute(Vector3 position, Vector3[] route)
        {
            if (route == null || route.Length == 0) return position;
            if (route.Length == 1) return route[0];
            var best = route[0];
            var bestSq = float.PositiveInfinity;
            for (var i = 1; i < route.Length; i++)
            {
                var point = ClosestPointOnSegment(position, route[i - 1], route[i]);
                var distanceSq = (new Vector3(point.x - position.x, 0f, point.z - position.z)).sqrMagnitude;
                if (distanceSq >= bestSq) continue;
                bestSq = distanceSq;
                best = point;
            }
            return best;
        }

        public static bool OnRoute(Vector3 position, Vector3[] route) =>
            DistanceToRoute(position, route) <= OffRouteM;

        /// <summary>The walker is still roughly looking along the hallway leg they are on.</summary>
        public static bool FacingAlongRoute(Vector3 cameraForward, Vector3 legStart, Vector3 legEnd) =>
            Mathf.Abs(ArrowYawDegrees(cameraForward, legStart, legEnd)) <= FacingAwayDegrees + 1e-3f;

        /// <summary>Off the path or turned away from it: the only times the reminder arrow shows.</summary>
        public static bool ArrowNeeded(Vector3 cameraPosition, Vector3 cameraForward, Vector3[] route,
            Vector3 legStart, Vector3 legEnd)
        {
            if (route == null || route.Length < 2) return false;
            return !OnRoute(cameraPosition, route) || !FacingAlongRoute(cameraForward, legStart, legEnd);
        }

        static float DistanceToSegment(Vector3 position, Vector3 start, Vector3 end)
        {
            var point = ClosestPointOnSegment(position, start, end);
            return new Vector2(point.x - position.x, point.z - position.z).magnitude;
        }

        internal static Vector3 ClosestPointOnSegment(Vector3 position, Vector3 start, Vector3 end)
        {
            var p = new Vector2(position.x, position.z);
            var a = new Vector2(start.x, start.z);
            var ab = new Vector2(end.x - start.x, end.z - start.z);
            var t = ab.sqrMagnitude > 1e-8f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude) : 0f;
            return new Vector3(a.x + ab.x * t, position.y, a.y + ab.y * t);
        }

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
