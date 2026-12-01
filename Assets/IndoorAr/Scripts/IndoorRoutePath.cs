using System;
using System.Collections.Generic;
using UnityEngine;

namespace IndoorAr
{
    /// <summary>
    /// A purple ribbon along the current hallway leg, the next turn and any connected stair flights.
    /// The route is already in the MapSpace frame, so the ribbon is parented to MapSpace and follows its alignment.
    /// It draws only the route it is given: no route, no ribbon.
    /// </summary>
    public sealed class IndoorRoutePath : IDisposable
    {
        public const float WidthM = .7f;
        // Above the scan mesh's uneven floor, so the ribbon reads as one strip.
        public const float LiftM = .07f;
        public const float TileM = 1f;
        const float TurnPreviewM = 3f;
        const float SideStepThresholdM = .5f;
        const float DashTileM = .35f;
        const float MinWidthM = .04f;
        const float MinCoveragePixels = 4f;

        readonly GameObject _object;
        readonly Mesh _mesh;
        readonly MeshRenderer _renderer;
        readonly Material _material;
        readonly Texture2D _texture;
        readonly Vector3[] _corners =
        {
            new Vector3(-.5f, 0f, 0f), new Vector3(-.5f, 0f, 1f),
            new Vector3(.5f, 0f, 1f), new Vector3(.5f, 0f, 0f)
        };
        readonly Vector2[] _uv = { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) };
        readonly Plane[] _frustum = new Plane[6];
        readonly Vector3[] _clipA = new Vector3[10];
        readonly Vector3[] _clipB = new Vector3[10];
        readonly bool _dashed;
        int _tiles = 1;
        IndoorRoutePath _turnPreview;
        IndoorRoutePath _sideStep;
        List<IndoorRoutePath> _stairSegments;
        Vector3[] _stairs;

        public GameObject Root => _object;

        public IndoorRoutePath(Transform mapSpace) : this(mapSpace, null) { }

