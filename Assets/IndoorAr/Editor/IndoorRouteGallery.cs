using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace IndoorAr.Editor
{
    static class IndoorRouteGallery
    {
        const int Width = 720;
        const int Height = 440;
        const float OverlayLift = .34f;

        sealed class Route
        {
            public string Label;
            public string Destination;
            public Vector3[] Points;
            public float Length => IndoorWalkGrid.LengthM(Points);

            public Vector3 Sample(float distance, out Vector3 forward)
            {
                for (var i = 1; i < Points.Length; i++)
                {
                    var delta = Points[i] - Points[i - 1];
                    var length = delta.magnitude;
                    if (length == 0f) continue;
                    if (distance <= length || i == Points.Length - 1)
                    {
                        forward = delta / length;
                        return Points[i - 1] + forward * Mathf.Clamp(distance, 0f, length);
                    }
                    distance -= length;
                }
                throw new InvalidOperationException("Cannot sample an empty route.");
            }
        }

        public static void Capture()
        {
            try
            {
                var folder = Path.Combine(Directory.GetCurrentDirectory(), "Captures", "routes");
                Directory.CreateDirectory(folder);
                var json = Resources.Load<TextAsset>("IndoorWalkGrid").text;
                var grids = IndoorWalkGrid.LoadFloors(json);
                var directory = File.ReadAllText("Assets/IndoorNavigation/Data/vec_floors12345.json");
                var gallery = new StringBuilder(@"<!doctype html>
<html lang=""en""><meta charset=""utf-8""><title>Indoor route captures</title>
<style>
body{font:16px system-ui;margin:2rem;background:#151b23;color:#f0f4f9}
article{margin-bottom:2rem} img{width:min(100%,720px);height:auto} a{color:#b4ddff}
</style>
<h1>Indoor route captures</h1>
<p>Cyan shows the planned route. Purple shows the live floor ribbon. Amber shows the walker. Each floor ends with a first-person walk through the scan mesh with the ribbon, guide arrow and destination pin.</p>
");
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                var camera = new GameObject("Gallery camera").AddComponent<Camera>();
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = new Color(.10f, .13f, .18f);
                camera.targetTexture = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32);
                var walkCamera = new GameObject("First-person camera").AddComponent<Camera>();
                walkCamera.clearFlags = CameraClearFlags.SolidColor;
                walkCamera.backgroundColor = new Color(.38f, .44f, .50f);
                walkCamera.fieldOfView = 60f;
                walkCamera.nearClipPlane = .05f;
                walkCamera.farClipPlane = 80f;
                walkCamera.targetTexture = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32);
                RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
                RenderSettings.ambientLight = new Color(.58f, .62f, .66f);
                var light = new GameObject("Gallery light").AddComponent<Light>();
                light.type = LightType.Directional;
                light.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
                var shader = Shader.Find("Sprites/Default");
                var gridMaterial = new Material(shader) { color = new Color(.59f, .85f, 1f, .46f) };
                var routeMaterial = new Material(shader) { color = new Color(.24f, .91f, 1f) };
                var walkerMaterial = new Material(shader) { color = new Color(1f, .66f, .12f) };

                foreach (var floor in JsonUtility.FromJson<IndoorWalkGridData>(json).floors.OrderBy(f => f.floor))
                {
                    var grid = grids[floor.floor];
                    var scan = IndoorWalkGridExport.LoadFloorScan(floor.floor);
                    if (scan == null) throw new InvalidOperationException($"Missing scan for F{floor.floor}.");
                    var overlay = DrawGrid(floor, grid, gridMaterial);
                    gallery.AppendLine($"<section><h2>Floor {floor.floor}</h2>");
                    var routes = RepresentativeRoutes(directory, floor.floor, grid);
                    foreach (var (kind, route) in routes)
                    {
                        var name = $"f{floor.floor}-{kind}";
                        Debug.Log($"[RouteGallery] {name}: {route.Label}");
                        CaptureRoute(folder, name, camera, grid, route, routeMaterial, walkerMaterial);
                        gallery.AppendLine($@"<article><h3>{kind} · {WebUtility.HtmlEncode(route.Label)}</h3>
<img src=""{name}.png"" alt=""{kind} route still""> <img loading=""lazy"" src=""{name}.webp"" alt=""{kind} route animation"">
</article>");
                    }
                    var walk = routes.First(entry => entry.kind == "long");
                    var walkName = $"f{floor.floor}-walk";
                    Debug.Log($"[RouteGallery] {walkName}: {walk.route.Label}");
                    CaptureWalk(folder, walkName, walkCamera, floor.floor, grid, walk.route);
                    gallery.AppendLine($@"<article><h3>First-person walk · {WebUtility.HtmlEncode(walk.route.Label)}</h3>
<img loading=""lazy"" src=""{walkName}.webp"" alt=""first-person walk through floor {floor.floor}"">
</article>");
                    gallery.AppendLine("</section>");
                    Object.DestroyImmediate(overlay.GetComponent<MeshFilter>().sharedMesh);
                    Object.DestroyImmediate(overlay);
                    Object.DestroyImmediate(scan);
                }
                File.WriteAllText(Path.Combine(folder, "index.html"), gallery.ToString());
                camera.targetTexture.Release();
                walkCamera.targetTexture.Release();
                Debug.Log("[RouteGallery] Saved " + folder);
                EditorApplication.Exit(0);
            }
            catch (Exception error)
            {
                Debug.LogException(error);
                EditorApplication.Exit(1);
            }
        }

        static List<(string kind, Route route)> RepresentativeRoutes(string directory, int floor, IndoorWalkGrid grid)
        {
            var doors = IndoorRoomIdentityMatcher.FloorMarkers(directory, floor).FindAll(marker => marker.Type == "door");
            var candidates = new List<Route>();
            for (var i = 0; i < doors.Count; i++)
                for (var j = i + 1; j < doors.Count; j++)
                    if (grid.TryRoute(doors[i].PositionInMap, doors[j].PositionInMap, out var points)
                        && points.Length >= 2 && IndoorWalkGrid.LengthM(points) > 1f)
                        candidates.Add(new Route
                        {
                            Label = $"{doors[i].Id} to {doors[j].Id}",
                            Destination = LiveDoorHud.RoomLabel(doors[j].Id),
                            Points = points
                        });

            var result = new List<(string, Route)>();
            void Pick(string kind, IEnumerable<Route> ordered)
            {
                var route = ordered.FirstOrDefault() ?? throw new InvalidOperationException($"No {kind} route on F{floor}.");
                result.Add((kind, route));
                candidates.Remove(route);
            }

            Pick("short", candidates.OrderBy(route => route.Length));
            Pick("long", candidates.OrderByDescending(route => route.Length));
            Pick("one-turn", candidates.OrderBy(route => Mathf.Abs(route.Points.Length - 3)).ThenBy(route => route.Length));
            Pick("multi-turn", candidates.OrderByDescending(route => route.Points.Length));
            Pick("open-area", candidates.OrderByDescending(route => OpenAreaScore(route, grid)));
            return result;
        }

        static int OpenAreaScore(Route route, IndoorWalkGrid grid)
        {
            // Score how much of a 4 m square around each sample is walkable.
            var best = 0;
            for (var distance = 0f; distance < route.Length; distance += 1f)
            {
                var at = route.Sample(distance, out _);
                var score = 0;
                for (var z = -2; z <= 2; z++)
                    for (var x = -2; x <= 2; x++)
                        if (grid.IsWalkableAt(at + new Vector3(x, 0f, z))) score++;
                best = Math.Max(best, score);
            }
            return best;
        }

        static GameObject DrawGrid(IndoorWalkFloor floor, IndoorWalkGrid grid, Material material)
        {
            var dx = (grid.CenterOf(1, 0) - grid.CenterOf(0, 0)) * .11f;
            var dz = (grid.CenterOf(0, 1) - grid.CenterOf(0, 0)) * .11f;
            var vertices = new List<Vector3>();
            var triangles = new List<int>();
            for (var z = 0; z < floor.height; z++)
                for (var x = 0; x < floor.width; x++)
                {
                    if (!grid.IsWalkable(x, z)) continue;
                    var at = grid.CenterOf(x, z) + Vector3.up * OverlayLift;
                    var i = vertices.Count;
                    vertices.Add(at - dx - dz);
                    vertices.Add(at - dx + dz);
                    vertices.Add(at + dx + dz);
                    vertices.Add(at + dx - dz);
                    triangles.AddRange(new[] { i, i + 1, i + 2, i, i + 2, i + 3 });
                }
            var mesh = new Mesh { indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.SetColors(Enumerable.Repeat(Color.white, vertices.Count).ToArray());
            var overlay = new GameObject("Walkable cell centres");
            overlay.AddComponent<MeshFilter>().sharedMesh = mesh;
            overlay.AddComponent<MeshRenderer>().sharedMaterial = material;
            return overlay;
        }

        static void CaptureRoute(string folder, string name, Camera camera, IndoorWalkGrid grid, Route route,
            Material routeMaterial, Material walkerMaterial)
        {
            var bounds = new Bounds(route.Points[0], Vector3.zero);
            foreach (var point in route.Points) bounds.Encapsulate(point);
            camera.orthographic = true;
            camera.aspect = (float)Width / Height;
            camera.orthographicSize = Mathf.Max(4f, Mathf.Max(bounds.extents.z, bounds.extents.x / camera.aspect) + 2f);
            var at = bounds.center;
            at.y = grid.FloorY + 15f;
            camera.transform.SetPositionAndRotation(at, Quaternion.LookRotation(Vector3.down, Vector3.forward));
            // Clip above the floor band so upper floors and ceilings do not hide the route.
            camera.nearClipPlane = 13.8f;
            camera.farClipPlane = 16f;

            var line = new GameObject("Planned route").AddComponent<LineRenderer>();
            line.sharedMaterial = routeMaterial;
            line.widthMultiplier = .08f;
            line.positionCount = route.Points.Length;
            line.SetPositions(route.Points.Select(point => point + Vector3.up * (OverlayLift + .015f)).ToArray());
            var walker = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            walker.GetComponent<Renderer>().sharedMaterial = walkerMaterial;
            walker.transform.localScale = Vector3.one * .38f;
            using var ribbon = new IndoorRoutePath(null);
            try
            {
                void Draw(float progress, string file)
                {
                    var foot = route.Sample(route.Length * progress, out var forward);
                    foot += Vector3.Cross(Vector3.up, forward) * (.35f * Mathf.Sin(progress * 4f * Mathf.PI));
                    walker.transform.position = foot + Vector3.up * (OverlayLift + .13f);
                    PlaceRibbon(ribbon, grid, route, foot, OverlayLift + .045f, out _);
                    SaveFrame(camera, file);
                }

                Draw(.08f, Path.Combine(folder, name + ".png"));
                SaveAnimation(folder, name, 32, 125, 73, 2_000_000, Draw);
            }
            finally
            {
                Object.DestroyImmediate(line.gameObject);
                Object.DestroyImmediate(walker);
            }
        }

        static void CaptureWalk(string folder, string name, Camera camera, int floor, IndoorWalkGrid grid, Route route)
        {
            var pin = IndoorArRunner.CreatePin(null, out var amber, out var core);
            var motion = pin.GetComponent<IndoorPinMotion>();
            var end = route.Points[route.Points.Length - 1];
            pin.position = new Vector3(end.x, grid.FloorY, end.z);
            var hudObject = new GameObject("First-person HUD");
            var hud = hudObject.AddComponent<IndoorHud>();
            hud.Initialize(camera);
            var canvas = hud.GetComponentInChildren<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.planeDistance = .3f;
            var view = MockIndoorRoute.Snapshot(IndoorHudPreview.DirectionToRoom, floor, IndoorArRunner.PinLabelAnchor(pin));
            view.Destination = route.Destination;
            view.PinLabel = route.Destination;
            view.WorldPin = pin;
            view.FollowingRoute = true;
            using var ribbon = new IndoorRoutePath(null);
            try
            {
                void Draw(float progress, string file)
                {
                    // Hold the last stretch so the destination pin fills the end of the walk.
                    var travel = Mathf.Clamp01(progress / .85f);
                    var distance = Mathf.Lerp(.8f, Mathf.Max(.8f, route.Length - 2f), travel);
                    var foot = route.Sample(distance, out var forward);
                    // One deliberate drift off the centerline: the arrow appears, then clears.
                    foot += Vector3.Cross(Vector3.up, forward) * (Drift(progress) * .58f);
                    var eye = new Vector3(foot.x, grid.FloorY + 1.5f, foot.z);
                    var ahead = route.Sample(Mathf.Min(distance + 2.5f, route.Length), out _);
                    // Tip the camera slightly toward the floor so the ribbon fills the lower half.
                    var look = new Vector3(ahead.x, grid.FloorY + .55f, ahead.z) - eye;
                    camera.transform.SetPositionAndRotation(eye,
                        Quaternion.LookRotation(look.sqrMagnitude > .01f ? look : forward, Vector3.up));
                    ribbon.PlaceHallway(new Vector3(foot.x, grid.FloorY, foot.z), route.Points);
                    view.OffRoute = !GuidanceCue.OnRoute(foot, route.Points);
                    view.ShowArrow = view.OffRoute;
                    var pathPoint = GuidanceCue.NearestPointOnRoute(foot, route.Points);
                    view.ArrowYaw = GuidanceCue.ArrowYawDegrees(camera.transform.forward, eye,
                        new Vector3(pathPoint.x, eye.y, pathPoint.z));
                    view.DistanceM = Mathf.Max(0f, route.Length - distance);
                    view.LabelAnchor = IndoorArRunner.PinLabelAnchor(pin);
                    hud.Show(view, ribbon);
                    motion.Apply(progress * IndoorPinMotion.PeriodSeconds);
                    Canvas.ForceUpdateCanvases();
                    SaveFrame(camera, file);
                }

                SaveAnimation(folder, name, 40, 90, 60, 4_000_000, Draw);
            }
            finally
            {
                Object.DestroyImmediate(hudObject);
                Object.DestroyImmediate(pin.gameObject);
                Object.DestroyImmediate(amber);
                Object.DestroyImmediate(core);
            }
        }

        // 0 on the centerline, 1 fully off it, a short plateau across the middle of the walk.
        static float Drift(float progress)
        {
            const float riseStart = .26f, holdStart = .34f, holdEnd = .50f, end = .64f;
            if (progress <= riseStart || progress >= end) return 0f;
            if (progress < holdStart) return Mathf.SmoothStep(0f, 1f, (progress - riseStart) / (holdStart - riseStart));
            if (progress <= holdEnd) return 1f;
            return 1f - Mathf.SmoothStep(0f, 1f, (progress - holdEnd) / (end - holdEnd));
        }

        static bool PlaceRibbon(IndoorRoutePath ribbon, IndoorWalkGrid grid, Route route, Vector3 foot,
            float lift, out Vector3 waypoint)
        {
            if (!grid.TryNextWaypoint(route.Points, foot, LiveDoorHud.RouteLookAheadM, out waypoint))
            {
                ribbon.HideHallway();
                return false;
            }
            var origin = foot;
            if (!grid.IsWalkableAt(foot)) grid.TryApproach(foot, out origin);
            ribbon.Place(origin, waypoint, grid);
            ribbon.Root.transform.position += Vector3.up * lift;
            ribbon.Root.GetComponent<MeshRenderer>().enabled = true;
            return true;
        }

        static void SaveFrame(Camera camera, string file)
        {
            camera.Render();
            var previous = RenderTexture.active;
            var buffer = camera.targetTexture;
            RenderTexture.active = buffer;
            var image = new Texture2D(buffer.width, buffer.height, TextureFormat.RGB24, false);
            try
            {
                image.ReadPixels(new Rect(0, 0, buffer.width, buffer.height), 0, 0);
                image.Apply();
                File.WriteAllBytes(file, image.EncodeToPNG());
            }
            finally
            {
                Object.DestroyImmediate(image);
                RenderTexture.active = previous;
            }
        }

        static void SaveAnimation(string folder, string name, int count, int frameMs, int quality, long byteLimit,
            Action<float, string> draw)
        {
            var frames = Directory.CreateDirectory(Path.Combine(folder, $".{name}-frames"));
            try
            {
                var output = Path.Combine(folder, name + ".webp");
                var args = new List<string> { "-loop", "0", "-lossy", "-m", "1", "-q", quality.ToString(), "-d", frameMs.ToString() };
                for (var i = 0; i < count; i++)
                {
                    var file = Path.Combine(frames.FullName, $"{i:D3}.png");
                    draw((float)i / count, file);
                    args.Add(Path.GetFileName(file));
                }
                args.Add("-o");
                args.Add("../" + Path.GetFileName(output));
                var homebrew = "/opt/homebrew/bin/img2webp";
                var start = new ProcessStartInfo(File.Exists(homebrew) ? homebrew : "img2webp", string.Join(" ", args))
                {
                    UseShellExecute = false,
                    WorkingDirectory = frames.FullName
                };
                using var encoder = Process.Start(start) ?? throw new InvalidOperationException("Cannot start img2webp.");
                encoder.WaitForExit();
                if (encoder.ExitCode != 0 || !File.Exists(output) || new FileInfo(output).Length > byteLimit)
                    throw new InvalidOperationException($"img2webp failed or exceeded the size limit for {output}.");
            }
            finally
            {
                frames.Delete(true);
            }
        }
    }
}
