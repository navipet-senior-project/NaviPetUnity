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

        [Test]
        public void BubbleHoldsOneRectAcrossDistanceTicksAndPopsOnlyForANewInstruction()
        {
            var bubble = _root.AddComponent<PetBubble>();
            bubble.Build(_ => { });
            var card = System.Array.Find(_root.GetComponentsInChildren<RectTransform>(), rect => rect.name == "Speech bubble");
            var distance = System.Array.Find(_root.GetComponentsInChildren<Text>(), text => text.name == "Distance");
            var turn = new PetOutput { BubbleTitle = "Turn left", BubbleLine = "Look this way to pick up the path" };

            bubble.Bind(turn, "60 ft");
            bubble.Place(new Vector2(100f, 900f), 196f, 1f);
            var rect = (card.anchoredPosition, card.sizeDelta);
            Assert.That(card.sizeDelta.x, Is.GreaterThan(0f));
            Assert.That(card.sizeDelta.y, Is.GreaterThan(0f));
            for (var feet = 55; feet >= 10; feet -= 5)
            {
                bubble.Bind(turn, feet + " ft");
                // The shark's head moves every tick; the box must not follow it.
                bubble.Place(new Vector2(100f + feet * 7f, 900f - feet * 5f), 196f, 0f);
                Assert.That(distance.text, Is.EqualTo(feet + " ft"));
                Assert.That((card.anchoredPosition, card.sizeDelta), Is.EqualTo(rect), feet + " ft moved the box");
                Assert.That(card.localScale, Is.EqualTo(Vector3.one), feet + " ft popped the box");
            }

            bubble.Bind(new PetOutput { BubbleTitle = "Turn right", BubbleLine = "Look this way to pick up the path" }, "10 ft");
            bubble.Place(new Vector2(300f, 700f), 196f, 0f);
            Assert.That(card.localScale.x, Is.LessThan(1f), "a new instruction pops");
            Assert.That((card.anchoredPosition, card.sizeDelta), Is.EqualTo(rect));
        }

        [Test]
        public void BubbleDistanceSlotNeverWrapsFromZeroTo999()
        {
            var bubble = _root.AddComponent<PetBubble>();
            bubble.Build(_ => { });
            var distance = System.Array.Find(_root.GetComponentsInChildren<Text>(), text => text.name == "Distance");
            var title = System.Array.Find(_root.GetComponentsInChildren<Text>(), text => text.name == "Title");
            foreach (var unit in new[] { " ft", " m" })
            for (var value = 0; value <= 999; value++)
            {
                bubble.Bind(new PetOutput { BubbleTitle = "Turn left" }, value + unit);
                bubble.Place(new Vector2(500f, 900f), 196f, 1f);
                Assert.That(distance.preferredWidth, Is.LessThanOrEqualTo(distance.rectTransform.rect.width), value + unit);
            }
            Assert.That(distance.horizontalOverflow, Is.EqualTo(HorizontalWrapMode.Overflow));
            var titleCorners = new Vector3[4];
            var distanceCorners = new Vector3[4];
            title.rectTransform.GetWorldCorners(titleCorners);
            distance.rectTransform.GetWorldCorners(distanceCorners);
            Assert.That(titleCorners[2].x, Is.LessThanOrEqualTo(distanceCorners[0].x), "instruction runs into the distance slot");
        }
    }
}
