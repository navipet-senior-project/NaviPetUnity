using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

[assembly: InternalsVisibleTo("IndoorAr.Editor")]

namespace IndoorAr
{
    [Serializable]
    public class IndoorWalkFloor
    {
        public int floor;
        public float floorY;
        public float cell;
        public float originX;
        public float originZ;
        public float hallwayAngleDeg; // Unity yaw about (originX, floorY, originZ).
        public int width;
        public int height;
        /// <summary>One string per z row, '1' walkable, '0' not. Built from the scan mesh by IndoorWalkGridExport.</summary>
        public string[] rows;
    }

    [Serializable]
    public class IndoorWalkGridData
    {
        public IndoorWalkFloor[] floors;
    }

    /// <summary>
    /// A provisional scan-derived route grid in the MapSet frame, not a navigation graph. Routes are only as good
    /// as the scan: a doorway or hallway the scan missed has no walkable cells, so TryRoute fails instead of guessing.
    /// </summary>
    public sealed class IndoorWalkGrid
    {
        public const float SnapRadiusM = 1.6f;
        const float TurnCost = 12f;
        const float MinSideStepM = .5f;
        static readonly Vector2Int[] Directions =
        {
            Vector2Int.right, Vector2Int.up, Vector2Int.left, Vector2Int.down
        };

        readonly IndoorWalkFloor _floor;
        float[] _wallCost;

        readonly float _cos;
        readonly float _sin;

        internal IndoorWalkGrid(IndoorWalkFloor floor)
        {
            _floor = floor;
            var radians = floor.hallwayAngleDeg * Mathf.Deg2Rad;
            _cos = Mathf.Cos(radians);
            _sin = Mathf.Sin(radians);
        }

        public float FloorY => _floor.floorY;

        public static IndoorWalkGrid ForFloor(string json, int floor) =>
            LoadFloors(json).GetValueOrDefault(floor);

        public static Dictionary<int, IndoorWalkGrid> LoadFloors(string json)
        {
            var grids = new Dictionary<int, IndoorWalkGrid>();
            if (!string.IsNullOrEmpty(json) && JsonUtility.FromJson<IndoorWalkGridData>(json)?.floors is { } floors)
                foreach (var f in floors)
                    if (f != null && f.floor > 0 && f.cell > 0f && f.width > 0 && f.height > 0
                        && f.rows != null && f.rows.Length == f.height && Array.TrueForAll(f.rows, row => row?.Length == f.width)
                        && !float.IsNaN(f.hallwayAngleDeg) && !float.IsInfinity(f.hallwayAngleDeg)
                        && !float.IsNaN(f.floorY) && !float.IsInfinity(f.floorY))
                        grids[f.floor] = new IndoorWalkGrid(f);
            return grids;
        }

        public bool IsWalkable(int x, int z) =>
            x >= 0 && z >= 0 && x < _floor.width && z < _floor.height && _floor.rows[z][x] == '1';

        // Single-coordinate overloads are for the unrotated grid.
        public int ColumnOf(float worldX) => ColumnOfOffset(worldX - _floor.originX);
        public int RowOf(float worldZ) => RowOfOffset(worldZ - _floor.originZ);
        public int ColumnOf(Vector3 world) => ColumnOfOffset(GridOffset(world).x);
        public int RowOf(Vector3 world) => RowOfOffset(GridOffset(world).y);

        int ColumnOfOffset(float x) => Mathf.FloorToInt(x / _floor.cell);
        int RowOfOffset(float z) => Mathf.FloorToInt(z / _floor.cell);

        Vector2 GridOffset(Vector3 world)
        {
            var x = world.x - _floor.originX;
            var z = world.z - _floor.originZ;
            return new Vector2(_cos * x - _sin * z, _sin * x + _cos * z);
        }

        Vector2 CenterOffset(int x, int z) => new Vector2((x + .5f) * _floor.cell, (z + .5f) * _floor.cell);

        public Vector3 CenterOf(int x, int z)
        {
            var cell = CenterOffset(x, z);
            return new Vector3(_floor.originX + (_cos * cell.x + _sin * cell.y), _floor.floorY,
                _floor.originZ + (-_sin * cell.x + _cos * cell.y));
        }