        IndoorRoutePath(Transform mapSpace, Material sharedMaterial, bool dashed = false)
        {
            _dashed = dashed;
            _object = new GameObject("Route path");
            _object.transform.SetParent(mapSpace, false);
            _mesh = new Mesh { name = "Route path" };
            _mesh.vertices = _corners;
            _mesh.uv = _uv;
            _mesh.colors = new[] { Color.white, Color.white, Color.white, Color.white };
            _mesh.triangles = new[] { 0, 1, 3, 3, 1, 2 };
            _material = sharedMaterial;
            var shader = sharedMaterial == null ? Shader.Find("Sprites/Default") : null; // unlit and alpha blended
            if (shader != null)
            {
                _texture = RibbonTexture(dashed);
                _material = new Material(shader) { mainTexture = _texture, name = "Route path" };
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
            PlaceSegment(start, end, grid);
        }

        public void PlaceHallway(Vector3 camera, Vector3[] route, IndoorWalkGrid grid = null)
        {
            if (!Finite(camera) || route == null || route.Length < 2)
            {
                HideHallway();
                return;
            }

            // The arrow can advance within its reach radius while the walker is still on this leg.
            var next = IndoorWalkGrid.FirstAhead(route, camera);
            var start = route[next - 1];
            var corner = route[next];
            if (!Finite(start) || !Finite(corner))
            {
                HideHallway();
                return;
            }
            start.y = camera.y = corner.y;
            var leg = corner - start;
            var along = leg.sqrMagnitude > 0f ? Vector3.Dot(camera - start, leg) / leg.sqrMagnitude : 0f;
            var foot = start + Mathf.Clamp01(along) * leg;
            PlaceSegment(foot, corner, grid);

            if (next + 1 < route.Length)
            {
                var following = route[next + 1];
                following.y = corner.y;
                var preview = corner + Vector3.ClampMagnitude(following - corner, TurnPreviewM);
                _turnPreview ??= new IndoorRoutePath(_object.transform.parent, _material);
                _turnPreview.PlaceSegment(corner, preview, grid);
            }
            else _turnPreview?.HideHallway();

            if (leg.sqrMagnitude > 0f && along >= 0f && along <= 1f
                && (camera - foot).sqrMagnitude > SideStepThresholdM * SideStepThresholdM)
            {
                _sideStep ??= new IndoorRoutePath(_object.transform.parent, null, dashed: true);
                _sideStep.PlaceSegment(camera, foot, grid);
            }
            else _sideStep?.HideHallway();
        }

        public void PlaceSlope(Vector3 start, Vector3 end)
        {
            HideHallwayExtras();
            PlaceSegment(start, end, null);
        }

        public void SetStairs(Vector3[] points)
        {
            if (ReferenceEquals(_stairs, points)) return;
            _stairs = points;
            var count = points == null ? 0 : points.Length - 1;
            for (var i = 0; i < count; i++)
            {
                _stairSegments ??= new List<IndoorRoutePath>();
                if (i == _stairSegments.Count)
                    _stairSegments.Add(new IndoorRoutePath(_object.transform.parent, _material));
                _stairSegments[i].PlaceSlope(points[i], points[i + 1]);
            }
            if (_stairSegments == null) return;
            for (var i = Math.Max(count, 0); i < _stairSegments.Count; i++) _stairSegments[i].HideHallway();
        }

        void PlaceSegment(Vector3 start, Vector3 end, IndoorWalkGrid grid)
        {
            var placed = TryPlace(start, end, grid);
            if (_object.activeSelf != placed) _object.SetActive(placed);
        }

        bool TryPlace(Vector3 start, Vector3 end, IndoorWalkGrid grid)
        {
            if (_material == null || !Finite(start) || !Finite(end)) return false;

            var direction = end - start;
            var length = direction.magnitude;
            if (direction.x * direction.x + direction.z * direction.z < 1e-6f || !Finite(length)) return false;
            var width = WidthM;
            while (grid != null && !grid.IsRibbonClear(start, end, width))
            {
                width *= .5f;
                if (width < MinWidthM) return false;
            }

            var transform = _object.transform;
            transform.SetLocalPositionAndRotation(start + Vector3.up * LiftM, Quaternion.LookRotation(direction));
            transform.localScale = new Vector3(width, 1f, length);

            var tiles = Mathf.Max(1, Mathf.RoundToInt(length / (_dashed ? DashTileM : TileM)));
            if (tiles != _tiles)
            {
                _uv[0].y = _uv[3].y = 1f - tiles;
                _mesh.uv = _uv;
                _tiles = tiles;
            }
            return true;
        }

        internal bool RefreshVisibility(Camera camera)
        {
            var visible = RefreshSegmentVisibility(camera);
            if (_turnPreview != null) visible |= _turnPreview.RefreshSegmentVisibility(camera);
            if (_sideStep != null) visible |= _sideStep.RefreshSegmentVisibility(camera);
            if (_stairSegments != null)
                foreach (var segment in _stairSegments) visible |= segment.RefreshSegmentVisibility(camera);
            return visible;
        }

        bool RefreshSegmentVisibility(Camera camera)
        {
            if (_object == null || !_object.activeInHierarchy) return false;
            var visible = camera != null && (camera.cullingMask & (1 << _object.layer)) != 0 && InView(camera);
            if (_renderer.enabled != visible) _renderer.enabled = visible;
            return visible;
        }

        bool InView(Camera camera)
        {
            GeometryUtility.CalculateFrustumPlanes(camera, _frustum);
            var input = _clipA;
            var output = _clipB;
            var count = _corners.Length;
            for (var i = 0; i < count; i++) input[i] = _object.transform.TransformPoint(_corners[i]);
            foreach (var plane in _frustum)
            {
                var clipped = 0;
                var previous = input[count - 1];
                var previousDistance = plane.GetDistanceToPoint(previous);
                for (var i = 0; i < count; i++)
                {
                    var current = input[i];
                    var distance = plane.GetDistanceToPoint(current);
                    if ((distance < 0f && previousDistance > 0f) || (distance > 0f && previousDistance < 0f))
                        output[clipped++] = Vector3.LerpUnclamped(previous, current, previousDistance / (previousDistance - distance));
                    if (distance >= 0f) output[clipped++] = current;
                    previous = current;
                    previousDistance = distance;
                }
                count = clipped;
                if (count < 3) return false;
                (input, output) = (output, input);
            }
            var pixelSize = new Vector2(camera.scaledPixelWidth, camera.scaledPixelHeight);
            var first = (Vector2)camera.WorldToViewportPoint(input[0]);
            var previousPixel = Vector2.zero;
            var twiceArea = 0f;
            var longestEdge = 0f;
            for (var i = 1; i < count; i++)
            {
                var pixel = Vector2.Scale((Vector2)camera.WorldToViewportPoint(input[i]) - first, pixelSize);
                twiceArea += previousPixel.x * pixel.y - previousPixel.y * pixel.x;
                longestEdge = Mathf.Max(longestEdge, (pixel - previousPixel).magnitude);
                previousPixel = pixel;
            }
            longestEdge = Mathf.Max(longestEdge, previousPixel.magnitude);
            return longestEdge >= MinCoveragePixels && Mathf.Abs(twiceArea) >= 2f * MinCoveragePixels * longestEdge;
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
            _turnPreview?.HideHallway();
            _sideStep?.HideHallway();
        }

        public void Dispose()
        {
            _turnPreview?.Dispose();
            _sideStep?.Dispose();
            if (_stairSegments != null)
                foreach (var segment in _stairSegments) segment.Dispose();
            Destroy(_object);
            Destroy(_mesh);
            if (_texture != null)
            {
                Destroy(_material);
                Destroy(_texture);
            }
        }

        static void Destroy(UnityEngine.Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(obj);
            else UnityEngine.Object.DestroyImmediate(obj);
        }

        static bool Finite(Vector3 v) => Finite(v.x) && Finite(v.y) && Finite(v.z);

        static bool Finite(float f) => !float.IsNaN(f) && !float.IsInfinity(f);

        // Chevrons point along +v. The sideways step uses the same purple with transparent gaps.
        static Texture2D RibbonTexture(bool dashed)
        {
            const int width = 64, height = 128;
            var body = new Color(.44f, .24f, .95f);
            var mark = new Color(.88f, .82f, 1f);
            var pixels = new Color32[width * height];
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    var u = (x + .5f) / width;
                    var v = (y + .5f) / height;
                    var edge = Mathf.Clamp01(Mathf.Min(u, 1f - u) / .12f);
                    var line = .72f - Mathf.Abs(u - .5f) * .8f;
                    var chevron = Mathf.Clamp01(1f - (Mathf.Abs(v - line) - .05f) / .035f);
                    var color = dashed ? body : Color.Lerp(body, mark, chevron);
                    color.a = dashed ? (v is > .2f and < .8f ? .8f : 0f) * edge
                        : Mathf.Lerp(.55f, .92f, chevron) * edge;
                    pixels[y * width + x] = color;
                }
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, true)
                { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, anisoLevel = 4, name = dashed ? "Side step dashes" : "Route chevrons" };
            texture.wrapModeV = TextureWrapMode.Repeat;
            texture.SetPixels32(pixels);
            texture.Apply(true);
            return texture;
        }
    }
}
