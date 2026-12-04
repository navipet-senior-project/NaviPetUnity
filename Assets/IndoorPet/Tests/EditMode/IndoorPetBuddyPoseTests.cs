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