        /// <summary>Nearest walkable cell within the snap radius, or false when the point is not near the scanned floor.</summary>
        public bool TrySnap(Vector3 world, out int cx, out int cz)
        {
            var offset = GridOffset(world);
            var x0 = ColumnOfOffset(offset.x);
            var z0 = RowOfOffset(offset.y);
            var reach = Mathf.CeilToInt(SnapRadiusM / _floor.cell);
            var best = float.MaxValue;
            cx = cz = -1;
            for (var dz = -reach; dz <= reach; dz++)
                for (var dx = -reach; dx <= reach; dx++)
                {
                    if (!IsWalkable(x0 + dx, z0 + dz)) continue;
                    var c = CenterOf(x0 + dx, z0 + dz);
                    var d = new Vector2(c.x - world.x, c.z - world.z).sqrMagnitude;
                    if (d >= best || d > SnapRadiusM * SnapRadiusM) continue;
                    best = d;
                    cx = x0 + dx;
                    cz = z0 + dz;
                }
            return cx >= 0;
        }

        /// <summary>
        /// True when the point snaps onto the floor's largest region of walkable cells, joined the way TryRoute
        /// joins them. A snap onto a smaller island, or no snap, means routes to or from the point cannot work.
        /// </summary>
        public bool IsOnMainRegion(Vector3 world)
        {
            if (!TrySnap(world, out var cx, out var cz)) return false;
            if (_region == null) LabelRegions();
            return _region[cz * _floor.width + cx] == _mainRegion;
        }

        int[] _region;
        int _mainRegion;

        void LabelRegions()
        {
            var w = _floor.width;
            _region = new int[w * _floor.height];
            var sizes = new List<int> { 0 };
            var pending = new Stack<int>();
            for (var start = 0; start < _region.Length; start++)
            {
                if (_region[start] != 0 || !IsWalkable(start % w, start / w)) continue;
                var label = sizes.Count;
                sizes.Add(0);
                _region[start] = label;
                pending.Push(start);
                while (pending.Count > 0)
                {
                    var id = pending.Pop();
                    var x = id % w;
                    var z = id / w;
                    sizes[label]++;
                    foreach (var direction in Directions)
                    {
                        var nx = x + direction.x;
                        var nz = z + direction.y;
                        if (!IsWalkable(nx, nz) || _region[nz * w + nx] != 0) continue;
                        _region[nz * w + nx] = label;
                        pending.Push(nz * w + nx);
                    }
                }
            }
            for (var label = 1; label < sizes.Count; label++)
                if (sizes[label] > sizes[_mainRegion]) _mainRegion = label;
        }

        /// <summary>The walkable cell centre a marker stands next to, for markers (elevators) that sit in blocked cells.</summary>
        public bool TryApproach(Vector3 world, out Vector3 approach)
        {
            approach = default;
            if (!TrySnap(world, out var cx, out var cz)) return false;
            approach = CenterOf(cx, cz);
            return true;
        }

        /// <summary>
        /// A* over 4-connected cells and headings, with a cost for turns and for walking close to walls.
        /// Hallway legs use grid axes and meet the camera and goal with short perpendicular steps when needed.
        /// </summary>
        public bool TryRoute(Vector3 from, Vector3 to, out Vector3[] waypoints)
        {
            waypoints = null;
            if (!TrySnap(from, out var sx, out var sz) || !TrySnap(to, out var gx, out var gz)) return false;
            var cells = Search(sx, sz, gx, gz);
            if (cells == null) return false;
            var kept = new List<Vector3> { CenterOf(cells[0].x, cells[0].y) };
            for (var i = 1; i < cells.Count - 1; i++)
            {
                if (cells[i] - cells[i - 1] != cells[i + 1] - cells[i])
                    kept.Add(CenterOf(cells[i].x, cells[i].y));
            }
            kept.Add(CenterOf(cells[cells.Count - 1].x, cells[cells.Count - 1].y));
            if (kept.Count == 2 && cells.Count > 1)
                CenterStraightLeg(cells[0], cells[^1], kept);
            FitSideStep(kept, from, atStart: true);
            FitSideStep(kept, to, atStart: false);
            waypoints = kept.ToArray();
            return true;
        }

