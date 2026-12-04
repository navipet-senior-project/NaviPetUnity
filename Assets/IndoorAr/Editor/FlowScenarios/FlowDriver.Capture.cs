using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace IndoorAr.Editor.FlowScenarios
{
    // Checkpoint PNG: left the phone-sized AR walk view (scan mesh, live ribbon, pin, HUD), right an
    // overhead map of the shown route (cyan), the user (amber dot + heading), route start (white) and end (red).
    public sealed partial class FlowDriver
    {
        public const string CaptureFolder = "docs/pr-captures/115-flow";
        const int Width = 720, Height = 1280;
        const int OverheadLayer = 30; // only the overhead camera draws the map overlay
        const int UiLayer = 5;

        readonly Dictionary<int, GameObject> _scans = new();
        bool _capture;
        string _root;
        RenderTexture _arTexture, _mapTexture;
        Camera _overhead;
        Light _light;
        Material _routeMaterial, _userMaterial, _endMaterial, _startMaterial;
        Font _font;

        void SetUpCapture(string projectRoot)
        {
            _capture = true;
            _root = projectRoot;
            _arTexture = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32);
            _mapTexture = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32);
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(.58f, .62f, .66f);
            _light = new GameObject("Flow light").AddComponent<Light>();
            _light.type = LightType.Directional;
            _light.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
            _overhead = new GameObject("Flow overhead camera").AddComponent<Camera>();
            _overhead.clearFlags = CameraClearFlags.SolidColor;
            _overhead.backgroundColor = new Color(.10f, .13f, .18f);
            _overhead.orthographic = true;
            _overhead.aspect = (float)Width / Height;
            _overhead.cullingMask = ~(1 << UiLayer);
            _overhead.targetTexture = _mapTexture;
            _overhead.enabled = false;
            var shader = Shader.Find("Sprites/Default");
            _routeMaterial = new Material(shader) { color = new Color(.24f, .91f, 1f) };
            _userMaterial = new Material(shader) { color = new Color(1f, .66f, .12f) };
            _endMaterial = new Material(shader) { color = new Color(1f, .25f, .3f) };
            _startMaterial = new Material(shader) { color = Color.white };
           
            _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        }

        void PrepareArCamera()
        {
            Camera.clearFlags = CameraClearFlags.SolidColor;
            Camera.backgroundColor = new Color(.38f, .44f, .50f);
            Camera.fieldOfView = 60f;
            Camera.nearClipPlane = .05f;
            Camera.farClipPlane = 80f;
            Camera.cullingMask = ~(1 << OverheadLayer);
            Camera.targetTexture = _arTexture;
            Camera.enabled = false;
        }

        /// <summary>Writes the checkpoint PNG and returns its project-relative path, or null when not rendering.</summary>
        public string Capture(string name, bool pass)
        {
            if (!_capture || Runner == null) return null;
            var floor = Plan?.Route != null && Plan.Floor > 0 ? Plan.Floor : PoseFloor > 0 ? PoseFloor : FloorOf(Launch.Near);
            var image = new Texture2D(Width * 2, Height, TextureFormat.RGB24, false);
            var overlay = new List<GameObject>();
            try
            {
                LoadScan(floor);
                if (Hud != null)
                {
                    var canvas = Hud.GetComponentInChildren<Canvas>(true);
                    canvas.renderMode = RenderMode.ScreenSpaceCamera;
                    canvas.worldCamera = Camera;
                    canvas.planeDistance = .3f;
                }
                Canvas.ForceUpdateCanvases();
                Grab(Camera, image, 0);

                DrawMap(floor, name, pass, overlay);
                Canvas.ForceUpdateCanvases();
                Grab(_overhead, image, Width);

                var relative = $"{CaptureFolder}/{Scenario.Id}/{name}.png";
                var file = Path.Combine(_root, relative);
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllBytes(file, image.EncodeToPNG());
                return relative;
            }
            finally
            {
                foreach (var item in overlay) Object.DestroyImmediate(item);
                Object.DestroyImmediate(image);
                if (Hud != null) Hud.GetComponentInChildren<Canvas>(true).renderMode = RenderMode.ScreenSpaceOverlay;
            }
        }

        static void Grab(Camera camera, Texture2D image, int x)
        {
            camera.Render();
            var previous = RenderTexture.active;
            RenderTexture.active = camera.targetTexture;
            image.ReadPixels(new Rect(0, 0, Width, Height), x, 0);
            image.Apply();
            RenderTexture.active = previous;
        }

        // Floors 1+2 and 3+4 share one scan mesh; scans sit in map coordinates under the map origin.
        void LoadScan(int floor)
        {
            var group = floor <= 2 ? 0 : floor <= 4 ? 1 : 2;
            if (_scans.ContainsKey(group)) return;
            var scan = IndoorWalkGridExport.LoadFloorScan(floor);
            if (scan == null) throw new System.InvalidOperationException($"missing scan for floor {floor}");
            scan.transform.SetParent(Map, false);
            _scans[group] = scan;
        }

        void DrawMap(int floor, string name, bool pass, List<GameObject> overlay)
        {
            var floorY = Grids[floor].FloorY;
            var lift = floorY + .15f;
            var route = Plan?.Route;
            var user = CameraInMap;
            var bounds = new Bounds(new Vector3(user.x, 0f, user.z), Vector3.zero);
            if (route != null) foreach (var point in route) bounds.Encapsulate(new Vector3(point.x, 0f, point.z));
            if (FloorOf(Launch.Door) == floor) bounds.Encapsulate(new Vector3(Door.x, 0f, Door.z));
            _overhead.orthographicSize = Mathf.Max(6f, Mathf.Max(bounds.extents.z, bounds.extents.x / _overhead.aspect) + 3f);
            _overhead.nearClipPlane = 13.8f; // clip above the floor band so ceilings and upper floors do not hide the route
            _overhead.farClipPlane = 16f;
            _overhead.transform.SetPositionAndRotation(Map.TransformPoint(new Vector3(bounds.center.x, floorY + 15f, bounds.center.z)),
                Map.rotation * Quaternion.LookRotation(Vector3.down, Vector3.forward));
            var scale = _overhead.orthographicSize / 10f;

            GameObject Mark(PrimitiveType shape, Vector3 at, float size, Material material)
            {
                var mark = GameObject.CreatePrimitive(shape);
                mark.layer = OverheadLayer;
                mark.GetComponent<Renderer>().sharedMaterial = material;
                mark.transform.SetPositionAndRotation(Map.TransformPoint(new Vector3(at.x, lift + .1f, at.z)), Map.rotation);
                mark.transform.localScale = Vector3.one * size * scale;
                overlay.Add(mark);
                return mark;
            }

            void Line(IEnumerable<Vector3> points, float width, Material material)
            {
                var line = new GameObject("Flow map line").AddComponent<LineRenderer>();
                line.gameObject.layer = OverheadLayer;
                line.sharedMaterial = material;
                line.widthMultiplier = width * scale;
                var flat = points.Select(p => Map.TransformPoint(new Vector3(p.x, lift, p.z))).ToArray();
                line.positionCount = flat.Length;
                line.SetPositions(flat);
                overlay.Add(line.gameObject);
            }

            IReadOnlyList<Vector3> shown = Scenario.CaptureTrimmedRibbon
                ? Field<IndoorRoutePath>(Runner, "_path")?.Centerline
                : route;
            if (shown is { Count: >= 2 })
            {
                Line(shown, .22f, _routeMaterial);
                Mark(PrimitiveType.Sphere, shown[0], .45f, _startMaterial);
                Mark(PrimitiveType.Sphere, shown[^1], .7f, _endMaterial);
            }
            else if (FloorOf(Launch.Door) == floor) Mark(PrimitiveType.Sphere, Door, .7f, _endMaterial);
            Mark(PrimitiveType.Sphere, user, .8f, _userMaterial);
            var heading = Map.InverseTransformDirection(Camera.transform.forward);
            heading = new Vector3(heading.x, 0f, heading.z).normalized;
            Line(new[] { user, user + heading * 1.6f * scale }, .2f, _userMaterial);

            overlay.Add(Caption(name, pass, floor));
        }

        GameObject Caption(string name, bool pass, int floor)
        {
            var canvasObject = new GameObject("Flow caption", typeof(RectTransform), typeof(Canvas)) { layer = OverheadLayer };
            var canvas = canvasObject.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceCamera;
            canvas.worldCamera = _overhead;
            canvas.planeDistance = 14f;
            var band = new GameObject("Band", typeof(RectTransform), typeof(Image)) { layer = OverheadLayer };
            band.transform.SetParent(canvasObject.transform, false);
            band.GetComponent<Image>().color = new Color(0f, 0f, 0f, .72f);
            var rect = (RectTransform)band.transform;
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(.5f, 1f);
            rect.sizeDelta = new Vector2(0f, 190f);
            var textObject = new GameObject("Text", typeof(RectTransform), typeof(Text)) { layer = OverheadLayer };
            textObject.transform.SetParent(band.transform, false);
            var text = textObject.GetComponent<Text>();
            text.font = _font;
            text.fontSize = 30;
            text.color = Color.white;
            text.alignment = TextAnchor.UpperLeft;
            text.horizontalOverflow = HorizontalWrapMode.Wrap;
            var verdict = pass ? "<color=#5BE37D>PASS</color>" : "<color=#FF5A64>FAIL</color>";
            text.text = $"<b>{Scenario.Id} {name}</b>  {verdict}\n" +
                $"floor {floor} · route {(Plan?.Route != null ? ConnectorName() : "none")} · {Session?.State}\n" +
                "<color=#3DE8FF>route</color> · <color=#FFA81F>you</color> · white start · <color=#FF4050>end</color>";
            var textRect = (RectTransform)textObject.transform;
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.offsetMin = new Vector2(24f, 12f);
            textRect.offsetMax = new Vector2(-24f, -16f);
            return canvasObject;
        }

        void TearDownCapture()
        {
            if (!_capture) return;
            Object.DestroyImmediate(_overhead.gameObject);
            Object.DestroyImmediate(_light.gameObject);
            foreach (var material in new[] { _routeMaterial, _userMaterial, _endMaterial, _startMaterial })
                Object.DestroyImmediate(material);
            _arTexture.Release();
            _mapTexture.Release();
            _capture = false;
        }
    }
}
