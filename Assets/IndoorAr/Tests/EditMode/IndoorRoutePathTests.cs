using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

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

        [TestCase(1.5f, .5f, 1)]
        [TestCase(7f, .5f, 1)]
        [TestCase(7f, .75f, 2)]
        [TestCase(7f, -.75f, 2)]
        public void HallwayRibbonIsOneStripThroughTheCornerToTheDestination(
            float followingLength, float offset, int strips)
        {
            var corner = Vector3.forward * 5f;
            var route = new[] { Vector3.zero, corner, corner + Vector3.right * followingLength };
            var foot = new Vector3(0f, 0f, 4.2f);
            var camera = foot + new Vector3(offset, 1.6f, 0f);

            _path.PlaceHallway(camera, IndoorRouteProgress.Hallway(route, camera));

            var ribbons = _map.GetComponentsInChildren<MeshRenderer>();
            Assert.AreEqual(strips, ribbons.Length);
            var center = _path.Centerline;
            Assert.That(Vector3.Distance(center[0], foot), Is.LessThan(1e-4f), "the strip starts at the feet");
            Assert.That(Vector3.Distance(center[center.Count - 1], route[^1]),
                Is.LessThan(1e-4f), "one strip reaches the destination");
            var mesh = Mesh;
            Assert.AreEqual(center.Count * 2, mesh.vertexCount, "one connected strip, not overlapping quads");
            var at = center.Count - 1;
            Assert.AreEqual(IndoorRoutePath.WidthM, Vector3.Distance(mesh.vertices[at], mesh.vertices[at + 1]), 1e-4f);
            if (strips == 2)
            {
                camera.y = 0f;
                var dashes = ribbons.Single(r => r.sharedMaterial.name == IndoorRoutePath.SideStepMaterialName);
                var connectorMesh = dashes.GetComponent<MeshFilter>().sharedMesh;
                var vertices = connectorMesh.vertices;
                var span = foot - camera;
                Assert.That(connectorMesh.uv.Max(v => v.y) - connectorMesh.uv.Min(v => v.y),
                    Is.EqualTo(Mathf.Abs(offset)).Within(1e-4f), "dash length uses metres");
                var direction = span.normalized;
                var along = vertices.Select(v => Vector3.Dot(v - camera, direction)).ToArray();
                Assert.That(along.Min(), Is.LessThan(.01f), "the dashes start at the walker");
                Assert.That(along.Max(), Is.GreaterThan(span.magnitude - .01f), "the dashes end at the path");
            }

            var afterCorner = corner + Vector3.right;
            _path.PlaceHallway(afterCorner, IndoorRouteProgress.Hallway(route, afterCorner));
            Assert.AreEqual(1, _map.GetComponentsInChildren<MeshRenderer>().Length);
            _path.HideHallway();
            Assert.IsEmpty(_map.GetComponentsInChildren<MeshRenderer>());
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
            Assert.That(vertices.Min(v => v.y), Is.EqualTo(Mathf.Min(start.y, end.y) + IndoorRoutePath.LiftM).Within(1e-4f),
                "the strip starts at the lower endpoint");
            Assert.That(vertices.Max(v => v.y), Is.EqualTo(Mathf.Max(start.y, end.y) + IndoorRoutePath.LiftM).Within(1e-4f),
                "the strip ends at the upper endpoint");
        }

        [Test]
        public void ShortRibbonVSpansItsLengthInMetres()
        {
            var end = Vector3.forward * .25f;
            _path.Place(Vector3.zero, end);
            var uv = Mesh.uv;
            Assert.AreEqual(.25f, uv.Max(v => v.y) - uv.Min(v => v.y), 1e-4f);
            CollectionAssert.AreEqual(new[] { Color.white, Color.white, Color.white, Color.white }, Mesh.colors);
            _path.Place(Vector3.zero, end);
            CollectionAssert.AreEqual(uv, Mesh.uv);
        }

        [TestCase(0f, 4.8f)]
        [TestCase(0f, 5.7f)]
        [TestCase(2f, 6f)]
        public void HallwayShimmerStaysFixedAsTheWalkerAdvances(float x, float z)
        {
            var corner = Vector3.forward * 6f;
            var destination = corner + Vector3.right * 6f;
            var route = new[] { Vector3.zero, corner, destination };
            var fixedPoint = corner + Vector3.right * 4f;

            var initialV = SampleV(Vector3.forward * 4.2f);
            var builds = _path.RebuildCount;
            var advancedV = SampleV(new Vector3(x, 0f, z));

            Assert.Greater(_path.RebuildCount, builds, "the walker moved far enough to rebuild the mesh");
            Assert.That(advancedV, Is.EqualTo(initialV).Within(1e-4f));

            float SampleV(Vector3 foot)
            {
                _path.PlaceHallway(foot, IndoorRouteProgress.Hallway(route, foot));
                var center = _path.Centerline;
                var last = center.Count - 1;
                var uv = Mesh.uv;
                var fraction = (fixedPoint.x - center[last - 1].x) / (destination.x - center[last - 1].x);
                return Mathf.Lerp(uv[last - 1].y, uv[last].y, fraction);
            }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void DiagonalRibbonKeepsFullWidthInEitherDirection(bool reverse)
        {
            var grid = IndoorWalkGridTests.GrazingDiagonalGrid();
            var start = new Vector3(11.375f, grid.FloorY, 21.625f);
            var end = new Vector3(11.875f, grid.FloorY, 21.375f);
            if (reverse) (start, end) = (end, start);
            Assert.IsFalse(grid.IsWalkable(178, 84));
            _path.Place(start, end, grid);
            Assert.IsTrue(_path.Root.activeSelf);
            var mesh = Mesh;
            var count = mesh.vertexCount / 2;
            var width = Vector3.Distance(mesh.vertices[0], mesh.vertices[count * 2 - 1]);
            Assert.AreEqual(.7f, width, 1e-4f);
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
        public void FlatRibbonRendersWithTheShimmerShader()
        {
            _path.Place(Vector3.zero, Vector3.forward * 5f);
            var material = _path.Root.GetComponent<MeshRenderer>().sharedMaterial;
            Assert.AreEqual("NaviPet/RouteShimmer", material.shader.name);
            Assert.IsTrue(material.shader.isSupported, "the shimmer shader compiles for this platform");
            foreach (var property in new[] { "_WaterColor", "_BandColor", "_EdgeColor", "_EdgeWidth", "_FlowSpeed", "_BandSpacing" })
                Assert.IsTrue(material.HasProperty(property), property);
        }

        [Test]
        public void MissingShimmerShaderWarnsOnce()
        {
            var route = new[] { Vector3.zero, Vector3.forward * 10f };
            var pose = new Vector3(2f, 1.6f, 5f);

            LogAssert.Expect(LogType.Warning, "[IndoorAr RoutePath] RouteShimmer shader missing from Resources.");
            using var path = new IndoorRoutePath(_map.transform, null);
            path.SetStairs(new[] { route[1], route[1] + new Vector3(0f, 2f, 3f) });
            path.PlaceHallway(pose, IndoorRouteProgress.Hallway(route, pose));

            Assert.IsFalse(path.HasGeometry);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void StairsAndSideStepAreDashedShimmerWhileFlatFloorStaysSolid()
        {
            var route = new[] { Vector3.zero, Vector3.forward * 10f };
            var pose = new Vector3(2f, 1.6f, 5f);
            _path.SetStairs(new[] { route[1], route[1] + new Vector3(0f, 2f, 3f) });
            _path.PlaceHallway(pose, IndoorRouteProgress.Hallway(route, pose));

            var flat = _path.Root.GetComponent<MeshRenderer>().sharedMaterial;
            var stairs = _path.StairRoot.GetComponent<MeshRenderer>().sharedMaterial;
            var sideStep = _map.GetComponentsInChildren<MeshRenderer>(true)
                .Single(r => r.sharedMaterial.name == IndoorRoutePath.SideStepMaterialName).sharedMaterial;
            Assert.AreNotSame(flat, stairs, "stairs no longer share the flat-floor material");
            foreach (var material in new[] { flat, stairs, sideStep })
                Assert.AreEqual("NaviPet/RouteShimmer", material.shader.name, material.name);
            Assert.AreEqual(0f, flat.GetFloat("_Dashed"), "flat floor stays solid");
            Assert.AreEqual(1f, stairs.GetFloat("_Dashed"), "stairs are dashed");
            Assert.AreEqual(1f, sideStep.GetFloat("_Dashed"), "side step is dashed");
        }

        [Test]
        public void DisposeReleasesEverythingThePathCreated()
        {
            var map = new GameObject("Dispose map");
            try
            {
                Object[] objects;
                using (var path = new IndoorRoutePath(map.transform))
                {
                    var route = new[] { Vector3.zero, Vector3.forward * 10f };
                    var pose = new Vector3(2f, 1.6f, 5f);
                    path.SetStairs(new[] { route[1], route[1] + new Vector3(0f, 2f, 3f) });
                    path.PlaceHallway(pose, IndoorRouteProgress.Hallway(route, pose));
                    var renderers = map.GetComponentsInChildren<MeshRenderer>(true);
                    Assert.AreEqual(3, renderers.Length, "hallway, stairs and side step");
                    objects = renderers.Select(r => (Object)r.gameObject)
                        .Concat(renderers.Select(r => (Object)r.GetComponent<MeshFilter>().sharedMesh))
                        .Concat(renderers.Select(r => (Object)r.sharedMaterial))
                        .Distinct().ToArray();
                }
                Assert.IsTrue(objects.All(o => o == null), "every object, mesh and material is destroyed");
                Assert.AreEqual(0, map.transform.childCount);
            }
            finally { Object.DestroyImmediate(map); }
        }

        [Test]
        public void RoutePoseKeepsTheRibbonAndOnlyShowsTheArrowWhenItLeavesTheScreen()
        {
            var root = new GameObject("HUD");
            try
            {
                var end = Vector3.forward * 4f;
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
                Assert.IsTrue(renderer.enabled, "the ribbon stays while the walker steps off it");
                Assert.IsFalse(arrow.gameObject.activeSelf, "a visible ribbon never brings the arrow back");
                Assert.AreEqual("You're off the route", title.text);
                Assert.IsFalse(area.Find("Look right").gameObject.activeSelf, "the look hint waits for the arrow");
                Assert.AreSame(arrow, area.Find("Guide arrow"));
                Assert.AreSame(exit, area.Find("Exit"));
                Assert.AreSame(here, area.Find("Here"));

                // Looking away leaves the ribbon planned but off screen; the hold then hands over to the arrow.
                _camera.transform.rotation = Quaternion.LookRotation(_map.transform.TransformDirection(Vector3.back));
                hud.AdvancePathVisibility(1f);
                hud.Show(view, _path);
                Assert.IsFalse(renderer.enabled);
                Assert.IsTrue(arrow.gameObject.activeSelf);
                Assert.IsTrue(area.Find("Look right").gameObject.activeSelf);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RibbonScreenCoverageDecidesTheArrowAfterTheHalfSecondHold(bool offRoute)
        {
            var root = new GameObject("HUD");
            try
            {
                _camera.orthographic = true;
                // 0.7 m x 4 m is under five percent of a 20 m x 11 m view.
                _camera.orthographicSize = 10f;
                _camera.transform.SetPositionAndRotation(new Vector3(0f, 5f, 2f), Quaternion.Euler(90f, 0f, 0f));
                _path.Place(Vector3.zero, Vector3.forward * 4f);
                var hud = root.AddComponent<IndoorHud>();
                hud.Initialize(_camera);
                var view = MockIndoorRoute.Snapshot(IndoorHudPreview.DirectionToRoom, 1);
                view.FollowingRoute = true;
                view.OffRoute = offRoute;
                view.ShowArrow = true;
                IndoorHudText.Apply(view);
                Assert.IsFalse(_path.RefreshVisibility(_camera), "a sliver no longer counts as visible");
                hud.Show(view, _path);
                var arrow = root.transform.Find("HUD Canvas/Safe area/Guide arrow").gameObject;
                Assert.IsTrue(arrow.activeSelf, "the arrow carries the route while the ribbon is off screen");

                _camera.orthographicSize = 1f;
                Assert.IsTrue(_path.RefreshVisibility(_camera), "the ribbon fills the view");
                hud.Show(view, _path);
                Assert.IsTrue(arrow.activeSelf, "the hold keeps the arrow until the ribbon has held");
                hud.AdvancePathVisibility(.4f);
                hud.Show(view, _path);
                Assert.IsTrue(arrow.activeSelf, "still inside the hold");
                hud.AdvancePathVisibility(.11f);
                hud.Show(view, _path);
                Assert.IsFalse(arrow.activeSelf, "the arrow steps aside once the ribbon holds");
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

        static IndoorWalkGrid CornerGrid(params string[] rows) => new IndoorWalkGrid(new IndoorWalkFloor
        {
            cell = 1f, width = rows[0].Length, height = rows.Length, rows = rows,
        });

        [Test]
        public void HallwayTurnsInOneContinuousRoundedStrip()
        {
            var grid = CornerGrid("111111", "111111", "111111", "111111", "111111", "111111");
            var foot = grid.CenterOf(1, 1);
            var corner = grid.CenterOf(1, 4);
            var after = grid.CenterOf(4, 4);
            var route = new[] { foot, corner, after };

            _path.PlaceHallway(foot, IndoorRouteProgress.Hallway(route, foot, grid), grid);

            var center = _path.Centerline;
            Assert.Greater(center.Count, 3, "the turn is an arc, not a single cut");
            Assert.IsTrue(center.All(p => Vector3.Distance(p, corner) > .1f), "no centreline point sits on the sharp corner");
            Assert.IsTrue(center.All(grid.IsWalkableAt), "the fillet stays on the walk grid");
            for (var i = 1; i < center.Count; i++)
                Assert.Less(Vector3.Distance(center[i - 1], center[i]), 3.1f, "the strip stays connected");
            Assert.AreEqual(center.Count * 2, Mesh.vertexCount, "one strip, not overlapping quads");
            Assert.That(Vector3.Distance(center[center.Count - 1], after), Is.LessThan(1e-4f),
                "the strip still reaches the previewed turn");
        }

        [Test]
        public void CornerStaysSharpButConnectedWhenNoFilletFits()
        {
            var grid = CornerGrid("111111", "111111", "111111", "111111", "111111", "111111");
            // Legs this short leave no room for even the smallest bend.
            var foot = new Vector3(.5f, 0f, .5f);
            var corner = foot + Vector3.right * .2f;
            var after = corner + Vector3.forward * .2f;

            Assert.AreEqual(0f, IndoorRouteRibbon.FitRadius(foot, corner, after, grid, IndoorRoutePath.WidthM));

            _path.PlaceHallway(foot, IndoorRouteProgress.Hallway(new[] { foot, corner, after }, foot, grid), grid);

            var center = _path.Centerline;
            Assert.IsTrue(center.Any(p => Vector3.Distance(p, corner) < 1e-4f), "the corner is kept");
            for (var i = 1; i < center.Count; i++)
                Assert.Less(Vector3.Distance(center[i - 1], center[i]), 1f, "the sharp corner still connects");
            Assert.IsTrue(_path.Root.activeSelf);
        }

        [Test]
        public void HallwayBendsOntoTheFirstStairFlight()
        {
            var grid = CornerGrid("111111", "111111", "111111", "111111", "111111", "111111");
            var foot = grid.CenterOf(1, 1);
            var stairStart = grid.CenterOf(1, 4);
            var stairNext = stairStart + new Vector3(3f, 1f, 0f);
            var route = new[] { foot, stairStart, stairNext };

            _path.SetStairs(new[] { stairStart, stairNext });
            _path.PlaceHallway(foot, IndoorRouteProgress.Hallway(route, foot, grid), grid);

            var center = _path.Centerline;
            Assert.IsTrue(center.All(p => Vector3.Distance(p, stairStart) > .1f), "the hallway no longer cuts the stair corner");
            Assert.That(center[center.Count - 1].x, Is.EqualTo(stairStart.x + IndoorRouteRibbon.RadiusM).Within(.05f),
                "the bend ends where the stair ribbon starts");
        }

        [Test]
        public void HallwayStartsAtTheProjectionAndDrawsTheWholeRemainingRoute()
        {
            var turn = Vector3.forward * 10f;
            var destination = turn + Vector3.right * 8f;
            var route = new[] { Vector3.zero, turn, destination };
            var pose = new Vector3(0f, 1.6f, 9f);

            _path.PlaceHallway(pose, IndoorRouteProgress.Hallway(route, pose));

            Assert.AreEqual(Vector3.forward * 9f, _path.Centerline[0]);
            Assert.That(Mesh.uv[0].y, Is.EqualTo(9f).Within(1e-4f));
            Assert.AreEqual(destination, _path.Centerline.Last());
            var builds = _path.RebuildCount;

            pose.z += .2f;
            _path.PlaceHallway(pose, IndoorRouteProgress.Hallway(route, pose));
            Assert.AreEqual(Vector3.forward * 9.2f, _path.Centerline[0]);
            Assert.AreEqual(destination, _path.Centerline.Last());
            Assert.AreEqual(builds + 1, _path.RebuildCount);

            _path.PlaceHallway(pose, IndoorRouteProgress.Hallway(route, pose));
            Assert.AreEqual(builds + 1, _path.RebuildCount);
        }

        [TestCase(2f, true)]
        [TestCase(3f, false)]
        public void HallwayDrawsAThinConnectorOnlyForSmallDrift(float drift, bool hasConnector)
        {
            var route = new[] { Vector3.zero, Vector3.forward * 10f };
            var pose = new Vector3(drift, 1.6f, 5f);

            _path.PlaceHallway(pose, IndoorRouteProgress.Hallway(route, pose));

            Assert.AreEqual(Vector3.forward * 5f, _path.Centerline[0]);
            Assert.AreEqual(route[1], _path.Centerline.Last());
            var connector = _map.GetComponentsInChildren<MeshRenderer>()
                .SingleOrDefault(r => r.sharedMaterial.name == IndoorRoutePath.SideStepMaterialName);
            Assert.AreEqual(hasConnector, connector != null);
            if (connector != null)
            {
                var bounds = connector.GetComponent<MeshFilter>().sharedMesh.bounds;
                Assert.That(bounds.size.x, Is.EqualTo(drift).Within(.001f));
                Assert.That(bounds.size.z, Is.LessThan(.2f));
            }
        }

        [Test]
        public void PlacingTheSameHallwayTwiceDoesNotRebuildTheMesh()
        {
            var route = new[] { Vector3.zero, Vector3.forward * 5f, Vector3.forward * 5f + Vector3.right * 3f };
            var foot = new Vector3(0f, 0f, 4f);
            _path.PlaceHallway(foot, IndoorRouteProgress.Hallway(route, foot));
            var builds = _path.RebuildCount;

            // A few millimetres of walking is inside the rebuild tolerance.
            var creep = foot + Vector3.forward * .005f;
            _path.PlaceHallway(creep, IndoorRouteProgress.Hallway(route, creep));
            Assert.AreEqual(builds, _path.RebuildCount, "an unchanged strip is not rebuilt");

            var moved = foot + Vector3.forward * .2f;
            _path.PlaceHallway(moved, IndoorRouteProgress.Hallway(route, moved));
            Assert.Greater(_path.RebuildCount, builds, "a strip that moved still rebuilds");
        }

        [Test]
        public void CornerRadiusStaysPutAsTheFootApproachesTheTurn()
        {
            var route = new[] { Vector3.zero, Vector3.forward * 6f, Vector3.forward * 6f + Vector3.right * 6f };
            var far = new Vector3(0f, 0f, 2f);
            _path.PlaceHallway(far, IndoorRouteProgress.Hallway(route, far));
            var radius = _path.CornerRadiusM;
            Assert.That(radius, Is.EqualTo(IndoorRouteRibbon.RadiusM).Within(1e-4f), "long legs take the widest bend");

            for (var z = 3f; z <= 5.9f; z += .3f)
            {
                var foot = new Vector3(0f, 0f, z);
                _path.PlaceHallway(foot, IndoorRouteProgress.Hallway(route, foot));
                Assert.That(_path.CornerRadiusM, Is.EqualTo(radius).Within(1e-4f), $"the bend holds at {z:0.0} m");
            }
        }

        [Test]
        public void TwoStripsEachUnderFivePercentCountAsVisibleTogether()
        {
            _camera.orthographic = true;
            _camera.orthographicSize = 10f;
            _camera.transform.SetPositionAndRotation(new Vector3(0f, 10f, 0f), Quaternion.Euler(90f, 0f, 0f));
            // Each strip is 0.7 m x 9 m, under five percent of a 20 m x 11.25 m view.
            _path.Place(new Vector3(-1f, 0f, -4.5f), new Vector3(-1f, 0f, 4.5f));
            Assert.IsFalse(_path.RefreshVisibility(_camera), "one sliver alone is still under the threshold");

            _path.SetStairs(new[] { new Vector3(1f, 0f, -4.5f), new Vector3(1f, 0f, 4.5f) });
            Assert.IsTrue(_path.RefreshVisibility(_camera), "the two strips add up to the threshold");
        }

        [Test]
        public void StairRibbonRebuildsWhenAMiddlePointMoves()
        {
            var points = new[] { Vector3.zero, Vector3.forward * 2f, Vector3.forward * 4f };
            _path.SetStairs(points);
            var builds = _path.StairRebuildCount;
            _path.SetStairs(points);
            Assert.AreEqual(builds, _path.StairRebuildCount, "the same array is reused");

            _path.SetStairs(new[] { points[0], new Vector3(.3f, 1f, 2f), points[2] });
            Assert.Greater(_path.StairRebuildCount, builds, "same ends with a moved middle still rebuild");
        }

        [Test]
        public void StairsStoredBeforeTheHallwayBendKeepTheFirstFrameConnected()
        {
            var grid = CornerGrid("111111", "111111", "111111", "111111", "111111", "111111");
            var foot = grid.CenterOf(1, 1);
            var stairStart = grid.CenterOf(1, 4);
            var stairNext = stairStart + new Vector3(3f, 1f, 0f);
            var route = new[] { foot, stairStart, stairNext };

            _path.StoreStairs(new[] { stairStart, stairNext });
            _path.PlaceHallway(foot, IndoorRouteProgress.Hallway(route, foot, grid), grid);
            _path.BuildStairs();

            var center = _path.Centerline;
            Assert.That(Vector3.Distance(center[center.Count - 1], stairStart), Is.GreaterThan(.1f),
                "the first stair frame already bends the hallway");
            var stairVertices = _path.StairRoot.GetComponent<MeshFilter>().sharedMesh.vertices;
            Assert.That(stairVertices.Min(v => v.x), Is.EqualTo(center[center.Count - 1].x).Within(1e-3f),
                "the stair strip starts where the bend ends");
        }
    }
}