        void CenterStraightLeg(Vector2Int start, Vector2Int goal, List<Vector3> route)
        {
            var delta = goal - start;
            var along = new Vector2Int(Math.Sign(delta.x), Math.Sign(delta.y));
            var side = new Vector2Int(-along.y, along.x);
            var length = Mathf.Abs(delta.x) + Mathf.Abs(delta.y);
            var maxShift = Mathf.Min(Mathf.FloorToInt(SnapRadiusM / _floor.cell), length - 1);
            var lane = Vector2Int.zero;
            var best = LaneCost(lane);
            for (var sign = -1; sign <= 1; sign += 2)
                for (var shift = 1; shift <= maxShift; shift++)
                {
                    var offset = side * (shift * sign);
                    var entry = start + offset;
                    var exit = goal + offset;
                    if (!IsWalkable(entry.x, entry.y) || !IsWalkable(exit.x, exit.y)) break;
                    // Side steps add distance, but count as part of getting onto or off the lane.
                    var cost = LaneCost(offset) + 2f * shift;
                    if (cost >= best) continue;
                    lane = offset;
                    best = cost;
                }
            if (lane == Vector2Int.zero) return;
            route.Insert(1, CenterOf(start.x + lane.x, start.y + lane.y));
            route.Insert(2, CenterOf(goal.x + lane.x, goal.y + lane.y));

            float LaneCost(Vector2Int offset)
            {
                var cost = 0f;
                var cell = start + offset;
                for (var i = 0; i <= length; i++, cell += along)
                {
                    if (!IsWalkable(cell.x, cell.y)) return float.PositiveInfinity;
                    cost += _wallCost[cell.y * _floor.width + cell.x];
                }
                return cost;
            }
        }

        void FitSideStep(List<Vector3> route, Vector3 endpoint, bool atStart)
        {
            if (route.Count < 3) return;
            var end = atStart ? 0 : route.Count - 1;
            var direction = atStart ? 1 : -1;
            var joint = end + direction;
            var next = joint + direction;
            var step = Vector3.Distance(route[end], route[joint]);
            var leg = route[next] - route[joint];
            if (step > SnapRadiusM || step >= leg.magnitude) return;

            endpoint.y = FloorY;
            var axis = leg.normalized;
            var foot = route[joint] + Vector3.Dot(endpoint - route[joint], axis) * axis;
            if (LineIsClear(endpoint, foot) && LineIsClear(foot, route[next]))
            {
                route[end] = endpoint;
                route[joint] = foot;
                step = Vector3.Distance(endpoint, foot);
            }
            // Keep a short corner if the camera needs it to get around a wall.
            if (step < MinSideStepM - 1e-5f && (!atStart || LineIsClear(route[end], route[next])))
                route.RemoveAt(end);
        }

        List<Vector2Int> Search(int sx, int sz, int gx, int gz)
        {
            var width = _floor.width;
            var wallCost = _wallCost ??= BuildWallCost();
            var cost = new Dictionary<int, float>();
            var from = new Dictionary<int, int>();
            var open = new SortedSet<(float f, int id)>();
            // Any heading is free at the first cell.
            for (var heading = 0; heading < Directions.Length; heading++)
            {
                var start = (sz * width + sx) * Directions.Length + heading;
                cost[start] = 0f;
                open.Add((Heuristic(sx, sz, gx, gz), start));
            }

            while (open.Count > 0)
            {
                var (_, id) = open.Min;
                open.Remove(open.Min);
                var cell = id / Directions.Length;
                var x = cell % width;
                var z = cell / width;
                if (x == gx && z == gz) return Rebuild(from, id);
                var heading = id % Directions.Length;
                var currentCost = cost[id];
                for (var direction = 0; direction < Directions.Length; direction++)
                {
                    var nx = x + Directions[direction].x;
                    var nz = z + Directions[direction].y;
                    if (!IsWalkable(nx, nz)) continue;
                    var nextCell = nz * width + nx;
                    var next = nextCell * Directions.Length + direction;
                    var g = currentCost + 1f + wallCost[nextCell] + (heading == direction ? 0f : TurnCost);
                    var h = Heuristic(nx, nz, gx, gz);
                    if (cost.TryGetValue(next, out var known))
                    {
                        if (known <= g) continue;
                        open.Remove((known + h, next));
                    }
                    cost[next] = g;
                    from[next] = id;
                    open.Add((g + h, next));
                }
            }
            return null;
        }

