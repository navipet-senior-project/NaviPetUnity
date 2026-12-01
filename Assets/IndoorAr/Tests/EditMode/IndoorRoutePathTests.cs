using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace IndoorAr.Tests
{
    public class IndoorRoutePathTests
    {
        GameObject _map;
        Camera _camera;
        IndoorRoutePath _path;
        RenderTexture _target;

        [SetUp]
        public void SetUp()
        {
            _map = new GameObject("MapSpace");
            _camera = new GameObject("Camera").AddComponent<Camera>();
            _camera.fieldOfView = 60f;
            _target = new RenderTexture(720, 1280, 24);
            _camera.targetTexture = _target;
            _camera.aspect = 9f / 16f;
            _path = new IndoorRoutePath(_map.transform);
        }

        [TearDown]
        public void TearDown()
        {
            _path.Dispose();
            Object.DestroyImmediate(_camera.gameObject);
            Object.DestroyImmediate(_target);
            Object.DestroyImmediate(_map);
        }

        Mesh Mesh => _path.Root.GetComponent<MeshFilter>().sharedMesh;

        void AimAt(Vector3 start, Vector3 end)
        {
            _camera.transform.position = _map.transform.TransformPoint(start + Vector3.up * 1.5f);
            _camera.transform.LookAt(_map.transform.TransformPoint((start + end) * .5f));
        }

        [Test]
        public void RibbonStaysOnTheFloorAndFollowsMapSpace()
        {
            _map.transform.SetPositionAndRotation(new Vector3(5f, 0f, 2f), Quaternion.Euler(0f, 90f, 0f));
            var start = new Vector3(0f, 1.6f, 0f);
            var end = new Vector3(0f, 0f, 5f);
            Assert.IsFalse(_path.Root.activeSelf);
            _path.Place(start, end);
            Assert.IsTrue(_path.Root.activeSelf);
            Assert.AreSame(_map.transform, _path.Root.transform.parent);
            var transform = _path.Root.transform;
            var vertices = Mesh.vertices.Select(vertex => _map.transform.InverseTransformPoint(transform.TransformPoint(vertex))).ToArray();
            Assert.IsTrue(vertices.All(v => Mathf.Approximately(v.y, IndoorRoutePath.LiftM)));
            Assert.AreEqual(IndoorRoutePath.WidthM, vertices.Max(v => v.x) - vertices.Min(v => v.x), 1e-4f);
            Assert.AreEqual(0f, vertices.Min(v => v.z), 1e-4f);
            Assert.AreEqual(5f, vertices.Max(v => v.z), 1e-4f);
            Assert.AreEqual(6, Mesh.triangles.Length);
            _path.Hide();
            Assert.IsFalse(_path.Root.activeSelf);
        }

        [TestCase(1.5f, .5f, 2)]
        [TestCase(7f, .5f, 2)]
        [TestCase(7f, .75f, 3)]
        [TestCase(7f, -.75f, 3)]
        public void HallwayRibbonProjectsOntoTheCurrentLegAndPreviewsTheTurn(
            float followingLength, float offset, int segments)
        {
            var corner = Vector3.forward * 5f;
            var route = new[] { Vector3.zero, corner, corner + Vector3.right * followingLength };
            var foot = new Vector3(0f, 0f, 4.2f);
            var camera = foot + new Vector3(offset, 1.6f, 0f);

            _path.PlaceHallway(camera, IndoorRouteProgress.Hallway(route, camera));

            var ribbons = _map.GetComponentsInChildren<MeshRenderer>().Select(r => r.transform).ToArray();
            Assert.AreEqual(segments, ribbons.Length);
            AssertSegment(foot, corner);
            AssertSegment(corner, corner + Vector3.right * Mathf.Min(3f, followingLength));
            if (segments == 3)
            {
                camera.y = 0f;
                AssertSegment(camera, foot);
            }

            var afterCorner = corner + Vector3.right;
            _path.PlaceHallway(afterCorner, IndoorRouteProgress.Hallway(route, afterCorner));
            Assert.AreEqual(1, _map.GetComponentsInChildren<MeshRenderer>().Length);
            _path.HideHallway();
            Assert.IsEmpty(_map.GetComponentsInChildren<MeshRenderer>());

            void AssertSegment(Vector3 start, Vector3 end)
            {
                start += Vector3.up * IndoorRoutePath.LiftM;
                end += Vector3.up * IndoorRoutePath.LiftM;
                var segment = ribbons.Single(t => Vector3.Distance(t.TransformPoint(Vector3.zero), start) < 1e-4f);
                Assert.That(Vector3.Distance(segment.TransformPoint(Vector3.forward), end), Is.LessThan(1e-4f));
                Assert.AreEqual(.7f, segment.localScale.x, 1e-4f);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void StairRibbonKeepsBothEndpointHeights(bool descent)
        {
            var start = Vector3.zero;
            var end = new Vector3(3f, 2f, 0f);
            if (descent) (start, end) = (end, start);
            _path.PlaceSlope(start, end);
            var vertices = Mesh.vertices.Select(_path.Root.transform.TransformPoint).ToArray();
            Assert.That(vertices[0].y, Is.EqualTo(start.y + IndoorRoutePath.LiftM).Within(1e-4f));
            Assert.That(vertices[1].y, Is.EqualTo(end.y + IndoorRoutePath.LiftM).Within(1e-4f));
        }

        [Test]
        public void ShortRibbonKeepsAFullChevron()
        {
            var end = Vector3.forward * .25f;
            _path.Place(Vector3.zero, end);
            var uv = Mesh.uv;
            Assert.AreEqual(1f, uv.Max(v => v.y) - uv.Min(v => v.y));
            CollectionAssert.AreEqual(new[] { Color.white, Color.white, Color.white, Color.white }, Mesh.colors);
            _path.Place(Vector3.zero, end);
            CollectionAssert.AreEqual(uv, Mesh.uv);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DiagonalRibbonAvoidsTheGrazingBlockedCellInEitherDirection(bool reverse)
        {
            var grid = IndoorWalkGridTests.GrazingDiagonalGrid();
            var start = new Vector3(11.375f, grid.FloorY, 21.625f);
            var end = new Vector3(11.875f, grid.FloorY, 21.375f);
            if (reverse) (start, end) = (end, start);
            Assert.IsFalse(grid.IsWalkable(178, 84));
            _path.Place(start, end, grid);
            Assert.IsTrue(_path.Root.activeSelf);
            Assert.Less(_path.Root.transform.localScale.x, IndoorRoutePath.WidthM);
            Assert.AreEqual(Vector3.Distance(start, end), _path.Root.transform.localScale.z, 1e-4f);
            var transform = _path.Root.transform;
            for (var x = 0; x <= 20; x++)
                for (var z = 0; z <= 20; z++)
                    Assert.IsTrue(grid.IsWalkableAt(transform.TransformPoint(new Vector3(x / 20f - .5f, 0f, z / 20f))));
        }

        [Test]
        public void ZeroLengthAndNonFiniteSegmentsHideTheRibbon()
        {
            var end = Vector3.forward * 5f;
            var invalidSegments = new[]
            {
                (end, end),
                (Vector3.zero, Vector3.up * 5f),
                (new Vector3(float.NaN, 0f, 0f), end),
                (Vector3.zero, new Vector3(0f, float.PositiveInfinity, 1f))
            };
            foreach (var (start, finish) in invalidSegments)
            {
                _path.Place(Vector3.zero, end);
                Assert.IsTrue(_path.Root.activeSelf);
                _path.Place(start, finish);
                Assert.IsFalse(_path.Root.activeSelf);
            }
        }

        [Test]
        public void DisposeReleasesTheObjectMeshMaterialAndTexture()
        {
            var path = new IndoorRoutePath(_map.transform);
            var mesh = path.Root.GetComponent<MeshFilter>().sharedMesh;
            var material = path.Root.GetComponent<MeshRenderer>().sharedMaterial;
            var texture = material.mainTexture;
            path.Dispose();
            Assert.IsTrue(path.Root == null);
            Assert.IsTrue(mesh == null);
            Assert.IsTrue(material == null);
            Assert.IsTrue(texture == null);
            Assert.AreEqual(1, _map.transform.childCount);
        }

        [Test]
        public void RoutePoseKeepsTheRibbonAndOnlyShowsTheArrowOffThePath()
        {
            var root = new GameObject("HUD");
            try
            {
                var end = Vector3.forward * .25f;
                AimAt(Vector3.zero, end);
                _path.Place(Vector3.zero, end);
                var renderer = _path.Root.GetComponent<MeshRenderer>();
                var hud = root.AddComponent<IndoorHud>();
                hud.Initialize(_camera);
                var view = MockIndoorRoute.Snapshot(IndoorHudPreview.DirectionToRoom, 1);
                view.FollowingRoute = true;
                view.ShowArrow = false;
                IndoorHudText.Apply(view);
                hud.Show(view, _path);
                var area = root.transform.Find("HUD Canvas/Safe area");
                var arrow = area.Find("Guide arrow");
                var title = area.Find("Title").GetComponent<UnityEngine.UI.Text>();
                var exit = area.Find("Exit");
                var here = area.Find("Here");
                Assert.IsTrue(renderer.enabled);
                Assert.IsFalse(arrow.gameObject.activeSelf);
                Assert.AreEqual("Follow the path", title.text);

                view.OffRoute = true;
                view.ShowArrow = true;
                view.ArrowYaw = 80f;
                IndoorHudText.Apply(view);
                hud.Show(view, _path);
                Assert.IsTrue(renderer.enabled, "the ribbon stays while the arrow reminds");
                Assert.IsTrue(arrow.gameObject.activeSelf);
                Assert.AreEqual("You're off the route", title.text);
                Assert.IsTrue(area.Find("Look right").gameObject.activeSelf);
                Assert.AreSame(arrow, area.Find("Guide arrow"));
                Assert.AreSame(exit, area.Find("Exit"));
                Assert.AreSame(here, area.Find("Here"));

                view.OffRoute = false;
                view.ShowArrow = false;
                IndoorHudText.Apply(view);
                hud.Show(view, _path);
                Assert.IsFalse(arrow.gameObject.activeSelf);
                Assert.IsFalse(area.Find("Look right").gameObject.activeSelf, "the look hint waits for the arrow");
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void SubpixelRibbonDoesNotBringBackTheArrow()
        {
            var root = new GameObject("HUD");
            try
            {
                var end = Vector3.forward * .25f;
                _camera.orthographic = true;
                _camera.orthographicSize = .5f;
                _camera.transform.SetPositionAndRotation(new Vector3(0f, 1.5f, -1f), Quaternion.Euler(45f, 0f, 0f));
                var tip = end + Vector3.up * IndoorRoutePath.LiftM;
                var offset = _camera.WorldToViewportPoint(tip).y - .25f / _target.height;
                _camera.transform.position += _camera.transform.up * offset;
                Assert.That(_camera.WorldToViewportPoint(tip).y * _target.height, Is.EqualTo(.25f).Within(.01f));

                _path.Place(Vector3.zero, end);
                var hud = root.AddComponent<IndoorHud>();
                hud.Initialize(_camera);
                var view = MockIndoorRoute.Snapshot(IndoorHudPreview.DirectionToRoom, 1);
                view.FollowingRoute = true;
                view.ShowArrow = false;
                IndoorHudText.Apply(view);
                hud.Show(view, _path);
                var arrow = root.transform.Find("HUD Canvas/Safe area/Guide arrow").gameObject;
                Assert.IsFalse(_path.RefreshVisibility(_camera), "less than four pixels of ribbon");
                Assert.IsFalse(arrow.activeSelf);

                _camera.transform.position -= _camera.transform.up * .05f;
                Assert.IsTrue(_path.RefreshVisibility(_camera), "several visible pixels once the ribbon moves up");
                hud.Show(view, _path);
                Assert.IsFalse(arrow.activeSelf, "ribbon coverage never decides the arrow on its own");
            }
            finally { Object.DestroyImmediate(root); }
        }

        [Test]
        public void HallwayRibbonStaysVisibleAtEveryStepOfAMultiTurnRoute()
        {
            var route = new[] { Vector3.zero, Vector3.forward * 5f, Vector3.forward * 5f + Vector3.right * 4f };
            var length = IndoorWalkGrid.LengthM(route);
            // The walk stops two metres short of the destination, where the pin takes over.
            for (var distance = 0f; distance <= length - 2f + .01f; distance += .2f)
            {
                var foot = Sample(route, distance);
                var ahead = Sample(route, Mathf.Min(distance + 2.5f, length));
                _camera.transform.position = _map.transform.TransformPoint(foot + Vector3.up * 1.5f);
                _camera.transform.LookAt(_map.transform.TransformPoint(new Vector3(ahead.x, foot.y + .55f, ahead.z)));
                _path.PlaceHallway(foot, IndoorRouteProgress.Hallway(route, foot));
                Assert.IsTrue(_path.RefreshVisibility(_camera), $"ribbon on screen at {distance:0.0} m");
            }

            static Vector3 Sample(Vector3[] points, float distance)
            {
                for (var i = 1; i < points.Length; i++)
                {
                    var delta = points[i] - points[i - 1];
                    var segment = new Vector2(delta.x, delta.z).magnitude;
                    if (segment == 0f) continue;
                    if (distance <= segment || i == points.Length - 1)
                        return points[i - 1] + delta / segment * Mathf.Clamp(distance, 0f, segment);
                    distance -= segment;
                }
                return points[points.Length - 1];
            }
        }
    }
}
