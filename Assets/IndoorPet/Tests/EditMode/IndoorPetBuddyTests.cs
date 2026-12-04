using System.Reflection;
using IndoorAr;
using NUnit.Framework;
using UnityEngine;

namespace IndoorPet
{
    public sealed class IndoorPetBuddyTests
    {
        [TestCase(IndoorHudState.Scanning, Phase.Scanning)]
        [TestCase(IndoorHudState.Localized, Phase.Scanning)]
        [TestCase(IndoorHudState.NotFound, Phase.Scanning)]
        [TestCase(IndoorHudState.Straight, Phase.Guiding)]
        [TestCase(IndoorHudState.Arrived, Phase.Arrived)]
        public void MapsHudStateAndCopy(IndoorHudState state, Phase phase)
        {
            var view = new IndoorHudView { State = state, Title = "Guide", Detail = "15 ft" };

            var input = IndoorPetBuddy.MapView(view);

            Assert.That(input.Phase, Is.EqualTo(phase));
            Assert.That(input.Title, Is.EqualTo("Guide"));
            Assert.That(input.Detail, Is.EqualTo("15 ft"));
        }

        [Test]
        public void MapsDownstairsConnectorAndTurn()
        {
            var input = IndoorPetBuddy.MapView(new IndoorHudView
            {
                State = IndoorHudState.Straight, Destination = "119", Floor = 1, CurrentFloor = 2,
                WrongFloor = true, FloorChange = "elevator", StairsApproachM = 8f, ElevatorApproachM = 4f,
                StepFree = true, OffRoute = true, ArrowYaw = -150f
            });

            Assert.That(input.FloorChangeNeeded, Is.True);
            Assert.That(input.DestinationRoom, Is.EqualTo("119"));
            Assert.That(input.DestinationAbove, Is.False);
            Assert.That(input.StairsM, Is.EqualTo(8f));
            Assert.That(input.ElevatorM, Is.EqualTo(4f));
            Assert.That(input.StepFree, Is.True);
            Assert.That(input.OffRoute, Is.True);
            Assert.That(input.TurnAround, Is.True);
            Assert.That(input.TurnSide, Is.EqualTo(-1));
        }

        [Test]
        public void MapsUpstairsWithoutAConnector()
        {
            var input = IndoorPetBuddy.MapView(new IndoorHudView
            {
                State = IndoorHudState.Straight, Floor = 2, CurrentFloor = 1, WrongFloor = true
            });

            Assert.That(input.FloorChangeNeeded, Is.True);
            Assert.That(input.DestinationAbove, Is.True);
            Assert.That(input.StairsM, Is.NaN);
            Assert.That(input.ElevatorM, Is.NaN);
        }

        [Test]
        public void BottomHudCopyHidesOnlyWhileThePetIsShown()
        {
            var root = new GameObject("Pet HUD test");
            try
            {
                var camera = new GameObject("Camera").AddComponent<Camera>();
                camera.transform.SetParent(root.transform, false);
                var hud = new GameObject("HUD").AddComponent<IndoorHud>();
                hud.transform.SetParent(root.transform, false);
                hud.Initialize(camera);
                var buddy = new GameObject("Indoor Pet").AddComponent<IndoorPetBuddy>();
                buddy.transform.SetParent(root.transform, false);
                var lateUpdate = typeof(IndoorPetBuddy).GetMethod("LateUpdate", BindingFlags.Instance | BindingFlags.NonPublic);
                var view = MockIndoorRoute.Snapshot(IndoorHudPreview.DirectionToRoom, 1);

                lateUpdate.Invoke(buddy, null);
                hud.Show(view);
                lateUpdate.Invoke(buddy, null);
                Assert.That(hud.DetailHidden, Is.True, "pet shown");
                Assert.That(hud.transform.Find("HUD Canvas/Safe area/Title").gameObject.activeSelf, Is.False);

                view.Outdoor = true;
                hud.Show(view);
                lateUpdate.Invoke(buddy, null);
                Assert.That(hud.DetailHidden, Is.False, "pet hidden");
                Assert.That(hud.transform.Find("HUD Canvas/Safe area/Title").gameObject.activeSelf, Is.True);
            }
            finally { Object.DestroyImmediate(root); }
        }

        [TestCase(2, 1, true)]
        [TestCase(2, 2, false)]
        [TestCase(2, 0, false)]
        public void ANotFollowingFrameStillReportsTheFloorChange(int floor, int currentFloor, bool needed)
        {
            var input = IndoorPetBuddy.MapView(new IndoorHudView
            {
                State = IndoorHudState.Localized, Floor = floor, CurrentFloor = currentFloor
            });

            Assert.That(input.FloorChangeNeeded, Is.EqualTo(needed));
        }
    }
}
