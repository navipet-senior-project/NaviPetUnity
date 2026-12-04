using UnityEngine;

namespace IndoorAr
{
    /// <summary>One pose projected onto the route, with the target that guidance can use from that pose.</summary>
    internal readonly struct IndoorRouteProgress
    {
        internal const float EyeHeightM = 1.6f;
        internal const float StairReachM = 1.1f;
        const float LandingReachM = .35f;

        public readonly Vector3[] Points;
        public readonly int LegEndIndex;
        public readonly Vector3 Foot;
        public readonly float OffRouteDistanceM;
        public readonly float RemainingDistanceM;
        public readonly bool HasDriftConnector;
        public readonly bool OnStairs;
        public readonly int WaypointIndex;
        public readonly Vector3 ArrowOrigin;

        public bool HasTarget => WaypointIndex > 0;
        public Vector3 NextTarget => Points[WaypointIndex];

        IndoorRouteProgress(Vector3[] points, int legEnd, Vector3 foot, Vector3 camera, bool hasDriftConnector,
            bool onStairs, int waypoint, Vector3 arrowOrigin)
        {
            Points = points;
            LegEndIndex = legEnd;
            Foot = foot;
            OffRouteDistanceM = HorizontalDistanceM(camera, foot);
            HasDriftConnector = hasDriftConnector;
            OnStairs = onStairs;
            WaypointIndex = waypoint;
            ArrowOrigin = arrowOrigin;

            RemainingDistanceM = HorizontalDistanceM(foot, points[legEnd]);
            for (var i = legEnd + 1; i < points.Length; i++)
                RemainingDistanceM += HorizontalDistanceM(points[i - 1], points[i]);
        }

        public static IndoorRouteProgress Hallway(Vector3[] points, Vector3 camera, IndoorWalkGrid grid = null,
            float lookAhead = LiveDoorHud.RouteLookAheadM)
        {
            var origin = camera;
            if (grid != null && !grid.IsWalkableAt(camera) && !grid.TryApproach(camera, out origin)) return default;
            var legEnd = IndoorArPath.Project(points, camera, false, float.PositiveInfinity, out var foot, out _);
            if (legEnd == 0) return default;
            var connector = IndoorArPath.CanConnect(camera, foot, HorizontalDistanceM(camera, foot), grid);
            if (!connector && grid != null && !grid.LineIsClear(origin, points[legEnd])) return default;

            var waypoint = legEnd;
            if (grid != null && legEnd < points.Length - 1 && HorizontalDistanceM(camera, points[legEnd]) <= lookAhead
                && grid.LineIsClear(origin, points[legEnd + 1])) waypoint++;
            return new IndoorRouteProgress(points, legEnd, foot, camera, connector, false, waypoint, origin);
        }

        public static IndoorRouteProgress Stairs(Vector3[] points, Vector3 camera)
        {
            // Match at foot height so stacked or parallel flights do not steal progress.
            var feet = camera - Vector3.up * EyeHeightM;
            var legEnd = IndoorArPath.Project(points, feet, true, StairReachM, out var foot, out var along);
            if (legEnd == 0) return default;

            var last = points.Length - 1;
            if (legEnd == 1 && along <= 0f && HorizontalDistanceM(feet, points[0]) > LandingReachM
                || legEnd == last && (along >= 1f || HorizontalDistanceM(feet, points[last]) < LandingReachM)) return default;

            var waypoint = along > .9f && legEnd < last ? legEnd + 1 : legEnd;
            return new IndoorRouteProgress(points, legEnd, foot, camera, false, true, waypoint, points[waypoint - 1]);
        }

        static float HorizontalDistanceM(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;
    }
}
