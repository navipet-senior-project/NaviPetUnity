using UnityEngine;

namespace IndoorAr
{
    /// <summary>One pose projected onto the route, with the target that guidance can use from that pose.</summary>
    internal readonly struct IndoorRouteProgress
    {
        internal const float EyeHeightM = 1.6f;
        const float StairReachM = 1.1f;
        const float LandingReachM = .35f;

        public readonly Vector3[] Points;
        public readonly int LegEndIndex;
        public readonly Vector3 Foot;
        public readonly float OffRouteDistanceM;
        public readonly float RemainingDistanceM;
        public readonly bool WithinLeg;
        public readonly bool OnStairs;
        public readonly int WaypointIndex;
        public readonly Vector3 ArrowOrigin;

        public bool HasTarget => WaypointIndex > 0;
        public Vector3 NextTarget => Points[WaypointIndex];

        IndoorRouteProgress(Vector3[] points, int legEnd, Vector3 foot, Vector3 camera, float along,
            bool onStairs, int waypoint, Vector3 arrowOrigin)
        {
            Points = points;
            LegEndIndex = legEnd;
            Foot = foot;
            OffRouteDistanceM = HorizontalDistanceM(camera, foot);
            WithinLeg = along is >= 0f and <= 1f;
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
            var legEnd = Project(points, camera, false, out var foot, out var along);
            if (legEnd == 0 || grid != null && !grid.LineIsClear(origin, points[legEnd])) return default;

            var waypoint = legEnd;
            if (grid != null && legEnd < points.Length - 1 && HorizontalDistanceM(camera, points[legEnd]) <= lookAhead
                && grid.LineIsClear(origin, points[legEnd + 1])) waypoint++;
            return new IndoorRouteProgress(points, legEnd, foot, camera, along, false, waypoint, origin);
        }

        public static IndoorRouteProgress Stairs(Vector3[] points, Vector3 camera)
        {
            // Match at foot height so stacked or parallel flights do not steal progress.
            var feet = camera - Vector3.up * EyeHeightM;
            var legEnd = Project(points, feet, true, out var foot, out var along);
            if (legEnd == 0) return default;

            var last = points.Length - 1;
            if (legEnd == 1 && along <= 0f && HorizontalDistanceM(feet, points[0]) > LandingReachM
                || legEnd == last && (along >= 1f || HorizontalDistanceM(feet, points[last]) < LandingReachM)) return default;

            var waypoint = along > .9f && legEnd < last ? legEnd + 1 : legEnd;
            return new IndoorRouteProgress(points, legEnd, foot, camera, along, true, waypoint, points[waypoint - 1]);
        }

        static int Project(Vector3[] points, Vector3 position, bool onStairs, out Vector3 foot, out float along)
        {
            foot = default;
            along = 0f;
            if (points == null || points.Length < 2 || !float.IsFinite(position.x)
                || !float.IsFinite(position.y) || !float.IsFinite(position.z)) return 0;

            if (!onStairs) position.y = 0f;
            var legEnd = 0;
            var best = onStairs ? StairReachM * StairReachM : float.PositiveInfinity;
            for (var i = 1; i < points.Length; i++)
            {
                var start = points[i - 1];
                var end = points[i];
                if (!onStairs) start.y = end.y = 0f;
                var segment = end - start;
                var lengthSquared = segment.sqrMagnitude;
                if (onStairs && lengthSquared < 1e-6f) continue;
                var t = lengthSquared > 0f ? Vector3.Dot(position - start, segment) / lengthSquared : float.NegativeInfinity;
                var point = start + segment * Mathf.Clamp01(t);
                var distance = (position - point).sqrMagnitude;
                // On a hallway tie, advance at the shared waypoint. Stairs keep the earlier projection.
                if (!float.IsFinite(distance) || (onStairs ? distance >= best : distance > best)) continue;
                best = distance;
                legEnd = i;
                foot = point;
                along = t;
            }
            if (!onStairs && legEnd > 0) foot.y = points[legEnd].y;
            return legEnd;
        }

        static float HorizontalDistanceM(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;
    }
}