        static int Heuristic(int x, int z, int gx, int gz) => Mathf.Abs(x - gx) + Mathf.Abs(z - gz);

        List<Vector2Int> Rebuild(Dictionary<int, int> from, int id)
        {
            var path = new List<Vector2Int>();
            while (true)
            {
                var cell = id / Directions.Length;
                path.Add(new Vector2Int(cell % _floor.width, cell / _floor.width));
                if (!from.TryGetValue(id, out id)) break;
            }
            path.Reverse();
            return path;
        }

        float[] BuildWallCost()
        {
            var width = _floor.width;
            var height = _floor.height;
            var horizontal = new int[width * height];
            for (var z = 0; z < height; z++)
            {
                var wall = -1;
                for (var x = 0; x < width; x++)
                {
                    if (!IsWalkable(x, z)) wall = x;
                    horizontal[z * width + x] = x - wall;
                }

                wall = width;
                for (var x = width - 1; x >= 0; x--)
                {
                    if (!IsWalkable(x, z)) wall = x;
                    var cell = z * width + x;
                    var distance = Mathf.Min(horizontal[cell], wall - x);
                    horizontal[cell] = distance * distance;
                }
            }

            var wallCost = new float[horizontal.Length];
            for (var z = 0; z < height; z++)
                for (var x = 0; x < width; x++)
                {
                    var cell = z * width + x;
                    if (horizontal[cell] == 0) continue;
                    var edge = Mathf.Min(z + 1, height - z);
                    var squared = Mathf.Min(horizontal[cell], edge * edge);
                    // Rows farther away than the current best distance cannot contain a nearer wall.
                    for (var dz = 1; dz * dz < squared; dz++)
                    {
                        squared = Mathf.Min(squared, dz * dz + horizontal[cell - dz * width]);
                        squared = Mathf.Min(squared, dz * dz + horizontal[cell + dz * width]);
                    }
                    wallCost[cell] = 6f / squared;
                }
            return wallCost;
        }

        bool LineIsClear(Vector3 start, Vector3 end)
        {
            var a = GridOffset(start);
            var b = GridOffset(end);
            var x = ColumnOfOffset(a.x);
            var z = RowOfOffset(a.y);
            var gx = ColumnOfOffset(b.x);
            var gz = RowOfOffset(b.y);
            if (!IsWalkable(x, z) || !IsWalkable(gx, gz)) return false;
            var dx = (double)b.x - a.x;
            var dz = (double)b.y - a.y;
            var stepX = Math.Sign(dx);
            var stepZ = Math.Sign(dz);
            var deltaX = stepX == 0 ? double.PositiveInfinity : _floor.cell / Math.Abs(dx);
            var deltaZ = stepZ == 0 ? double.PositiveInfinity : _floor.cell / Math.Abs(dz);
            var nextX = stepX == 0 ? double.PositiveInfinity
                : ((x + (stepX > 0 ? 1 : 0)) * (double)_floor.cell - a.x) / dx;
            var nextZ = stepZ == 0 ? double.PositiveInfinity
                : ((z + (stepZ > 0 ? 1 : 0)) * (double)_floor.cell - a.y) / dz;
            while (x != gx || z != gz)
            {
                if (Math.Abs(nextX - nextZ) < 1e-10)
                {
                    if (!IsWalkable(x + stepX, z) || !IsWalkable(x, z + stepZ)) return false;
                    x += stepX;
                    z += stepZ;
                    nextX += deltaX;
                    nextZ += deltaZ;
                }
                else if (nextX < nextZ)
                {
                    x += stepX;
                    nextX += deltaX;
                }
                else
                {
                    z += stepZ;
                    nextZ += deltaZ;
                }
                if (!IsWalkable(x, z)) return false;
            }
            return true;
        }

