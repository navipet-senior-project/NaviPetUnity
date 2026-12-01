using System;
using System.Collections.Generic;
using UnityEngine;

namespace IndoorAr
{
    /// <summary>Loads surveyed stair geometry in the same MapSet frame as the walk grid.</summary>
    public sealed class IndoorStairsLeg
    {
        [Serializable]
        public sealed class Span
        {
            public string stairwell;
            public int lowerFloor;
            public Vector3[] points;
        }

        [Serializable]
        public sealed class Data
        {
            public Span[] spans;
        }

        public readonly struct Route
        {
            public readonly string Stairwell;
            public readonly Vector3[] Approach;
            public readonly Vector3[] Points;
            public readonly Vector3[] Exit;

            internal Route(string stairwell, Vector3[] approach, Vector3[] points, Vector3[] exit)
            {
                Stairwell = stairwell;
                Approach = approach;
                Points = points;
                Exit = exit;
            }
        }

        readonly Dictionary<(string, int), Vector3[]> _spans = new();

        public IndoorStairsLeg(string json)
        {
            if (string.IsNullOrEmpty(json)) return;
            var spans = JsonUtility.FromJson<Data>(json)?.spans;
            if (spans == null) return;
            foreach (var span in spans)
                if (span != null && (span.stairwell == "A" || span.stairwell == "B") && span.lowerFloor is >= 1 and <= 4
                    && span.points is { Length: >= 2 } && Array.TrueForAll(span.points, IsFinite))
                    _spans[(span.stairwell, span.lowerFloor)] = span.points;
        }

        static bool IsFinite(Vector3 p) => float.IsFinite(p.x) && float.IsFinite(p.y) && float.IsFinite(p.z);

        public bool TryGetPoints(string stairwell, int from, int to, out Vector3[] points)
        {
            points = null;
            if (from == to || from is < 1 or > 5 || to is < 1 or > 5) return false;
            var path = new List<Vector3>();
            for (var floor = Math.Min(from, to); floor < Math.Max(from, to); floor++)
            {
                if (!_spans.TryGetValue((stairwell, floor), out var span)) return false;
                if (path.Count == 0) path.AddRange(span);
                else
                {
                    if (path[^1] != span[0]) return false;
                    for (var i = 1; i < span.Length; i++) path.Add(span[i]);
                }
            }
            if (from > to) path.Reverse();
            points = path.ToArray();
            return true;
        }

        /// <summary>Chooses the shortest walk-grid approach among stairwells that also connect to the destination.</summary>
        public bool TryPlan(int from, int to, Vector3 start, Vector3 destination, IndoorWalkGrid entryGrid,
            IndoorWalkGrid exitGrid, out Route route)
        {
            route = default;
            if (entryGrid == null || exitGrid == null) return false;
            var best = float.PositiveInfinity;
            foreach (var stairwell in Stairwells)
            {
                if (!TryGetPoints(stairwell, from, to, out var points)
                    || !entryGrid.TryRoute(start, points[0], out var approach)) continue;
                var distance = IndoorWalkGrid.LengthM(approach);
                if (distance >= best || !exitGrid.TryRoute(points[^1], destination, out var exit)) continue;
                best = distance;
                route = new Route(stairwell, approach, points, exit);
            }
            return route.Points != null;
        }

        static readonly string[] Stairwells = { "A", "B" };

        // AR poses are at eye height. Match in 3D so stacked or parallel flights do not steal progress.
        const float EyeHeightM = 1.6f;
        const float StairReachM = 1.1f;
        const float LandingReachM = .35f;

        public static bool TryNextWaypoint(Vector3[] points, Vector3 cameraInMap, out int index)
        {
            index = -1;
            if (points == null || points.Length < 2) return false;
            var feet = cameraInMap - Vector3.up * EyeHeightM;
            var best = StairReachM * StairReachM;
            var bestAlong = 0f;
            for (var i = 1; i < points.Length; i++)
            {
                var start = points[i - 1];
                var segment = points[i] - start;
                var lengthSquared = segment.sqrMagnitude;
                if (lengthSquared < 1e-6f) continue;
                var along = Mathf.Clamp01(Vector3.Dot(feet - start, segment) / lengthSquared);
                var dist = (feet - (start + segment * along)).sqrMagnitude;
                if (dist >= best) continue;
                best = dist;
                bestAlong = along;
                index = i;
            }
            if (index < 0) return false;
            var atEntry = index == 1 && bestAlong == 0f;
            var atExit = index == points.Length - 1;
            if (atEntry && HorizontalDistanceM(feet, points[0]) > LandingReachM
                || atExit && (bestAlong == 1f || HorizontalDistanceM(feet, points[^1]) < LandingReachM))
            {
                index = -1;
                return false;
            }
            if (bestAlong > .9f && index < points.Length - 1) index++;
            return true;
        }

        static float HorizontalDistanceM(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;
    }
}
