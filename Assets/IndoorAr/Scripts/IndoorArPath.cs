using System.Collections.Generic;
using UnityEngine;

namespace IndoorAr
{
    internal static class IndoorArPath
    {
        const float MinRunM = 1.5f;
        const float EndpointJoinM = 1.5f;

        internal const float DriftLimitM = 3f;
        internal const float DriftConnectorWidthM = .12f;

        internal static bool CanConnect(Vector3 pose, Vector3 foot, float distanceM, IndoorWalkGrid grid) =>
            distanceM > GuidanceCue.OffRouteM && distanceM < DriftLimitM
            && (grid == null || grid.IsRibbonClear(pose, foot, DriftConnectorWidthM));

        internal sealed class OffRouteTracker
        {
            const double ReplanHoldS = 2d;
            Vector3[] _route;
            double? _driftSince;
            bool _requested;

            internal void RetryAfterFailure(double now)
            {
                _driftSince = now;
                _requested = false;
            }

            internal bool NeedsReplan(Vector3[] route, Vector3 camera, double now)
            {
                var projected = Project(route, camera, false, float.PositiveInfinity, out var foot, out _);
                var gap = new Vector2(camera.x - foot.x, camera.z - foot.z);
                var offRoute = projected > 0 && gap.sqrMagnitude > DriftLimitM * DriftLimitM;
                if (!offRoute || !ReferenceEquals(_route, route))
                {
                    _route = route;
                    _driftSince = null;
                    _requested = false;
                }
                if (!offRoute || _requested) return false;

                _driftSince ??= now;
                _requested = now > _driftSince.Value + ReplanHoldS;
                return _requested;
            }
        }

