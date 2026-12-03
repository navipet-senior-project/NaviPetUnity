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
