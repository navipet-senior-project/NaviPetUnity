using System.Reflection;
using IndoorAr;
using NUnit.Framework;
using UnityEngine;

namespace IndoorPet
{
    // Drives the real buddy through the HUD's Shown event, one frame per view.
    public sealed class IndoorPetBuddyPoseTests
    {
        static readonly MethodInfo Frame =
            typeof(IndoorPetBuddy).GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic);

        GameObject _cameraObject;
        GameObject _hudObject;
        GameObject _pet;
        Camera _camera;
        IndoorHud _hud;

        [SetUp]
        public void Setup()
        {
            _cameraObject = new GameObject("AR camera", typeof(Camera));
            _camera = _cameraObject.GetComponent<Camera>();
            _hudObject = new GameObject("HUD");
            _hud = _hudObject.AddComponent<IndoorHud>();
            _hud.Initialize(_camera);
            _pet = new GameObject("Indoor Pet", typeof(IndoorPetBuddy));
        }

        [TearDown]
        public void Teardown()
        {
            Object.DestroyImmediate(_pet);
            Object.DestroyImmediate(_hudObject);
            Object.DestroyImmediate(_cameraObject);
        }

        Transform Show(IndoorHudView view)
        {
            var buddy = _pet.GetComponent<IndoorPetBuddy>();
            Frame.Invoke(buddy, null); // attaches to the HUD
            _hud.Show(view);
            Frame.Invoke(buddy, null);
            var shark = _pet.transform.Find("Swim Buddy");
            Assert.That(shark != null && shark.gameObject.activeSelf, Is.True, "shark visible");
            return shark;
        }

        static IndoorHudView Guiding(float routeYaw) =>
            new() { State = IndoorHudState.Straight, ArrowYaw = routeYaw, DistanceM = 9 };

        [Test]
        public void SharkStaysAtTheArtifactSizeInEveryState()
        {
            foreach (var view in new[]
            {
                new IndoorHudView { State = IndoorHudState.Scanning },
                Guiding(0f),
                Guiding(110f), // route off screen: held lower-middle
                new IndoorHudView { State = IndoorHudState.Arrived },
            })
            {
                var shark = Show(view);
                Assert.That(Vector3.Distance(shark.localScale, Vector3.one * .24f), Is.LessThan(1e-5f), view.State.ToString());
            }
        }

        [TestCase(0f, 0f)]
        [TestCase(10f, 10f)]
        [TestCase(-18f, 18f)]
        [TestCase(35f, 25f)]
        [TestCase(-38f, 25f)]
        public void SharkFacesTheVisitorTurnedAtMost25DegreesTowardTheRoute(float routeYaw, float turned)
        {
            var shark = Show(Guiding(routeYaw));

            AssertFacesVisitor(shark, routeYaw, turned);
            Assert.That(OnScreen(shark), Is.True);
        }

        [TestCase(90f)]
        [TestCase(-110f)]
        [TestCase(60f)]
        public void RouteOffScreenHoldsTheSharkLowerMiddlePointingTowardTheRoute(float routeYaw)
        {
            var shark = Show(Guiding(routeYaw));

            var at = _camera.WorldToViewportPoint(shark.position);
            Assert.That(at.z, Is.GreaterThan(0f));
            Assert.That(at.x, Is.EqualTo(.5f).Within(.02f), "middle");
            Assert.That(at.y, Is.InRange(.1f, .45f), "lower band");
            AssertFacesVisitor(shark, routeYaw, 25f);
        }

        [TestCase(-30f, -1)] // swimming ahead
        [TestCase(30f, 1)]
        [TestCase(-70f, -1)] // held lower-middle
        [TestCase(70f, 1)]
        public void TurnRaisesTheFinOnTheTurnSideOfTheScreen(float routeYaw, int screenSide)
        {
            var shark = Show(Guiding(routeYaw)).GetComponent<SharkModel>();
            shark.Tick(1.5f); // past the guidance-start wave

            var (pointed, resting) = FinAxes(shark);
            Assert.That(Vector3.Dot(pointed, Vector3.up), Is.GreaterThan(.3f), "raised");
            Assert.That(Vector3.Dot(pointed, _camera.transform.right * screenSide), Is.GreaterThan(.35f), "points to the turn");
            Assert.That(Vector3.Dot(resting, Vector3.up), Is.LessThan(0f), "other fin rests");
        }

        [TestCase(150f)]
        [TestCase(-170f)]
        public void TurnAroundShowsTheVisitorItsTailThenFacesThemAgain(float routeYaw)
        {
            var shark = Show(Guiding(routeYaw));
            Assert.That(Vector3.Dot(Flat(shark.forward), Flat(_camera.transform.forward)), Is.GreaterThan(.9f), "tail to visitor");

            for (var i = 0; i < 120; i++) Show(Guiding(0f));
            AssertFacesVisitor(shark, 0f, 0f);
        }

        [Test]
        public void TurnAroundStartsWhereTheHudSaysTurnAround()
        {
            var shark = Show(Guiding(125f)); // the HUD still says "Turn right" here

            AssertFacesVisitor(shark, 125f, 25f);
        }

        [Test]
        public void GuidanceStartWaves()
        {
            Show(new IndoorHudView { State = IndoorHudState.Scanning });
            var shark = Show(Guiding(0f)).GetComponent<SharkModel>();
            var high = -1f;
            for (var i = 0; i < 25; i++)
            {
                shark.Tick(.02f);
                high = Mathf.Max(high, FinAxes(shark).raised.y);
            }

            Assert.That(high, Is.GreaterThan(.7f));
        }

        // World long axes of both pectoral fins, the higher one first.
        static (Vector3 raised, Vector3 other) FinAxes(SharkModel shark)
        {
            Vector3 Axis(string name, int side) => System.Array.Find(shark.GetComponentsInChildren<Transform>(),
                part => part.name == name).TransformDirection(Vector3.right * side);
            var left = Axis("Left paddle", -1);
            var right = Axis("Right paddle", 1);
            return left.y > right.y ? (left, right) : (right, left);
        }

        bool OnScreen(Transform shark)
        {
            var at = _camera.WorldToViewportPoint(shark.position);
            return at.z > 0f && at.x is > 0f and < 1f && at.y is > 0f and < 1f;
        }

        void AssertFacesVisitor(Transform shark, float routeYaw, float turned)
        {
            var nose = Flat(shark.forward);
            var toVisitor = Flat(_camera.transform.position - shark.position);
            Assert.That(Vector3.Angle(nose, toVisitor), Is.EqualTo(turned).Within(.05f), "yaw off the visitor");
            // Positive route yaw is to the visitor's right; the nose swings to that side of the screen.
            if (turned > 0f)
                Assert.That(Mathf.Sign(Vector3.Dot(nose, _camera.transform.right)), Is.EqualTo(Mathf.Sign(routeYaw)), "toward route");
        }

        static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z).normalized;
    }
}
