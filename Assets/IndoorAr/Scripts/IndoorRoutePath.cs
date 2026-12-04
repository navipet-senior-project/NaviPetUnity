using System;
using System.Collections.Generic;
using UnityEngine;

namespace IndoorAr
{
    /// <summary>
    /// An Aqua Splash shimmer ribbon along the remaining hallway route and any connected stair flights.
    /// The route is already in the MapSpace frame, so the ribbon is parented to MapSpace and follows its alignment.
    /// It draws only the route it is given: no route, no ribbon.
    /// </summary>
    public sealed class IndoorRoutePath : IDisposable
    {
        public const float WidthM = .7f;
        // Above the scan mesh's uneven floor, so the ribbon reads as one strip.
        public const float LiftM = .07f;
        public const float TileM = 1f;
        const float DashTileM = .35f;
        // A ribbon counts as on screen only when the path covers about this share of the view; a clipped sliver still needs the arrow.
        const float VisibleScreenShare = .05f;
        // A quad clipped by six planes gains at most one vertex each: four plus six.
        const int MaxClipPoints = 10;
        // A walker creeping forward must not rebuild the strip until the geometry moves this far.
        const float RebuildEpsilonM = .01f;

        readonly GameObject _object;
        readonly Mesh _mesh;
        readonly MeshRenderer _renderer;
        readonly Material _material;
        readonly Texture2D _texture;
        // The stair strip borrows the hallway's material; only the creator destroys it.
        readonly bool _ownsMaterial;
        readonly Plane[] _frustum = new Plane[6];
        readonly Vector3[] _clipA = new Vector3[MaxClipPoints];
        readonly Vector3[] _clipB = new Vector3[MaxClipPoints];
        readonly List<Vector3> _center = new List<Vector3>();
        Vector3[] _left = Array.Empty<Vector3>();
        Vector3[] _right = Array.Empty<Vector3>();
        Vector3[] _lifted = Array.Empty<Vector3>();
        Vector3[] _builtCenter = Array.Empty<Vector3>();
        float _builtTileM;
        // Bends ahead stay fixed while the projected foot advances along the same leg.
        readonly List<Vector3> _hallwayShape = new List<Vector3>();
        readonly List<Vector3> _hallTail = new List<Vector3>();
        readonly Vector3[] _straight = new Vector3[2];
        Vector3[] _hallRoute;
        Vector3[] _hallArc;
        Vector3 _hallFoot;
        int _hallLegEnd;
        Vector3? _hallStairTrim;
        IndoorWalkGrid _hallGrid;
        Vector3[] _hallStairs;
        readonly bool _dashed;
        IndoorRoutePath _sideStep;
        IndoorRoutePath _stairPath;
        Vector3[] _stairs;
        Vector3[] _builtStairs;
        Vector3? _stairsTrim;
        Vector3? _builtStairsTrim;

        public GameObject Root => _object;

        /// <summary>The strip centreline in map space; tests read it to check the turn.</summary>
        internal IReadOnlyList<Vector3> Centerline => _center;

        internal bool HasGeometry => _object.activeSelf || _stairPath?.HasGeometry == true || _sideStep?.HasGeometry == true;

        /// <summary>How many times this strip uploaded a new mesh, so tests can prove an unchanged frame is skipped.</summary>
        internal int RebuildCount { get; private set; }

        internal int StairRebuildCount => _stairPath?.RebuildCount ?? 0;
        internal GameObject StairRoot => _stairPath?.Root;

        /// <summary>Radius of the last hallway bend, or 0 when the corner had to stay sharp.</summary>
        internal float CornerRadiusM { get; private set; }

        public IndoorRoutePath(Transform mapSpace) : this(mapSpace, null) { }

        IndoorRoutePath(Transform mapSpace, Material sharedMaterial, bool dashed = false)
        {
            _dashed = dashed;
            _object = new GameObject("Route path");
            _object.transform.SetParent(mapSpace, false);
            _mesh = new Mesh { name = "Route path" };
            _material = sharedMaterial;
            _ownsMaterial = sharedMaterial == null;
            if (_ownsMaterial && dashed)
            {
                var shader = Shader.Find("Sprites/Default"); // unlit and alpha blended
                if (shader != null)
                {
                    _texture = DashTexture();
                    _material = new Material(shader) { mainTexture = _texture, name = "Side step dashes" };
                }
            }
            else if (_ownsMaterial)
            {
                // Loaded from Resources so device builds include the shader.
                var shader = Resources.Load<Shader>("RouteShimmer");
                if (shader != null) _material = new Material(shader) { name = "Route shimmer" };
            }
            _object.AddComponent<MeshFilter>().sharedMesh = _mesh;
            _renderer = _object.AddComponent<MeshRenderer>();
            _renderer.sharedMaterial = _material;
            _renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _renderer.receiveShadows = false;
            _renderer.enabled = false;
            _object.SetActive(false);
        }

