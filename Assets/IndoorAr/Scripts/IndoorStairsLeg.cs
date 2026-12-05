using System;
using System.Collections.Generic;
using UnityEngine;

namespace IndoorAr
{
    /// <summary>Loads surveyed stair geometry in the same MapSet frame as the walk grid.</summary>
    public sealed class IndoorStairsLeg
    {
        const float LandingHeightToleranceM = .5f;
        // Dec 5 walks: ARKit height drifted 0.5-1.0 m low in the stairwell; a storey is ~4 m, so 1.1 m can't reach floor 2.
        const float MaxLowLandingMissM = 1.1f;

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

        readonly Dictionary<(string Stairwell, int LowerFloor), Vector3[]> _spans = new();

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

        internal bool TryMatchLanding(string stairwell, Vector3 camera, out int floor, out Vector3 landing)
        {
            var feet = camera - Vector3.up * IndoorRouteProgress.EyeHeightM;
            // Check the whole selected stairwell so missed turns and overshoots still produce floor fixes.
            foreach (var (key, points) in _spans)
            {
                if (key.Stairwell != stairwell) continue;
                if (AtLanding(feet, points[0]))
                {
                    floor = key.LowerFloor;
                    landing = points[0];
                    return true;
                }
                if (AtLanding(feet, points[^1]))
                {
                    floor = key.LowerFloor + 1;
                    landing = points[^1];
                    return true;
                }
            }
            floor = 0;
            landing = default;
            return false;
        }

        static bool AtLanding(Vector3 feet, Vector3 landing) =>
            Mathf.Abs(feet.y - landing.y) <= LandingHeightToleranceM
            && WithinLandingReach(feet, landing);

        internal static bool WithinLowLandingDrift(float cameraY, float landingY) =>
            landingY - (cameraY - IndoorRouteProgress.EyeHeightM) is > 0f and <= MaxLowLandingMissM;

        internal static bool WithinLandingReach(Vector3 position, Vector3 landing) =>
            new Vector2(position.x - landing.x, position.z - landing.z).sqrMagnitude
                <= IndoorRouteProgress.StairReachM * IndoorRouteProgress.StairReachM;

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
                    || !entryGrid.TryCentredRoute(start, points[0], out var approach)) continue;
                var distance = IndoorWalkGrid.LengthM(approach);
                if (distance >= best || !exitGrid.TryCentredRoute(points[^1], destination, out var exit)) continue;
                best = distance;
                route = new Route(stairwell, approach, points, exit);
            }
            return route.Points != null;
        }

        static readonly string[] Stairwells = { "A", "B" };
    }
}