        internal static int Project(Vector3[] points, Vector3 position, bool onStairs, float maxDistanceM, out Vector3 foot, out float along)
        {
            foot = default;
            along = 0f;
            if (points == null || points.Length < 2 || !float.IsFinite(position.x)
                || !float.IsFinite(position.y) || !float.IsFinite(position.z)) return 0;

            if (!onStairs) position.y = 0f;
            var legEnd = 0;
            var best = onStairs ? maxDistanceM * maxDistanceM : float.PositiveInfinity;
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

        internal static Vector3[] Centre(IndoorWalkGrid grid, IReadOnlyList<Vector2Int> cells, Vector3 from, Vector3 to)
        {
            var path = new List<Vector3>();
            var start = 0;
            for (var end = 1; end < cells.Count; end++)
            {
                var along = cells[end] - cells[end - 1];
                if (end + 1 < cells.Count && cells[end + 1] - cells[end] == along) continue;

                var startCell = cells[start];
                var corner = grid.CenterOf(startCell.x, startCell.y);
                var run = CentreRun(grid, cells, start, end, along);
                if (path.Count > 0)
                {
                    // Meet the two shifted axes when both sides of their intersection fit.
                    var join = path[^1] + run[0] - corner;
                    var previous = path[^1] - path[^2];
                    var next = run[1] - run[0];
                    if (Continues(previous, join - path[^2]) && Continues(next, run[1] - join)
                        && grid.LineIsClear(path[^2], join) && grid.LineIsClear(join, run[1]))
                    {
                        path[^1] = join;
                        run.RemoveAt(0);
                    }
                    else if (!grid.LineIsClear(path[^1], run[0]))
                        AddPoint(path, corner);
                }

                foreach (var point in run) AddPoint(path, point);
                start = end;
            }

            var firstCell = cells[0];
            var first = grid.CenterOf(firstCell.x, firstCell.y);
            if (path.Count == 0) path.Add(first);
            JoinEndpoint(grid, path, first, from);
            SkipEndpointSteps(grid, path);
            path.Reverse();
            var lastCell = cells[^1];
            JoinEndpoint(grid, path, grid.CenterOf(lastCell.x, lastCell.y), to);
            SkipEndpointSteps(grid, path);
            path.Reverse();
            if (path.Count == 1) path.Add(path[0]);
            return path.ToArray();
        }

        static List<Vector3> CentreRun(IndoorWalkGrid grid, IReadOnlyList<Vector2Int> cells,
            int start, int end, Vector2Int along)
        {
            var firstCell = cells[start];
            var lastCell = cells[end];
            var first = grid.CenterOf(firstCell.x, firstCell.y);
            var last = grid.CenterOf(lastCell.x, lastCell.y);
            var run = new List<Vector3> { first };
            if (Vector3.Distance(first, last) < MinRunM) return new List<Vector3> { first, last };

            var side = new Vector2Int(-along.y, along.x);
            var sideStep = grid.CenterOf(firstCell.x + side.x, firstCell.y + side.y) - first;
            var slices = new (int Low, int High)[end - start + 1];
            var midpoints = new List<float>(slices.Length);
            for (var i = 0; i < slices.Length; i++)
            {
                var cell = cells[start + i];
                var low = 0;
                var high = 0;
                while (Walkable(low - 1)) low--;
                while (Walkable(high + 1)) high++;
                slices[i] = (low, high);
                // A slice wider than the run is long usually looks down an intersecting hallway.
                if (high - low <= (end - start) * 2) midpoints.Add((low + high) * .5f);

                bool Walkable(int offset)
                {
                    var across = cell + offset * side;
                    return grid.IsWalkable(across.x, across.y);
                }
            }

            // A doorway can widen one slice. Use the typical corridor midpoint and move only
            // as far from it as needed to pass a constriction.
            if (midpoints.Count == 0) return new List<Vector3> { first, last };
            midpoints.Sort();
            var middle = midpoints[midpoints.Count / 2];
            run[0] = first + sideStep * Lane(0);
            for (var i = 1; i < slices.Length; i++)
            {
                var previousCell = cells[start + i - 1];
                var currentCell = cells[start + i];
                var previous = grid.CenterOf(previousCell.x, previousCell.y);
                var current = grid.CenterOf(currentCell.x, currentCell.y);
                var oldLane = Lane(i - 1);
                var newLane = Lane(i);
                if (newLane != oldLane)
                {
                    // Both slices contain the A* cell, so change lanes in the wider slice.
                    var step = Mathf.Abs(newLane) < Mathf.Abs(oldLane)
                        ? previous + newLane * sideStep : current + oldLane * sideStep;
                    AddPoint(run, step);
                }
                AddPoint(run, current + newLane * sideStep);
            }
            return run;

            float Lane(int i) => Mathf.Clamp(middle, slices[i].Low, slices[i].High);
        }

        static void JoinEndpoint(IndoorWalkGrid grid, List<Vector3> path, Vector3 snapped, Vector3 endpoint)
        {
            endpoint.y = grid.FloorY;
            if (!grid.LineIsClear(endpoint, snapped)) endpoint = snapped;
            if (path.Count > 1)
            {
                var axis = (path[0] - path[1]).normalized;
                var delta = endpoint - path[0];
                var along = Vector3.Dot(delta, axis);
                var foot = path[0] + axis * along;
                if (along >= -Vector3.Distance(path[0], path[1]) * .5f
                    && grid.LineIsClear(endpoint, foot) && grid.LineIsClear(foot, path[1]))
                    path[0] = foot;
            }
            if (path[0] == endpoint) return;
            if (!grid.LineIsClear(endpoint, path[0])) path.Insert(0, snapped);
            if (path[0] != endpoint) path.Insert(0, endpoint);
        }

        static void SkipEndpointSteps(IndoorWalkGrid grid, List<Vector3> path)
        {
            // Keep the anchor but skip the short grid turns at either end when a direct join fits.
            var length = 0f;
            var join = 1;
            for (var i = 1; i < path.Count; i++)
            {
                length += Vector3.Distance(path[i - 1], path[i]);
                if (length > EndpointJoinM) break;
                if (i > 1 && grid.LineIsClear(path[0], path[i])) join = i;
            }
            if (join > 1) path.RemoveRange(1, join - 1);
        }

        static bool Continues(Vector3 direction, Vector3 displacement) =>
            Vector3.Dot(direction, displacement) > 0f
            && Vector3.Cross(direction.normalized, displacement).sqrMagnitude < 1e-6f;

        static void AddPoint(List<Vector3> points, Vector3 point)
        {
            if (points.Count > 0 && points[^1] == point) return;
            if (points.Count >= 2 && Continues(points[^1] - points[^2], point - points[^1]))
                points[^1] = point;
            else points.Add(point);
        }
    }
}