        internal bool IsRibbonClear(Vector3 start, Vector3 end, float width)
        {
            var a = GridOffset(start);
            var b = GridOffset(end);
            var axis = (b - a).normalized;
            var side = new Vector2(-axis.y, axis.x);
            var halfWidth = width * .5f;
            var reach = new Vector2(Mathf.Abs(side.x), Mathf.Abs(side.y)) * halfWidth;
            var min = Vector2.Min(a, b) - reach;
            var max = Vector2.Max(a, b) + reach;
            var mid = (a + b) * .5f;
            var halfLength = Vector2.Distance(a, b) * .5f;
            var cellHalf = _floor.cell * .5f;
            var alongReach = halfLength + cellHalf * (Mathf.Abs(axis.x) + Mathf.Abs(axis.y));
            var acrossReach = halfWidth + cellHalf * (Mathf.Abs(side.x) + Mathf.Abs(side.y));
            for (var z = RowOfOffset(min.y); z <= RowOfOffset(max.y); z++)
                for (var x = ColumnOfOffset(min.x); x <= ColumnOfOffset(max.x); x++)
                {
                    if (IsWalkable(x, z)) continue;
                    var delta = CenterOffset(x, z) - mid;
                    if (Mathf.Abs(Vector2.Dot(delta, axis)) < alongReach
                        && Mathf.Abs(Vector2.Dot(delta, side)) < acrossReach) return false;
                }
            return true;
        }

        public static float LengthM(Vector3[] route)
        {
            var meters = 0f;
            for (var i = 1; i < route.Length; i++)
                meters += new Vector2(route[i].x - route[i - 1].x, route[i].z - route[i - 1].z).magnitude;
            return meters;
        }

        /// <summary>
        /// Selects a reachable waypoint ahead, advancing nearby waypoints only with grid clearance from the camera.
        /// A camera in a blocked cell is checked from the nearest
        /// walkable cell instead. Returns false when no such waypoint has a clear segment.
        /// </summary>
        public bool TryNextWaypoint(Vector3[] route, Vector3 camera, float lookAhead, out Vector3 waypoint) =>
            TryNextWaypoint(route, camera, lookAhead, out waypoint, out _);

        /// <summary>The camera's cell is walkable. When it is not, no waypoint has a clear segment from the camera.</summary>
        public bool IsWalkableAt(Vector3 world)
        {
            var offset = GridOffset(world);
            return IsWalkable(ColumnOfOffset(offset.x), RowOfOffset(offset.y));
        }

        /// <param name="index">Index in route of the waypoint returned, or -1.</param>
        public bool TryNextWaypoint(Vector3[] route, Vector3 camera, float lookAhead, out Vector3 waypoint, out int index)
            => TryNextWaypoint(route, camera, lookAhead, out waypoint, out index, out _);

        internal bool TryNextWaypoint(Vector3[] route, Vector3 camera, float lookAhead, out Vector3 waypoint,
            out int index, out Vector3 origin)
        {
            waypoint = default;
            index = -1;
            origin = camera;
            if (route == null || route.Length < 2) return false;
            if (!IsWalkableAt(camera) && !TryApproach(camera, out origin)) return false;
            var ahead = FirstAhead(route, camera);
            var next = ahead;
            while (next < route.Length && !LineIsClear(origin, route[next])) next++;
            if (next == route.Length) return false;
            while (next < route.Length - 1
                && new Vector2(route[next].x - camera.x, route[next].z - camera.z).magnitude <= lookAhead
                && LineIsClear(origin, route[next + 1])) next++;
            waypoint = route[next];
            index = next;
            return true;
        }

        /// <summary>Index of the first waypoint the user has not passed: the far end of the route leg nearest the camera.</summary>
        static int FirstAhead(Vector3[] route, Vector3 camera)
        {
            var p = new Vector2(camera.x, camera.z);
            var best = float.MaxValue;
            var leg = 0;
            for (var i = 0; i < route.Length - 1; i++)
            {
                var a = new Vector2(route[i].x, route[i].z);
                var ab = new Vector2(route[i + 1].x, route[i + 1].z) - a;
                var t = ab.sqrMagnitude > 0f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude) : 0f;
                var d = (a + ab * t - p).sqrMagnitude;
                if (d > best) continue;
                best = d;
                leg = i; // a tie at a shared waypoint means the user stands on it, so the later leg wins
            }
            return leg + 1;
        }
    }
}
