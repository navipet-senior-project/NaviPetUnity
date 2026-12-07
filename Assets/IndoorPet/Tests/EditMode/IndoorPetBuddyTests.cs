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

        [TestCase(IndoorHudState.Straight, true, false)]
        [TestCase(IndoorHudState.Localized, false, false)]
        [TestCase(IndoorHudState.NotFound, false, false)]
        [TestCase(IndoorHudState.NotFound, false, true)]
        public void FloorButtonsClearThePetAndAnyFailureCard(IndoorHudState state, bool pick, bool retry)
        {
            var root = new GameObject("HUD layout test");
            try
            {
                var view = new IndoorHudView
                {
                    State = state, ShowRetry = retry, SwitchConnectorLabel = "Use stairs",
                    ElevatorExitLabel = "I'm on Floor 3",
                };
                var hud = root.AddComponent<IndoorHud>();
                hud.Initialize(root.AddComponent<Camera>());
                hud.Show(view);
                var bubble = root.AddComponent<PetBubble>();
                bubble.Build(_ => { });
                bubble.Bind(new PetOutput { ShowPick = pick });
                Canvas.ForceUpdateCanvases();
                bubble.Place(new Rect(0, 0, 1080, 1920), new Vector2(1080, 1920), null,
                    IndoorPetBuddy.BottomClearance(view, pick), 1f);
                var bubbleBottom = root.transform.Find("Pet overlay/Safe area/Speech bubble").GetComponent<RectTransform>().anchoredPosition.y;
                var safe = root.transform.Find("HUD Canvas/Safe area");
                var card = safe.Find("Failure card") as RectTransform;
                foreach (var button in safe.GetComponentsInChildren<UnityEngine.UI.Button>())
                {
                    if (button.name != "Switch connector" && button.name != "Elevator exit" && button.name != "Here") continue;
                    var rect = (RectTransform)button.transform;
                    var top = rect.anchoredPosition.y + rect.rect.height;
                    Assert.That(top, Is.LessThan(bubbleBottom), button.name);
                    if (pick)
                    {
                        var choices = (RectTransform)root.transform.Find("Pet overlay/Safe area/Connector choices");
                        Assert.That(top, Is.LessThan(choices.anchoredPosition.y), button.name);
                    }
                    if (card != null) Assert.That(rect.anchoredPosition.y, Is.GreaterThan(card.offsetMax.y), button.name);
                }
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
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
        public void ElevatorLobbyInstructionReachesThePetWithoutAConnectorPicker()
        {
            var input = IndoorPetBuddy.MapView(new IndoorHudView
            {
                State = IndoorHudState.Straight, Title = "Take the elevator", Floor = 4, CurrentFloor = 3,
                StairsApproachM = 8f, ElevatorApproachM = 4f, ConnectorUsed = "elevator",
            });

            var output = new IndoorPetBrain().Step(input, 0f);

            Assert.That(output.BubbleTitle, Is.EqualTo("Take the elevator"));
            Assert.That(output.ConnectorChoice, Is.EqualTo("elevator"));
            Assert.That(output.ShowPick, Is.False);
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
