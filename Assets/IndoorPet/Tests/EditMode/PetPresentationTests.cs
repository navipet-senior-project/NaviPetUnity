using NUnit.Framework;
using UnityEngine;
using UnityEngine.UI;

namespace IndoorPet
{
    public sealed class PetPresentationTests
    {
        GameObject _root;

        [SetUp]
        public void Setup() => _root = new GameObject("Test root");

        [TearDown]
        public void Teardown() => Object.DestroyImmediate(_root);

        [Test]
        public void SharkBuildsWithTappableBodyAndStickerFeatures()
        {
            var shark = _root.AddComponent<SharkModel>();
            shark.Build();

            Assert.That(shark.HitCollider, Is.Not.Null);
            Physics.SyncTransforms();
            Assert.That(shark.HitCollider.Raycast(new Ray(Vector3.forward * 3f, Vector3.back), out _, 4f), Is.True);
            var parts = shark.GetComponentsInChildren<MeshRenderer>();
            var body = System.Array.Find(parts, part => part.name == "Body");
            Assert.That(body.sharedMaterial.shader.name, Is.EqualTo("Universal Render Pipeline/Unlit"));
            foreach (var name in new[]
            {
                "Body", "Dorsal fin", "Tail fin", "Left pectoral fin", "Right pectoral fin",
                "Left eye", "Right eye", "Smile", "Tooth 1", "Body outline",
            })
            {
                Assert.That(System.Array.Exists(parts, part => part.name == name && part.sharedMaterial != null),
                    Is.True, name);
            }
        }

        [Test]
        public void PectoralFinsAreOnePointSixTimesTheArtifactLength()
        {
            var shark = _root.AddComponent<SharkModel>();
            shark.Build();

            foreach (var name in new[] { "Left pectoral fin", "Right pectoral fin" })
            {
                var fin = System.Array.Find(shark.GetComponentsInChildren<MeshFilter>(), part => part.name == name);
                Assert.That(fin.sharedMesh.bounds.size.x, Is.EqualTo(2f * .34f * 1.6f).Within(.03f), name);
            }
        }

        [TestCase(-1)]
        [TestCase(1)]
        public void PointedFinStandsOutOnItsSide(int side)
        {
            var shark = _root.AddComponent<SharkModel>();
            shark.Build();

            shark.SetPoint(side);
            shark.Tick(.5f);

            var pointed = FinAxis(shark, side);
            Assert.That(Vector3.Dot(pointed, Vector3.up), Is.GreaterThan(.3f), "raised");
            Assert.That(Vector3.Dot(pointed, shark.transform.right * side), Is.GreaterThan(.6f), "out to its side");
            Assert.That(Vector3.Dot(FinAxis(shark, -side), Vector3.up), Is.LessThan(0f), "other fin rests");
        }

        [Test]
        public void WaveRaisesAFinThenSettles()
        {
            var shark = _root.AddComponent<SharkModel>();
            shark.Build();
            shark.Tick(.5f);

            shark.Wave();
            var (low, high) = (1f, -1f);
            for (var i = 0; i < 50; i++)
            {
                shark.Tick(.02f);
                var up = Mathf.Max(Vector3.Dot(FinAxis(shark, -1), Vector3.up), Vector3.Dot(FinAxis(shark, 1), Vector3.up));
                (low, high) = (Mathf.Min(low, up), Mathf.Max(high, up));
            }
            Assert.That(high, Is.GreaterThan(.8f), "a fin goes up");
            Assert.That(high - low, Is.GreaterThan(.3f), "and swings");

            shark.Tick(1.5f);
            Assert.That(Vector3.Dot(FinAxis(shark, -1), Vector3.up), Is.LessThan(0f), "left rests");
            Assert.That(Vector3.Dot(FinAxis(shark, 1), Vector3.up), Is.LessThan(0f), "right rests");
        }

        // The fin's long axis in world space, from its root out to its tip.
        static Vector3 FinAxis(SharkModel shark, int side)
        {
            var pivot = System.Array.Find(shark.GetComponentsInChildren<Transform>(),
                part => part.name == (side < 0 ? "Left paddle" : "Right paddle"));
            return pivot.TransformDirection(Vector3.right * side);
        }

        [Test]
        public void BubbleBindsGuidanceAndOnlyShowsCloserBadgeOnShorterApproach()
        {
            var bubble = _root.AddComponent<PetBubble>();
            bubble.Build(_ => { });
            bubble.Bind(new PetOutput
            {
                BubbleTitle = "Room 214 is upstairs",
                BubbleLine = "Elevator or stairs? The stairs are closer.",
                ShowPick = true,
                PickElevatorLabel = "Elevator · 90 ft",
                PickStairsLabel = "Stairs · 45 ft",
                Closer = "stairs",
            });

            var labels = _root.GetComponentsInChildren<Text>();
            Assert.That(System.Array.Find(labels, text => text.name == "Title").text, Is.EqualTo("Room 214 is upstairs"));
            Assert.That(System.Array.Find(labels, text => text.name == "Detail").text,
                Is.EqualTo("Elevator or stairs? The stairs are closer."));
            Assert.That(System.Array.Find(labels, text => text.name == "Elevator label").text, Is.EqualTo("Elevator · 90 ft"));
            Assert.That(System.Array.Find(labels, text => text.name == "Stairs label").text, Is.EqualTo("Stairs · 45 ft"));
            Assert.That(System.Array.FindAll(labels, text => text.text == "closer").Length, Is.EqualTo(1));
            Assert.That(System.Array.Find(labels, text => text.name == "Stairs badge").text, Is.EqualTo("closer"));
        }
    }
}