        public void Place(Vector3 start, Vector3 end, IndoorWalkGrid grid = null)
        {
            HideHallwayExtras();
            if (Finite(start)) start.y = end.y;
            PlaceStraight(start, end, grid);
        }

        internal void PlaceHallway(Vector3 camera, IndoorRouteProgress progress, IndoorWalkGrid grid = null)
        {
            if (!progress.HasTarget)
            {
                HideHallway();
                return;
            }

            var route = progress.Points;
            var next = progress.LegEndIndex;
            var foot = progress.Foot;
            var changedLeg = !ReferenceEquals(_hallRoute, route) || _hallLegEnd != next
                || !ReferenceEquals(_hallGrid, grid) || !ReferenceEquals(_hallStairs, _stairs);
            if (changedLeg) PrepareHallway(route, next, grid);
            _stairsTrim = _hallStairTrim;

            if (changedLeg || !_object.activeSelf || (_hallFoot - foot).sqrMagnitude > RebuildEpsilonM * RebuildEpsilonM)
            {
                _hallFoot = foot;
                _hallwayShape.Clear();
                _hallwayShape.Add(foot);
                if (_hallArc != null)
                {
                    var enter = (route[next] - route[next - 1]).normalized;
                    foreach (var point in _hallArc)
                        if (Vector3.Dot(point - foot, enter) >= 0f) _hallwayShape.Add(point);
                }
                _hallwayShape.AddRange(_hallTail);
                PlaceStrip(_hallwayShape, TileM);
            }

            if (progress.HasDriftConnector)
            {
                _sideStep ??= new IndoorRoutePath(_object.transform.parent, null, dashed: true);
                camera.y = foot.y;
                _sideStep.PlaceStraight(camera, foot, null);
            }
            else _sideStep?.HideHallway();
        }

        void PrepareHallway(Vector3[] route, int next, IndoorWalkGrid grid)
        {
            _hallRoute = route;
            _hallLegEnd = next;
            _hallGrid = grid;
            _hallStairs = _stairs;
            _hallStairTrim = null;
            _hallArc = null;
            _hallTail.Clear();
            CornerRadiusM = 0f;

            for (var i = next; i < route.Length; i++)
            {
                var corner = route[i];
                var before = route[i - 1];
                var stairDir = StairBend(corner, i, route.Length);
                Vector3? after = stairDir ?? (i + 1 < route.Length ? route[i + 1] : null);
                Vector3[] arc = null;
                if (after.HasValue)
                {
                    before.y = corner.y;
                    var following = after.Value;
                    following.y = corner.y;
                    var radius = IndoorRouteRibbon.FitRadius(before, corner, following, grid, WidthM);
                    arc = IndoorRouteRibbon.Fillet(before, corner, following, radius);
                    if (i == next) CornerRadiusM = radius;
                }

                if (arc == null) _hallTail.Add(corner);
                else if (i == next) _hallArc = arc;
                else _hallTail.AddRange(arc);

                if (!stairDir.HasValue) continue;
                _hallStairTrim = arc?[^1];
                break;
            }
        }

        public void PlaceSlope(Vector3 start, Vector3 end)
        {
            HideHallwayExtras();
            PlaceStraight(start, end, null);
        }

        public void SetStairs(Vector3[] points)
        {
            StoreStairs(points);
            BuildStairs();
        }

        /// <summary>Stores this frame's stair points without drawing, so the hallway can bend onto them first.</summary>
        internal void StoreStairs(Vector3[] points) => _stairs = points;

