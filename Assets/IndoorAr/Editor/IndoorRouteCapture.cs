using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace IndoorAr.Editor
{
    static class IndoorRouteCapture
    {
        public static void Capture() => Capture(arrivalsOnly: false);

        public static void CaptureFloorThreeArrivals() => Capture(arrivalsOnly: true);

        /// <summary>The live hallway ribbon bending onto a stair flight while the walker drifts off it (#137).</summary>
        public static void CaptureStairsAndSideStep() => Capture(arrivalsOnly: false, stairsAndSideStep: true);

        static void Capture(bool arrivalsOnly, bool stairsAndSideStep = false)
        {
            try
            {
                var folder = Environment.GetEnvironmentVariable("NAVIPET_HUD_SHOTS");
                if (string.IsNullOrEmpty(folder)) throw new InvalidOperationException("NAVIPET_HUD_SHOTS is required");
                Directory.CreateDirectory(folder);
                var data = Resources.Load<TextAsset>("IndoorWalkGrid").text;
                var directory = File.ReadAllText("Assets/IndoorNavigation/Data/vec_floors12345.json");
                var floors = JsonUtility.FromJson<IndoorWalkGridData>(data).floors.ToDictionary(f => f.floor);
                var grids = IndoorWalkGrid.LoadFloors(data);
                var stairs = new IndoorStairsLeg(Resources.Load<TextAsset>("IndoorStairs")?.text);
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                var camera = new GameObject("Route capture camera").AddComponent<Camera>();
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(.10f, .13f, .18f);
                camera.orthographic = true;
                camera.targetTexture = new RenderTexture(1280, 640, 24, RenderTextureFormat.ARGB32);
                var gridMaterial = new Material(Shader.Find("Sprites/Default")) { color = new Color(.38f, .45f, .53f) };
                var markerMaterial = new Material(Shader.Find("Sprites/Default")) { color = new Color(1f, .72f, .3f) };
                if (stairsAndSideStep)
                    CaptureStairsAndSideStep(folder, camera, gridMaterial, markerMaterial, floors, grids, directory, stairs);
                else if (arrivalsOnly)
                {
                    var target = IndoorRoomIdentityMatcher.MatchSign("VEC330", directory).Landmark.DoorPositionInMap;
                    var stairStart = IndoorRoomIdentityMatcher.FloorConnectors(directory, 1)
                        .Find(c => c.Id == "VECstairsF1A").PositionInMap;
                    var elevatorStart = IndoorRoomIdentityMatcher.FloorConnectors(directory, 1)
                        .Find(c => c.Id == "VECelev1").PositionInMap + Vector3.right * 3f;
                    foreach (var (start, type) in new[] { (stairStart, "stairs"), (elevatorStart, "elevator") })
                        CaptureScenario(folder, camera, gridMaterial, markerMaterial, floors, grids, directory,
                            stairs, 1, 3, start, target, type, arrivalsOnly: true);
                }
                else foreach (var (from, to, startId, targetId) in new[] { (3, 5, "VEC331", "VEC523"), (5, 3, "VEC523", "VEC331") })
                {
                    var start = IndoorRoomIdentityMatcher.MatchSign(startId, directory).Landmark.DoorPositionInMap;
                    var target = IndoorRoomIdentityMatcher.MatchSign(targetId, directory).Landmark.DoorPositionInMap;
                    foreach (var type in new[] { "stairs", "elevator" })
                        CaptureScenario(folder, camera, gridMaterial, markerMaterial, floors, grids, directory,
                            stairs, from, to, start, target, type);
                }
                camera.targetTexture.Release();
                Object.DestroyImmediate(gridMaterial);
                Object.DestroyImmediate(markerMaterial);
                EditorApplication.Exit(0);
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                EditorApplication.Exit(1);
            }
        }

        static void CaptureScenario(string folder, Camera camera, Material gridMaterial, Material markerMaterial,
            Dictionary<int, IndoorWalkFloor> floors, Dictionary<int, IndoorWalkGrid> grids, string directory,
            IndoorStairsLeg stairs, int from, int to, Vector3 start, Vector3 target, string type, bool arrivalsOnly = false)
        {
            Vector3 entry, exit;
            Vector3[] approach, flightPoints = null, onward = null;
            string stairwell = null;
            if (type == "stairs")
            {
                if (!stairs.TryPlan(from, to, start, target, grids[from], grids[to], out var route))
                    throw new InvalidOperationException($"No stairs route from floor {from} to {to}.");
                stairwell = route.Stairwell;
                flightPoints = route.Points;
                approach = route.Approach;
                onward = route.Exit;
                entry = StairMarker(directory, from, stairwell);
                exit = StairMarker(directory, to, stairwell);
            }
            else
            {
                if (!IndoorElevatorLeg.TryPlan(directory, from, to, start, target, grids[from], grids[to], out var route))
                    throw new InvalidOperationException($"No elevator route from floor {from} to {to}.");
                entry = route.EntryMarker;
                exit = route.ExitMarker;
                approach = route.PathForFloor(from);
                route.ConfirmExit(to, to);
                onward = route.PathForFloor(to);
            }
            if (arrivalsOnly)
            {
                using var shot = new Shot(camera, gridMaterial, markerMaterial);
                var bounds = new Bounds(exit, Vector3.zero);
                bounds.Encapsulate(target);
                bounds.Expand(new Vector3(8f, 0f, 8f));
                shot.Grid(floors[to], grids[to], bounds);
                shot.Path(onward, grids[to]);
                shot.Marker(exit, floors[to].floorY);
                shot.Marker(target, floors[to].floorY);
                shot.Save(Path.Combine(folder, $"{type}-f3.png"), bounds, Vector3.up, Vector3.forward);
                return;
            }

            var prefix = Path.Combine(folder, $"f{from}-f{to}-{type}");
            for (var floor = Math.Min(from, to); floor <= Math.Max(from, to); floor++)
            {
                var grid = floors[floor];
                var bounds = GridBounds(grid, grids[floor]);
                var route = floor == from ? approach : floor == to ? onward : null;
                using var shot = new Shot(camera, gridMaterial, markerMaterial);
                shot.Grid(grid, grids[floor], bounds);
                shot.Path(route, grids[floor]);
                if (stairwell != null && floor != to
                    && stairs.TryGetPoints(stairwell, floor, floor + Math.Sign(to - from), out var span))
                    shot.Path(span, null);
                if (floor == from) shot.Marker(start, grid.floorY);
                if (floor == to) shot.Marker(target, grid.floorY);
                if (floor == from) shot.Marker(entry, grid.floorY);
                if (floor == to) shot.Marker(exit, grid.floorY);
                shot.Save(prefix + $"-floor{floor}.png", bounds, Vector3.up, Vector3.forward);
            }

            entry.y = floors[from].floorY;
            exit.y = floors[to].floorY;
            var side = new Bounds(entry, Vector3.zero);
            side.Encapsulate(exit);
            if (flightPoints != null)
                foreach (var p in flightPoints) side.Encapsulate(p);
            side.Expand(new Vector3(10f, 1.5f, 10f));
            using var detail = new Shot(camera, gridMaterial, markerMaterial);
            for (var floor = Math.Min(from, to); floor <= Math.Max(from, to); floor++)
                detail.Grid(floors[floor], grids[floor], side);
            detail.Path(approach.Where(p => side.Contains(p)).ToArray(), grids[from]);
            detail.Path(flightPoints, null);
            detail.Marker(entry, entry.y);
            detail.Marker(exit, exit.y);
            var angle = type == "stairs" ? new Vector3(.25f, .45f, -1f) : new Vector3(.6f, .35f, -1f);
            detail.Save(prefix + "-side.png", side, angle.normalized, Vector3.up);
        }

        static void CaptureStairsAndSideStep(string folder, Camera camera, Material gridMaterial, Material markerMaterial,
            Dictionary<int, IndoorWalkFloor> floors, Dictionary<int, IndoorWalkGrid> grids, string directory, IndoorStairsLeg stairs)
        {
            const int from = 3, to = 5;
            var start = IndoorRoomIdentityMatcher.MatchSign("VEC331", directory).Landmark.DoorPositionInMap;
            var target = IndoorRoomIdentityMatcher.MatchSign("VEC523", directory).Landmark.DoorPositionInMap;
            if (!stairs.TryPlan(from, to, start, target, grids[from], grids[to], out var route))
                throw new InvalidOperationException($"No stairs route from floor {from} to {to}.");
            var approach = route.Approach;
            var flight = route.Points;
            // Stand a metre to the side of the longest hallway leg, so the side-step strip joins the ribbon.
            var leg = Enumerable.Range(1, approach.Length - 1)
                .OrderByDescending(i => Vector3.Distance(approach[i - 1], approach[i])).First();
            var legStart = approach[leg - 1];
            var legEnd = approach[leg];
            var across = Vector3.Cross(Vector3.up, (legEnd - legStart).normalized);
            var pose = Vector3.Lerp(legStart, legEnd, .5f) + across + Vector3.up * 1.6f;

            using var shot = new Shot(camera, gridMaterial, markerMaterial);
            var path = new IndoorRoutePath(null);
            path.StoreStairs(flight);
            path.PlaceHallway(pose, IndoorRouteProgress.Hallway(approach, pose), grids[from]);
            path.BuildStairs();
            shot.Route(path);

            var bounds = new Bounds(pose - Vector3.up * 1.6f, Vector3.zero);
            bounds.Encapsulate(approach[^1]);
            bounds.Encapsulate(flight[1]);
            bounds.Expand(new Vector3(1f, .5f, 1f));
            // The floor draws under the ribbon whatever the transparent sort says.
            gridMaterial.renderQueue = 2999;
            shot.Grid(floors[from], grids[from], bounds);
            shot.Save(Path.Combine(folder, "stairs-side-step.png"), bounds, new Vector3(.3f, 1f, -.6f).normalized, Vector3.up);
        }

        static Vector3 StairMarker(string directory, int floor, string well)
        {
            IndoorRoutePlan.TryStairsMarker(directory, floor, well, out var position);
            return position;
        }

        static Bounds GridBounds(IndoorWalkFloor floor, IndoorWalkGrid grid)
        {
            var center = grid.CenterOf(0, 0);
            var col = grid.CenterOf(1, 0) - center;
            var row = grid.CenterOf(0, 1) - center;
            var origin = center - (col + row) * .5f;
            var bounds = new Bounds(origin, Vector3.zero);
            bounds.Encapsulate(origin + col * floor.width);
            bounds.Encapsulate(origin + row * floor.height);
            bounds.Encapsulate(origin + col * floor.width + row * floor.height);
            return bounds;
        }

        sealed class Shot : IDisposable
        {
            readonly Camera _camera;
            readonly Material _gridMaterial;
            readonly Material _markerMaterial;
            readonly List<GameObject> _objects = new();
            readonly List<IndoorRoutePath> _paths = new();

            public Shot(Camera camera, Material gridMaterial, Material markerMaterial)
            {
                _camera = camera;
                _gridMaterial = gridMaterial;
                _markerMaterial = markerMaterial;
            }

            public void Grid(IndoorWalkFloor floor, IndoorWalkGrid grid, Bounds crop)
            {
                var vertices = new List<Vector3>();
                var faces = new List<int>();
                var center = grid.CenterOf(0, 0);
                var col = grid.CenterOf(1, 0) - center;
                var row = grid.CenterOf(0, 1) - center;
                var min = crop.min;
                var max = crop.max;
                bool InCrop(Vector3 cell) => cell.x >= min.x && cell.x <= max.x && cell.z >= min.z && cell.z <= max.z;
                for (var z = 0; z < floor.height; z++)
                {
                    for (var x = 0; x < floor.width; x++)
                    {
                        var cell = grid.CenterOf(x, z);
                        if (!grid.IsWalkable(x, z) || !InCrop(cell)) continue;
                        var first = x;
                        while (grid.IsWalkable(x + 1, z) && InCrop(grid.CenterOf(x + 1, z))) x++;
                        Quad(vertices, faces, cell - (col + row) * .5f, col * (x - first + 1), row);
                    }
                }
                AddMesh("Walk grid " + floor.floor, vertices, faces, _gridMaterial);
            }

            public void Marker(Vector3 at, float floorY)
            {
                var vertices = new List<Vector3>();
                var faces = new List<int>();
                Quad(vertices, faces, new Vector3(at.x - .22f, floorY + .03f, at.z - .22f),
                    Vector3.right * .44f, Vector3.forward * .44f);
                AddMesh("Directory marker", vertices, faces, _markerMaterial);
            }

            public void Path(Vector3[] points, IndoorWalkGrid grid)
            {
                if (points == null) return;
                for (var i = 1; i < points.Length; i++)
                {
                    var path = new IndoorRoutePath(null);
                    if (grid == null) path.PlaceSlope(points[i - 1], points[i]);
                    else path.Place(points[i - 1], points[i], grid);
                    path.Root.GetComponent<MeshRenderer>().enabled = true;
                    _paths.Add(path);
                }
            }

            public void Route(IndoorRoutePath path) => _paths.Add(path);

            public void Save(string file, Bounds bounds, Vector3 offset, Vector3 up)
            {
                _camera.transform.position = bounds.center + offset * 80f;
                _camera.transform.rotation = Quaternion.LookRotation(-offset, up);
                var right = _camera.transform.right;
                var vertical = _camera.transform.up;
                var size = bounds.extents;
                float Extent(Vector3 axis) => Mathf.Abs(axis.x) * size.x + Mathf.Abs(axis.y) * size.y + Mathf.Abs(axis.z) * size.z;
                _camera.aspect = 2f;
                _camera.orthographicSize = Mathf.Max(Extent(vertical), Extent(right) / _camera.aspect) + 1f;
                // Live routes draw only the strips the camera sees.
                foreach (var path in _paths) path.RefreshVisibility(_camera);
                _camera.Render();
                var previous = RenderTexture.active;
                RenderTexture.active = _camera.targetTexture;
                var image = new Texture2D(1280, 640, TextureFormat.RGB24, false);
                try
                {
                    image.ReadPixels(new Rect(0, 0, 1280, 640), 0, 0);
                    image.Apply();
                    File.WriteAllBytes(file, image.EncodeToPNG());
                }
                finally
                {
                    Object.DestroyImmediate(image);
                    RenderTexture.active = previous;
                }
            }

            void AddMesh(string name, List<Vector3> vertices, List<int> faces, Material material)
            {
                var obj = new GameObject(name);
                var mesh = new Mesh { name = name };
                mesh.SetVertices(vertices);
                mesh.SetTriangles(faces, 0);
                mesh.SetColors(Enumerable.Repeat(Color.white, vertices.Count).ToArray());
                obj.AddComponent<MeshFilter>().sharedMesh = mesh;
                obj.AddComponent<MeshRenderer>().sharedMaterial = material;
                _objects.Add(obj);
            }

            static void Quad(List<Vector3> vertices, List<int> faces, Vector3 origin, Vector3 width, Vector3 depth)
            {
                var i = vertices.Count;
                vertices.Add(origin);
                vertices.Add(origin + depth);
                vertices.Add(origin + width + depth);
                vertices.Add(origin + width);
                faces.AddRange(new[] { i, i + 1, i + 2, i, i + 2, i + 3 });
            }

            public void Dispose()
            {
                foreach (var path in _paths) path.Dispose();
                foreach (var obj in _objects)
                {
                    Object.DestroyImmediate(obj.GetComponent<MeshFilter>().sharedMesh);
                    Object.DestroyImmediate(obj);
                }
            }
        }
    }
}
