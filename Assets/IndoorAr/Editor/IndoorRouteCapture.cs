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
        public static void Capture()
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
                foreach (var (from, to, startId, targetId) in new[] { (3, 5, "VEC331", "VEC523"), (5, 3, "VEC523", "VEC331") })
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
            IndoorStairsLeg stairs, int from, int to, Vector3 start, Vector3 target, string type)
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
            else (entry, exit, approach) = ElevatorApproach(directory, grids, from, to, start, target);
            var prefix = Path.Combine(folder, $"f{from}-f{to}-{type}");
            for (var floor = Math.Min(from, to); floor <= Math.Max(from, to); floor++)
            {
                var grid = floors[floor];
                var bounds = GridBounds(grid);
                var route = floor == from ? approach : floor == to ? onward : null;
                using var shot = new Shot(camera, gridMaterial, markerMaterial);
                shot.Grid(grid, bounds);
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
                detail.Grid(floors[floor], side);
            detail.Path(approach.Where(p => side.Contains(p)).ToArray(), grids[from]);
            detail.Path(flightPoints, null);
            detail.Marker(entry, entry.y);
            detail.Marker(exit, exit.y);
            var angle = type == "stairs" ? new Vector3(.25f, .45f, -1f) : new Vector3(.6f, .35f, -1f);
            detail.Save(prefix + "-side.png", side, angle.normalized, Vector3.up);
        }

        static Vector3 StairMarker(string directory, int floor, string well) =>
            IndoorRoomIdentityMatcher.FloorConnectors(directory, floor).Find(c => c.Id == $"VECstairsF{floor}{well}").PositionInMap;

        // Elevator guidance ends at the departure door. The exit door is shown for reference.
        static (Vector3 Entry, Vector3 Exit, Vector3[] Approach) ElevatorApproach(string directory,
            Dictionary<int, IndoorWalkGrid> grids, int from, int to, Vector3 start, Vector3 target)
        {
            var landings = IndoorRoomIdentityMatcher.FloorConnectors(directory, to);
            var best = (Entry: Vector3.zero, Exit: Vector3.zero, Approach: (Vector3[])null);
            foreach (var connector in IndoorRoomIdentityMatcher.FloorConnectors(directory, from))
            {
                if (connector.Type != "elevator") continue;
                var landing = landings.Find(c => c.Id == "VECelev" + to + connector.Id[^1]);
                if (landing.Id == null || !grids[to].TryApproach(landing.PositionInMap, out var at)
                    || !grids[to].TryRoute(at, target, out var onward)
                    || !grids[to].TryNextWaypoint(onward, at, LiveDoorHud.RouteLookAheadM, out _)
                    || !grids[from].TryRoute(start, connector.PositionInMap, out var route)) continue;
                if (best.Approach == null || IndoorWalkGrid.LengthM(route) < IndoorWalkGrid.LengthM(best.Approach))
                    best = (connector.PositionInMap, landing.PositionInMap, route);
            }
            if (best.Approach == null) throw new InvalidOperationException($"No elevator route from floor {from} to {to}.");
            return best;
        }

        static Bounds GridBounds(IndoorWalkFloor floor)
        {
            var min = new Vector3(floor.originX, floor.floorY, floor.originZ);
            var size = new Vector3(floor.width * floor.cell, 0, floor.height * floor.cell);
            return new Bounds(min + size * .5f, size);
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

            public void Grid(IndoorWalkFloor floor, Bounds crop)
            {
                var vertices = new List<Vector3>();
                var faces = new List<int>();
                for (var z = 0; z < floor.height; z++)
                {
                    var atZ = floor.originZ + z * floor.cell;
                    if (atZ < crop.min.z || atZ >= crop.max.z) continue;
                    for (var x = 0; x < floor.width; x++)
                    {
                        var atX = floor.originX + x * floor.cell;
                        if (atX < crop.min.x || atX >= crop.max.x || floor.rows[z][x] != '1') continue;
                        var first = x;
                        while (x + 1 < floor.width && floor.originX + (x + 1) * floor.cell < crop.max.x
                            && floor.rows[z][x + 1] == '1') x++;
                        Quad(vertices, faces, atX, atZ, (x - first + 1) * floor.cell, floor.cell, floor.floorY);
                    }
                }
                AddMesh("Walk grid " + floor.floor, vertices, faces, _gridMaterial);
            }

            public void Marker(Vector3 at, float floorY)
            {
                var vertices = new List<Vector3>();
                var faces = new List<int>();
                Quad(vertices, faces, at.x - .22f, at.z - .22f, .44f, .44f, floorY + .03f);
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

            static void Quad(List<Vector3> vertices, List<int> faces, float x, float z, float width, float depth, float y)
            {
                var i = vertices.Count;
                vertices.Add(new Vector3(x, y, z));
                vertices.Add(new Vector3(x, y, z + depth));
                vertices.Add(new Vector3(x + width, y, z + depth));
                vertices.Add(new Vector3(x + width, y, z));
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