        /// <summary>Draws the stored stair points, reusing the strip while the same array and trim are handed back.</summary>
        internal void BuildStairs()
        {
            if (_stairs is not { Length: >= 2 })
            {
                _stairPath?.HideHallway();
                return;
            }
            // A re-plan hands back a new array; the trim moves when the hallway's bend starts or stops.
            var unchanged = ReferenceEquals(_stairs, _builtStairs) && _stairsTrim == _builtStairsTrim
                && _stairPath is { HasGeometry: true };
            if (unchanged) return;
            _builtStairs = _stairs;
            _builtStairsTrim = _stairsTrim;
            _stairPath ??= new IndoorRoutePath(_object.transform.parent, _material);
            var shape = new List<Vector3>(_stairs);
            // Start where the hallway's bend ends, so the two strips meet without overlapping.
            if (_stairsTrim is { } trim && Vector3.Distance(trim, _stairs[0]) > 1e-3f) shape[0] = trim;
            _stairPath.PlaceStrip(shape, TileM);
        }

        void PlaceStraight(Vector3 start, Vector3 end, IndoorWalkGrid grid)
        {
            _straight[0] = start;
            _straight[1] = end;
            if (grid != null && Finite(start) && Finite(end) && !grid.LineIsClear(start, end))
            {
                HideSegment();
                return;
            }
            PlaceStrip(_straight, _dashed ? DashTileM : TileM);
        }

        bool PlaceStrip(IReadOnlyList<Vector3> center, float tileM)
        {
            if (_material == null) return HideSegment();
            _center.Clear();
            for (var i = 0; i < center.Count; i++)
            {
                var point = center[i];
                if (!Finite(point)) return HideSegment();
                // A repeated point is the same spot on the route, not a gap the strip has to cross.
                if (_center.Count > 0)
                {
                    var step = point - _center[_center.Count - 1];
                    if (step.x * step.x + step.z * step.z < 1e-6f) continue;
                }
                _center.Add(point);
            }
            if (_center.Count < 2) return HideSegment();

            // A walker creeping forward must not rebuild and upload the same strip every frame.
            if (SameGeometry(tileM)) return true;
            _builtCenter = _center.ToArray();
            _builtTileM = tileM;

            if (_lifted.Length != _center.Count) _lifted = new Vector3[_center.Count];
            for (var i = 0; i < _center.Count; i++) _lifted[i] = _center[i] + Vector3.up * LiftM;
            _object.transform.SetLocalPositionAndRotation(Vector3.zero, Quaternion.identity);
            _object.transform.localScale = Vector3.one;
            var width = _dashed ? IndoorArPath.DriftConnectorWidthM : WidthM;
            IndoorRouteRibbon.BuildStrip(_mesh, _lifted, width, tileM, out _left, out _right);
            RebuildCount++;
            if (!_object.activeSelf) _object.SetActive(true);
            return true;
        }

        bool SameGeometry(float tileM)
        {
            if (!_object.activeSelf || _builtCenter.Length != _center.Count
                || _builtTileM != tileM) return false;
            for (var i = 0; i < _center.Count; i++)
                if ((_center[i] - _builtCenter[i]).sqrMagnitude > RebuildEpsilonM * RebuildEpsilonM) return false;
            return true;
        }

        bool HideSegment()
        {
            if (_object.activeSelf) _object.SetActive(false);
            return false;
        }

        // The flat stair heading when the route ends at the stair start, so the bend hands over to the stair ribbon.
        Vector3? StairBend(Vector3 corner, int next, int routeLength)
        {
            if (next < routeLength - 2 || _stairs is not { Length: >= 2 }) return null;
            if (Vector3.Distance(_stairs[0], corner) > 1e-3f) return null;
            var direction = _stairs[1] - corner;
            direction.y = 0f;
            return direction.sqrMagnitude < 1e-6f ? null : corner + direction;
        }

        // The arrow steps aside only when the whole path covers the threshold, not one strip at a time.
        internal bool RefreshVisibility(Camera camera)
        {
            if (camera == null) return false;
            var area = RefreshSegmentVisibility(camera);
            if (_sideStep != null) area += _sideStep.RefreshSegmentVisibility(camera);
            if (_stairPath != null) area += _stairPath.RefreshSegmentVisibility(camera);
            return area >= VisibleScreenShare * camera.scaledPixelWidth * camera.scaledPixelHeight;
        }

        // Any strip with a sliver on screen, after RefreshVisibility; the arrow threshold is separate.
        internal bool Drawn => StripDrawn || _sideStep?.StripDrawn == true || _stairPath?.StripDrawn == true;

        bool StripDrawn => _object.activeInHierarchy && _renderer.enabled;

