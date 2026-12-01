using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace IndoorAr.Editor
{
    /// <summary>
    /// Rasterizes the building scan into Resources/IndoorWalkGrid.json. A cell is walkable when the scan has a floor
    /// surface at floor level under it and nothing in the body band above it.
    /// Re-run after the scan or the MapSet alignment changes.
    /// </summary>
    public static class IndoorWalkGridExport
    {
        public const string ScanPath = "Assets/building scans/floor 1 + 2.glb";
        public const string GridPath = "Assets/IndoorAr/Resources/IndoorWalkGrid.json";
        const string SampleScenePath = "Assets/Scenes/SampleScene.unity";
        const string UpperScanPath = "Assets/building scans/floor 3 + 4.glb";
        const string TopScanPath = "Assets/building scans/floor 2 + 5.glb";
        const string DirectoryPath = "Assets/IndoorNavigation/Data/vec_floors12345.json";
        const float Cell = .25f;
        const float FloorToleranceM = .35f;
        const float BodyLowM = .4f;
        const float BodyHighM = 1.4f;
        // shortcut: calibrated offsets keep the bands tied to scan elevation, re-check if scan geometry changes.
        static readonly (int floor, float offsetY)[] LowerFloors = { (1, -1.9f), (2, 2.3f) };
        static readonly (int floor, float offsetY)[] UpperFloors = { (3, 2.5916f), (4, 6.6916f) };
        static readonly (int floor, float offsetY)[] TopFloors = { (5, 2.9716f) };

        /// <summary>
        /// A reviewed doorway the body-band raycast blocks: cells whose centre is inside the rectangle (MapSet metres)
        /// are forced walkable. Add one only after the mesh or a walk-through shows the opening is passable.
        /// </summary>
        public readonly struct DoorwayOverride
        {
            public readonly int Floor;
            public readonly float MinX, MinZ, MaxX, MaxZ;
            public readonly string Reason;

            public DoorwayOverride(int floor, float minX, float minZ, float maxX, float maxZ, string reason)
            {
                Floor = floor; MinX = minX; MinZ = minZ; MaxX = maxX; MaxZ = maxZ; Reason = reason;
            }
        }

        // Empty on purpose. The F2 stairs-A strip (VECstairsF2A) is not forced walkable: a mesh probe found the floor
        // level equal on both sides (+-0.02 m) and the body band clear, but no floor surface in the ~0.5 m gap and a
        // vertical face 0.1-0.3 m high at its hallway edge. That cannot show a step-free opening. Confirm on site first.
        public static readonly DoorwayOverride[] Overrides = { };

        [MenuItem("Indoor AR/Rebuild Walk Grid From Scan")]
        public static void Export()
        {
            var data = Build();
            if (data != null) WarnOffRegionMarkers(data, File.ReadAllText(DirectoryPath));
            if (data != null)
            {
                File.WriteAllText(GridPath, JsonUtility.ToJson(data, true) + "\n");
                AssetDatabase.ImportAsset(GridPath);
                IndoorStairWaypoints.Export();
                Report(File.ReadAllText(GridPath));
            }
            if (Application.isBatchMode) EditorApplication.Exit(data != null ? 0 : 1);
        }

        public static IndoorWalkGridData Build()
        {
            var loaded = SceneManager.GetSceneByPath(SampleScenePath);
            if (loaded.IsValid() && loaded.isLoaded && loaded.isDirty)
            {
                Debug.LogError("[WalkGrid] Save SampleScene before rebuilding the walk grid.");
                return null;
            }

            var scene = EditorSceneManager.OpenPreviewScene(SampleScenePath);
            try
            {
                return Build(scene);
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        public static IndoorWalkGridData Build(Scene scene)
        {
            var roots = scene.GetRootGameObjects();
            var origin = roots.SingleOrDefault(root => root.name == "BuildingOrigin")?.transform;
            var building = roots.SingleOrDefault(root => root.name == "VEC_Building")?.transform;
            if (origin == null || building == null)
            {
                Debug.LogError($"[WalkGrid] Missing BuildingOrigin or VEC_Building in {scene.path}.");
                return null;
            }

            var floors = new List<IndoorWalkFloor>();
            if (!AddFloors(floors, ScanPath, Vector3.zero, Quaternion.identity, LowerFloors)
                || !AddSceneFloors(floors, UpperScanPath, building.Find("floor 3 + 4 (1)"), origin, UpperFloors)
                || !AddSceneFloors(floors, TopScanPath, building.Find("floor 2 + 5 (1)"), origin, TopFloors)) return null;
            return new IndoorWalkGridData { floors = floors.ToArray() };
        }

        static bool AddSceneFloors(List<IndoorWalkFloor> output, string path, Transform scan, Transform origin,
            (int floor, float offsetY)[] floors)
        {
            return TryScenePose(path, scan, origin, out var position, out var rotation)
                && AddFloors(output, path, position, rotation, floors);
        }

        static bool TryScenePose(string path, Transform scan, Transform origin, out Vector3 position, out Quaternion rotation)
        {
            position = Vector3.zero;
            rotation = Quaternion.identity;
            if (scan == null || PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(scan.gameObject) != path)
            {
                Debug.LogError($"[WalkGrid] Missing the scene instance of {path}.");
                return false;
            }
            position = IndoorMapFrame.ToMapSet(origin.InverseTransformPoint(scan.position));
            var angles = (Quaternion.Inverse(origin.rotation) * scan.rotation).eulerAngles;
            var yaw = Mathf.Round(Mathf.DeltaAngle(0f, angles.y) * 1000f) / 1000f;
            angles.y = IndoorMapFrame.HeadingToMapSet(yaw);
            rotation = Quaternion.Euler(angles);
            return true;
        }

        internal static GameObject LoadFloorScan(int floor)
        {
            if (floor <= 2) return InstantiateScan(ScanPath, Vector3.zero, Quaternion.identity);
            var path = floor <= 4 ? UpperScanPath : TopScanPath;
            var name = floor <= 4 ? "floor 3 + 4 (1)" : "floor 2 + 5 (1)";
            var scene = EditorSceneManager.OpenPreviewScene(SampleScenePath);
            try
            {
                var roots = scene.GetRootGameObjects();
                var origin = roots.Single(root => root.name == "BuildingOrigin").transform;
                var scan = roots.Single(root => root.name == "VEC_Building").transform.Find(name);
                return TryScenePose(path, scan, origin, out var position, out var rotation)
                    ? InstantiateScan(path, position, rotation) : null;
            }
            finally
            {
                EditorSceneManager.ClosePreviewScene(scene);
            }
        }

        static GameObject InstantiateScan(string path, Vector3 position, Quaternion rotation)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab != null) return Object.Instantiate(prefab, position, rotation);
            Debug.LogError($"[WalkGrid] {path} did not import as a GameObject.");
            return null;
        }

        static bool AddFloors(List<IndoorWalkFloor> output, string path, Vector3 position, Quaternion rotation,
            (int floor, float offsetY)[] floors)
        {
            var scan = InstantiateScan(path, position, rotation);
            if (scan == null) return false;
            try
            {
                var bounds = new Bounds();
                var any = false;
                foreach (var filter in scan.GetComponentsInChildren<MeshFilter>())
                {
                    filter.gameObject.AddComponent<MeshCollider>().sharedMesh = filter.sharedMesh;
                    var b = filter.GetComponent<Renderer>().bounds;
                    if (any) bounds.Encapsulate(b);
                    else bounds = b;
                    any = true;
                }
                Physics.SyncTransforms();
                foreach (var (floor, offsetY) in floors)
                {
                    var nominalY = position.y + offsetY;
                    var probe = Rasterize(floor, nominalY, bounds, 0f);
                    var yaw = probe != null ? DetectHallwayYaw(probe) : 0f;
                    var grid = yaw == 0f ? probe : Rasterize(floor, nominalY, bounds, yaw);
                    if (grid == null)
                    {
                        Debug.LogError($"[WalkGrid] No walkable cells on floor {floor} of {path}.");
                        return false;
                    }
                    ApplyOverrides(grid, Overrides);
                    output.Add(grid);
                }
                return true;
            }
            finally
            {
                Object.DestroyImmediate(scan);
            }
        }

        static float DetectHallwayYaw(IndoorWalkFloor probe)
        {
            var cells = new List<Vector3>();
            for (var z = 0; z < probe.height; z++)
                for (var x = 0; x < probe.width; x++)
                    if (probe.rows[z][x] == '1') cells.Add(new Vector3(x + .5f, 0f, z + .5f));

            // Use probe-relative coordinates in cell units so a scan translation does not change histogram bins.
            var frame = new IndoorWalkFloor { cell = 1f };
            var radius = Mathf.CeilToInt(new Vector2(probe.width, probe.height).magnitude);
            var columns = new int[2 * radius + 1];
            var rows = new int[columns.Length];
            var bestScore = -1;
            var bestYaw = 0f;
            for (var halfDegrees = -90; halfDegrees <= 90; halfDegrees++)
            {
                frame.hallwayAngleDeg = halfDegrees * .5f;
                var grid = new IndoorWalkGrid(frame);
                System.Array.Clear(columns, 0, columns.Length);
                System.Array.Clear(rows, 0, rows.Length);
                foreach (var cell in cells)
                {
                    columns[grid.ColumnOf(cell) + radius]++;
                    rows[grid.RowOf(cell) + radius]++;
                }
                var score = columns.Sum(count => count * count) + rows.Sum(count => count * count);
                if (score <= bestScore) continue;
                bestScore = score;
                bestYaw = frame.hallwayAngleDeg;
            }
            return bestYaw;
        }

        static IndoorWalkFloor Rasterize(int floor, float nominalY, Bounds bounds, float yaw)
        {
            var data = new IndoorWalkFloor
            {
                floor = floor,
                floorY = nominalY,
                cell = Cell,
                originX = Mathf.Floor(bounds.min.x / Cell) * Cell,
                originZ = Mathf.Floor(bounds.min.z / Cell) * Cell,
                hallwayAngleDeg = yaw,
            };
            var grid = new IndoorWalkGrid(data);
            if (yaw == 0f)
            {
                data.width = Mathf.CeilToInt((bounds.max.x - data.originX) / Cell);
                data.height = Mathf.CeilToInt((bounds.max.z - data.originZ) / Cell);
            }
            else
            {
                var corners = new[] { bounds.min, bounds.max,
                    new Vector3(bounds.min.x, nominalY, bounds.max.z), new Vector3(bounds.max.x, nominalY, bounds.min.z) };
                var left = corners.Min(grid.ColumnOf);
                var bottom = corners.Min(grid.RowOf);
                data.width = corners.Max(grid.ColumnOf) - left + 1;
                data.height = corners.Max(grid.RowOf) - bottom + 1;
                var offset = grid.CenterOf(left, bottom) - grid.CenterOf(0, 0);
                data.originX += offset.x;
                data.originZ += offset.z;
            }

            data.rows = new string[data.height];
            var heights = new List<float>();
            var body = new Vector3(Cell * .5f, (BodyHighM - BodyLowM) * .5f, Cell * .5f);
            var orientation = Quaternion.Euler(0f, yaw, 0f);
            var side = orientation * Vector3.right * Cell * .5f;
            var forward = orientation * Vector3.forward * Cell * .5f;
            bool HasFloor(Vector3 at) => Physics.Raycast(at, Vector3.down, out var hit, 1f + FloorToleranceM)
                && Mathf.Abs(hit.point.y - nominalY) <= FloorToleranceM;
            for (var z = 0; z < data.height; z++)
            {
                var row = new char[data.width];
                for (var x = 0; x < data.width; x++)
                {
                    var at = grid.CenterOf(x, z) + Vector3.up;
                    var free = Physics.Raycast(at, Vector3.down, out var hit, 1f + FloorToleranceM)
                        && Mathf.Abs(hit.point.y - nominalY) <= FloorToleranceM
                        && !Physics.CheckBox(hit.point + Vector3.up * (BodyLowM + BodyHighM) * .5f, body, orientation);
                    // A centre alone can bridge a scan gap after changing the sampling axes, as at F2 Stairs A.
                    if (free && yaw != 0f)
                        free = HasFloor(at - side) && HasFloor(at + side) && HasFloor(at - forward) && HasFloor(at + forward);
                    if (free) heights.Add(hit.point.y);
                    row[x] = free ? '1' : '0';
                }
                data.rows[z] = new string(row);
            }
            if (heights.Count == 0) return null;
            heights.Sort();
            data.floorY = heights[heights.Count / 2];
            return data;
        }

        /// <summary>Forces every cell whose centre lies in an override rectangle for this floor to walkable.</summary>
        public static void ApplyOverrides(IndoorWalkFloor floor, IEnumerable<DoorwayOverride> overrides)
        {
            var grid = new IndoorWalkGrid(floor);
            foreach (var o in overrides)
            {
                if (o.Floor != floor.floor) continue;
                var forced = 0;
                for (var z = 0; z < floor.height; z++)
                {
                    var row = floor.rows[z].ToCharArray();
                    for (var x = 0; x < floor.width; x++)
                    {
                        if (row[x] == '1') continue;
                        var center = grid.CenterOf(x, z);
                        if (center.x < o.MinX || center.x > o.MaxX || center.z < o.MinZ || center.z > o.MaxZ) continue;
                        row[x] = '1';
                        forced++;
                    }
                    floor.rows[z] = new string(row);
                }
                Debug.Log($"[WalkGrid] floor={floor.floor} doorway override forced {forced} cells: {o.Reason}");
            }
        }

        /// <summary>Ids of directory markers that do not snap onto the largest walkable region of their floor's grid.</summary>
        public static List<string> OffRegionMarkers(IndoorWalkGridData data, string directoryJson)
        {
            var flagged = new List<string>();
            var grids = IndoorWalkGrid.LoadFloors(JsonUtility.ToJson(data));
            foreach (var floor in data.floors)
                if (grids.TryGetValue(floor.floor, out var grid))
                    foreach (var (id, _, at) in IndoorRoomIdentityMatcher.FloorMarkers(directoryJson, floor.floor))
                        if (!grid.IsOnMainRegion(at)) flagged.Add(id);
            return flagged;
        }

        public static void WarnOffRegionMarkers(IndoorWalkGridData data, string directoryJson)
        {
            var flagged = OffRegionMarkers(data, directoryJson);
            if (flagged.Count > 0)
                Debug.LogWarning($"[WalkGrid] Markers off their floor's main walk region: {string.Join(", ", flagged)}.");
        }

        /// <summary>Logs what the grid covers: which mapped doors sit on it and which pairs it connects.</summary>
        static void Report(string gridJson)
        {
            var directory = File.ReadAllText(DirectoryPath);
            foreach (var floorData in JsonUtility.FromJson<IndoorWalkGridData>(gridJson).floors)
            {
                var floor = floorData.floor;
                var yaw = floorData.hallwayAngleDeg;
                Debug.Log($"[WalkGrid] floor={floor} hallwayAngle={-yaw:0.0}° in MapSet X/Z (Unity yaw={yaw:0.0}°)");
                var grid = IndoorWalkGrid.ForFloor(gridJson, floor);
                var doors = new List<IndoorRoomLandmark>();
                for (var room = floor * 100; room < floor * 100 + 100; room++)
                {
                    var match = IndoorRoomIdentityMatcher.MatchSign("VEC" + room, directory);
                    if (match.Landmark != null) doors.Add(match.Landmark);
                }
                foreach (var door in doors)
                {
                    var reached = 0;
                    foreach (var other in doors)
                        if (other != door && grid.TryRoute(other.DoorPositionInMap, door.DoorPositionInMap, out _)) reached++;
                    Debug.Log($"[WalkGrid] floor={floor} door={door.Id} onGrid={grid.TrySnap(door.DoorPositionInMap, out _, out _)} routesFromOtherDoors={reached}/{doors.Count - 1}");
                }
            }
        }
    }
}
