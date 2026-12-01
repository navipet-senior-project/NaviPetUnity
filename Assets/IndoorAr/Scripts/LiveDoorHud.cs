using System;
using UnityEngine;

namespace IndoorAr
{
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

        /// <param name="route">Hallway or stair waypoints in the MapSet frame, or null for none.</param>
        /// <param name="floorChange">"stairs" or "elevator" while following a connector to another floor.</param>
        /// <param name="stairWaypoint">Next authored waypoint while on the stairs, or -1 while using a walk grid.</param>
        /// <param name="cameraFrozen">The camera pose has stopped following the phone.</param>
        public static IndoorHudView Compose(IndoorArSession session, Vector3 cameraInMap, Vector3 cameraForwardInMap,
            float pinnedForS, Vector3[] route = null, string floorChange = null, bool floorUnknown = false,
            bool wrongFloorEvidence = false, IndoorWalkGrid routeGrid = null, int currentFloor = 0, bool cameraFrozen = false, int stairWaypoint = -1, int routeFloor = 0)
        {
            var request = session.Request;
            var door = request.position;
            if (cameraFrozen) route = null;
            var target = Vector3.zero;
            var origin = Vector3.zero;
            var floorEstimate = session.EvidenceFloor;
            if (floorEstimate <= 0) floorEstimate = currentFloor;
            var wrongFloor = wrongFloorEvidence || session.IsWrongFloor(route != null && routeFloor > 0 ? routeFloor : floorEstimate);
            var waypointIndex = -1;
            var cause = IndoorRouteBlockedCause.NoRoute;
            // On the wrong floor only a route to stairs or an elevator helps; one to the door would cross floors.
            if (session.State != IndoorArState.Pinned || door == null || route == null || route.Length < 2 || request.LocalizeOnly || floorUnknown
                || wrongFloor != (floorChange != null)) route = null;
            else if (floorChange == "stairs" && stairWaypoint >= 1 && stairWaypoint < route.Length)
            {
                waypointIndex = stairWaypoint;
                origin = route[waypointIndex - 1];
                target = route[waypointIndex];
            }
            else if (routeGrid == null) route = null;
            else if (!routeGrid.TryNextWaypoint(route, cameraInMap, RouteLookAheadM, out target, out waypointIndex, out origin))
            {
                route = null;
                cause = routeGrid.IsWalkableAt(cameraInMap) ? IndoorRouteBlockedCause.NoClearLine : IndoorRouteBlockedCause.CameraCellBlocked;
            }
            var routeBlocked = session.State == IndoorArState.Pinned && !request.LocalizeOnly && route == null && !cameraFrozen;
            var authFailed = AuthFailed(session);
            var stepFreeUnavailable = StepFreeUnavailable(session);
            // The ribbon carries the route; the arrow only reminds an off-path or turned-away walker.
            var offRoute = route != null && !GuidanceCue.OnRoute(cameraInMap, route);
            var showArrow = route != null && GuidanceCue.ArrowNeeded(cameraInMap, cameraForwardInMap, route, origin, target);
            var arrowTarget = offRoute ? GuidanceCue.NearestPointOnRoute(cameraInMap, route) : target;
            var view = new IndoorHudView
            {
                State = cameraFrozen ? IndoorHudState.Localized : stepFreeUnavailable ? IndoorHudState.NotFound
                    : floorUnknown && session.State == IndoorArState.Pinned ? IndoorHudState.Localized : StateFor(session, pinnedForS),
                Destination = Destination(request),
                CurrentFloor = floorEstimate,
                FloorTrend = session.FloorTrend,
                Floor = int.TryParse(request.floor, out var floor) ? floor : 0,
                ArrowYaw = route == null ? 0f : GuidanceCue.ArrowYawDegrees(cameraForwardInMap, cameraInMap, arrowTarget),
                LocalizeOnly = request.LocalizeOnly,
                WrongFloor = !request.LocalizeOnly && door != null && wrongFloor,
                FollowingRoute = route != null,
                ShowArrow = showArrow,
                OffRoute = offRoute,
                RouteBlocked = routeBlocked,
                RouteStart = origin,
                RouteWaypointIndex = route == null ? -1 : waypointIndex,
                RouteBlockedCause = routeBlocked ? cause : IndoorRouteBlockedCause.None,
                FloorChange = route == null ? null : floorChange,
                DistanceM = route == null ? double.NaN : IndoorWalkGrid.LengthM(route),
                TitleOverride = cameraFrozen ? CameraFrozenTitle : stepFreeUnavailable ? "Step-free route unavailable"
                    : authFailed ? "AR sign-in failed" : routeBlocked ? "Route unavailable" : null,
                DetailOverride = cameraFrozen ? CameraFrozenDetail
                    : stepFreeUnavailable ? "A step-free route to this destination cannot be confirmed."
                    : floorUnknown && session.State == IndoorArState.Pinned ? "Your floor could not be confirmed."
                    : routeBlocked ? "No clear hallway route from your position."
                    : session.ArrivedBySign ? "Found the " + RoomLabel(session.SignRoom.Id) + " sign · Floor " + session.SignRoom.Floor
                    : authFailed ? "The session could not use the AR token." : null,
            };
            if (view.State == IndoorHudState.Scanning && session.AwaitingSign) view.TitleOverride = LookAtSignsTitle;
            if (view.State == IndoorHudState.Scanning && view.WrongFloor)
                view.DetailOverride = view.Destination + " is on Floor " + view.Floor;
            return view;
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

        static IndoorHudState StateFor(IndoorArSession session, float pinnedForS)
        {
            if (session.State == IndoorArState.Arrived) return IndoorHudState.Arrived;
            if (session.State == IndoorArState.Pinned)
                return session.Request.LocalizeOnly || pinnedForS < LocationFoundHoldS ? IndoorHudState.Localized : IndoorHudState.Straight;
            if (LocalizationFailed(session) || AuthFailed(session)) return IndoorHudState.NotFound;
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

        static Vector3 ClosestPointOnSegment(Vector3 position, Vector3 start, Vector3 end)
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