        float RefreshSegmentVisibility(Camera camera)
        {
            if (_object == null || !_object.activeInHierarchy) return 0f;
            var area = camera != null && (camera.cullingMask & (1 << _object.layer)) != 0 ? VisibleArea(camera) : 0f;
            // Any sliver still draws; the total across the path decides the arrow.
            var visible = area > 0f;
            if (_renderer.enabled != visible) _renderer.enabled = visible;
            return area;
        }

        // Clips every strip quad against the frustum, then counts the pixels the remaining polygons cover.
        float VisibleArea(Camera camera)
        {
            if (_left.Length < 2) return 0f;
            GeometryUtility.CalculateFrustumPlanes(camera, _frustum);
            var visible = 0f;
            for (var i = 1; i < _left.Length; i++)
            {
                _clipA[0] = _object.transform.TransformPoint(_left[i - 1]);
                _clipA[1] = _object.transform.TransformPoint(_left[i]);
                _clipA[2] = _object.transform.TransformPoint(_right[i]);
                _clipA[3] = _object.transform.TransformPoint(_right[i - 1]);
                var count = 4;
                var input = _clipA;
                var output = _clipB;
                foreach (var plane in _frustum)
                {
                    var clipped = 0;
                    var previous = input[count - 1];
                    var previousDistance = plane.GetDistanceToPoint(previous);
                    for (var p = 0; p < count; p++)
                    {
                        var current = input[p];
                        var distance = plane.GetDistanceToPoint(current);
                        if ((distance < 0f && previousDistance > 0f) || (distance > 0f && previousDistance < 0f))
                            output[clipped++] = Vector3.LerpUnclamped(previous, current,
                                previousDistance / (previousDistance - distance));
                        if (distance >= 0f) output[clipped++] = current;
                        previous = current;
                        previousDistance = distance;
                    }
                    count = clipped;
                    if (count < 3) break;
                    (input, output) = (output, input);
                }
                if (count < 3) continue;
                visible += ProjectedArea(camera, input, count);
            }
            return visible;
        }

        static float ProjectedArea(Camera camera, Vector3[] points, int count)
        {
            var first = (Vector2)camera.WorldToViewportPoint(points[0]);
            var previous = Vector2.zero;
            var twiceArea = 0f;
            for (var i = 1; i < count; i++)
            {
                var pixel = (Vector2)camera.WorldToViewportPoint(points[i]) - first;
                twiceArea += previous.x * pixel.y - previous.y * pixel.x;
                previous = pixel;
            }
            return Mathf.Abs(twiceArea) * .5f * camera.scaledPixelWidth * camera.scaledPixelHeight;
        }

        public void Hide()
        {
            HideHallway();
            SetStairs(null);
        }

        public void HideHallway()
        {
            _object.SetActive(false);
            HideHallwayExtras();
        }

        void HideHallwayExtras()
        {
            _hallRoute = null;
            _sideStep?.HideHallway();
            _stairsTrim = null;
        }

        public void Dispose()
        {
            _sideStep?.Dispose();
            _stairPath?.Dispose();
            Destroy(_object);
            Destroy(_mesh);
            if (_ownsMaterial) Destroy(_material);
            Destroy(_texture);
        }

        static void Destroy(UnityEngine.Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(obj);
            else UnityEngine.Object.DestroyImmediate(obj);
        }

        static bool Finite(Vector3 v) => Finite(v.x) && Finite(v.y) && Finite(v.z);

        static bool Finite(float f) => !float.IsNaN(f) && !float.IsInfinity(f);

        // The sideways step: purple dashes with transparent gaps along +v.
        static Texture2D DashTexture()
        {
            const int width = 64, height = 128;
            var body = new Color(.44f, .24f, .95f);
            var pixels = new Color32[width * height];
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    var u = (x + .5f) / width;
                    var v = (y + .5f) / height;
                    var edge = Mathf.Clamp01(Mathf.Min(u, 1f - u) / .12f);
                    var color = body;
                    color.a = (v is > .2f and < .8f ? .8f : 0f) * edge;
                    pixels[y * width + x] = color;
                }
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, true)
                { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, anisoLevel = 4, name = "Side step dashes" };
            texture.wrapModeV = TextureWrapMode.Repeat;
            texture.SetPixels32(pixels);
            texture.Apply(true);
            return texture;
        }
    }
}
