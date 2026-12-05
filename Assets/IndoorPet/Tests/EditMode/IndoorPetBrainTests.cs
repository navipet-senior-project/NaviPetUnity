using NUnit.Framework;

namespace IndoorPet.Tests
{
    public class IndoorPetBrainTests
    {
        [Test]
        public void FirstPokeShowsQuipAndReacts()
        {
            var brain = new IndoorPetBrain();

            brain.Poke();
            var output = brain.Step(default, 0f);

            Assert.That(output.BubbleTitle, Is.EqualTo("Hehe, that tickles!"));
            Assert.That(output.Reaction, Is.EqualTo(Reaction.Wiggle));
        }

        [Test]
        public void PokesClimbTheLadderAndResetAfterSixSeconds()
        {
            var brain = new IndoorPetBrain();
            var ladder = new[]
            {
                ("Hehe, that tickles!", Reaction.Wiggle),
                ("Boop received.", Reaction.Squash),
                ("Okay, that's kinda funny.", Reaction.Spin),
                ("Eyes on the hallway, please.", Reaction.Puff),
                ("Don't poke me anymore! 😤", Reaction.Puff),
                ("Fine. I'm a rug now.", Reaction.Flop),
                ("Fine. I'm a rug now.", Reaction.Flop),
            };

            foreach (var (title, reaction) in ladder)
            {
                brain.Poke();
                var output = brain.Step(default, 0.1f);
                Assert.That(output.BubbleTitle, Is.EqualTo(title));
                Assert.That(output.Reaction, Is.EqualTo(reaction));
            }

            brain.Step(default, 6f);
            brain.Poke();
            Assert.That(brain.Step(default, 0f).Reaction, Is.EqualTo(Reaction.Wiggle));
        }

        [TestCase("28 ft", "Still: turn left · 28 ft")]
        [TestCase("", "Still: turn left")]
        public void QuipShowsCurrentGuidanceForTwoPointFourSeconds(string detail, string still)
        {
            var brain = new IndoorPetBrain();
            var input = new PetInput { Title = "TURN LEFT", Detail = detail };

            brain.Poke();
            Assert.That(brain.Step(input, 0f).IsQuip, Is.True);
            var later = brain.Step(input, 2.39f);
            Assert.That(later.BubbleTitle, Is.EqualTo("Hehe, that tickles!"));
            Assert.That(later.BubbleLine, Is.EqualTo(still));
            Assert.That(later.Reaction, Is.EqualTo(Reaction.None));

            var expired = brain.Step(input, 0.01f);
            Assert.That(expired.IsQuip, Is.False);
            Assert.That(expired.BubbleTitle, Is.EqualTo(input.Title));
            Assert.That(expired.BubbleLine, Is.EqualTo(detail));
        }

        [Test]
        public void QuipUsesDistanceWhenGuidanceDetailIsAnInstruction()
        {
            var brain = new IndoorPetBrain();
            var input = new PetInput { Title = "Turn left", Detail = "Keep to the hallway", Distance = "28 ft" };

            brain.Poke();

            Assert.That(brain.Step(input, 0f).BubbleLine, Is.EqualTo("Still: turn left · 28 ft"));
        }

        [TestCase(true, 8.5f, 24f, "upstairs", "stairs", "The stairs are closer.", "Stairs · 28 ft", "Elevator · 79 ft")]
        [TestCase(false, 24f, 8.5f, "downstairs", "elevator", "The elevator is closer.", "Stairs · 79 ft", "Elevator · 28 ft")]
        public void FloorQuestionShowsBothDistancesAndTheCloserConnector(bool above, float stairs, float elevator,
            string direction, string closer, string advice, string stairsLabel, string elevatorLabel)
        {
            var input = FloorChange();
            input.DestinationAbove = above;
            input.StairsM = stairs;
            input.ElevatorM = elevator;

            var output = new IndoorPetBrain().Step(input, 0f);

            Assert.That(output.ShowPick, Is.True);
            Assert.That(output.BubbleTitle, Is.EqualTo($"Room 214 is {direction}"));
            Assert.That(output.BubbleLine, Is.EqualTo("Elevator or stairs? " + advice));
            Assert.That(output.PickStairsLabel, Is.EqualTo(stairsLabel));
            Assert.That(output.PickElevatorLabel, Is.EqualTo(elevatorLabel));
            Assert.That(output.Closer, Is.EqualTo(closer));
            Assert.That(output.ConnectorChoice, Is.Null);
            Assert.That(output.ShowSwitch, Is.False);
        }

        [Test]
        public void PickerUpdatesDistancesAsTheUserWalks()
        {
            var brain = new IndoorPetBrain();
            var input = FloorChange();
            Assert.That(brain.Step(input, 0f).PickStairsLabel, Is.EqualTo("Stairs · 28 ft"));
            input.StairsM = 3f;
            input.ElevatorM = 12f;
            var output = brain.Step(input, 0f);
            Assert.That(output.PickStairsLabel, Is.EqualTo("Stairs · 10 ft"));
            Assert.That(output.PickElevatorLabel, Is.EqualTo("Elevator · 39 ft"));
        }

        [TestCase(true, 8.5f, 24f, true)]
        [TestCase(true, float.NaN, 24f, false)]
        [TestCase(true, 8.5f, float.NaN, false)]
        [TestCase(true, 8.5f, float.PositiveInfinity, false)]
        [TestCase(true, float.NegativeInfinity, 24f, false)]
        [TestCase(false, 8.5f, 24f, false)]
        public void MissingConnectorOrStepFreeRequestKeepsHudGuidance(bool floorChange, float stairs, float elevator,
            bool stepFree)
        {
            var input = FloorChange();
            input.FloorChangeNeeded = floorChange;
            input.StairsM = stairs;
            input.ElevatorM = elevator;
            input.StepFree = stepFree;

            var output = new IndoorPetBrain().Step(input, 0f);

            Assert.That(output.ShowPick, Is.False);
            Assert.That(output.ShowSwitch, Is.False);
            Assert.That(output.ConnectorChoice, Is.Null);
            Assert.That(output.BubbleTitle, Is.EqualTo(input.Title));
            Assert.That(output.BubbleLine, Is.EqualTo(input.Detail));
        }

        [Test]
        public void ChoosingTheFartherConnectorOverridesTheDefaultAndSwitchToggles()
        {
            var brain = new IndoorPetBrain();
            var input = FloorChange();
            brain.Step(input, 0f);

            brain.Choose("elevator");
            var picked = brain.Step(input, 0f);
            Assert.That(picked.ConnectorChoice, Is.EqualTo("elevator"));
            Assert.That(picked.ShowPick, Is.False);
            Assert.That(picked.BubbleTitle, Is.EqualTo(input.Title));
            Assert.That(picked.ShowSwitch, Is.True);
            Assert.That(picked.SwitchLabel, Is.EqualTo("Switch to stairs"));

            brain.SwitchConnector();
            var switched = brain.Step(input, 0f);
            Assert.That(switched.ConnectorChoice, Is.EqualTo("stairs"));
            Assert.That(switched.SwitchLabel, Is.EqualTo("Switch to elevator"));

            brain.SwitchConnector();
            Assert.That(brain.Step(input, 0f).ConnectorChoice, Is.EqualTo("elevator"));
        }

        [TestCase("stairs", "Switch to elevator")]
        [TestCase("elevator", "Switch to stairs")]
        public void UsingAConnectorCountsAsChoosingItAndHidesThePicker(string used, string switchLabel)
        {
            var brain = new IndoorPetBrain();
            var input = FloorChange();
            Assert.That(brain.Step(input, 0f).ShowPick, Is.True);

            input.ConnectorUsed = used;
            var output = brain.Step(input, 0f);

            Assert.That(output.ShowPick, Is.False);
            Assert.That(output.ConnectorChoice, Is.EqualTo(used));
            Assert.That(output.BubbleTitle, Is.EqualTo(input.Title));
            Assert.That(output.SwitchLabel, Is.EqualTo(switchLabel));

            input.ConnectorUsed = null;
            Assert.That(brain.Step(input, 0f).ConnectorChoice, Is.EqualTo(used));
        }

        [TestCase(false, false)]
        [TestCase(true, true)]
        public void FloorArrivalOrStepFreeClearsAChoice(bool floorChange, bool stepFree)
        {
            var brain = new IndoorPetBrain();
            var input = FloorChange();
            brain.Choose("stairs");
            Assert.That(brain.Step(input, 0f).ConnectorChoice, Is.EqualTo("stairs"));

            input.FloorChangeNeeded = floorChange;
            input.StepFree = stepFree;
            Assert.That(brain.Step(input, 0f).ConnectorChoice, Is.Null);
            Assert.That(brain.Step(FloorChange(), 0f).ShowPick, Is.True);
        }

        [Test]
        public void AScanningFrameKeepsAChoiceAndNeverAsks()
        {
            var brain = new IndoorPetBrain();
            var scanning = FloorChange();
            scanning.Phase = Phase.Scanning;
            Assert.That(brain.Step(scanning, 0f).ShowPick, Is.False);

            brain.Choose("elevator");
            var lost = brain.Step(scanning, 0f);
            Assert.That(lost.ConnectorChoice, Is.EqualTo("elevator"));
            Assert.That(lost.ShowSwitch, Is.False);
            Assert.That(brain.Step(FloorChange(), 0f).ShowPick, Is.False);
        }

        [TestCase(Phase.Guiding, false, false, false, Mood.Idle, true, 0)]
        [TestCase(Phase.Guiding, false, false, true, Mood.Happy, true, 1)]
        [TestCase(Phase.Guiding, true, false, true, Mood.Worried, true, -1)]
        [TestCase(Phase.Guiding, false, true, false, Mood.Worried, false, 1)]
        [TestCase(Phase.Scanning, false, false, false, Mood.Worried, false, 0)]
        [TestCase(Phase.Arrived, false, false, true, Mood.Celebrate, false, 0)]
        [TestCase(Phase.Hidden, false, false, false, Mood.Idle, false, 0)]
        public void MoodSwimmingAndFinFollowGuidance(Phase phase, bool offRoute, bool turnAround, bool near,
            Mood mood, bool swimming, int turnSide)
        {
            var input = new PetInput
            {
                Phase = phase,
                Title = phase == Phase.Arrived ? "You made it!" : "Go straight",
                Detail = phase == Phase.Arrived ? "Room 214 · Floor 2" : "28 ft",
                TurnSide = turnSide,
                OffRoute = offRoute,
                TurnAround = turnAround,
                NearDestination = near,
            };

            var output = new IndoorPetBrain().Step(input, 0f);

            Assert.That(output.Mood, Is.EqualTo(mood));
            Assert.That(output.Swimming, Is.EqualTo(swimming));
            Assert.That(output.Point, Is.EqualTo(turnSide));
            Assert.That(output.BubbleTitle, Is.EqualTo(input.Title));
            Assert.That(output.BubbleLine, Is.EqualTo(input.Detail));
        }

        [Test]
        public void FloorQuestionLooksHappyAndDoesNotPoint()
        {
            var input = FloorChange();
            input.TurnSide = -1;

            var output = new IndoorPetBrain().Step(input, 0f);

            Assert.That(output.Mood, Is.EqualTo(Mood.Happy));
            Assert.That(output.Point, Is.Zero);
        }

        [Test]
        public void WavesWhenGuidanceStartsAndOnArrival()
        {
            var brain = new IndoorPetBrain();

            Assert.That(brain.Step(new PetInput { Phase = Phase.Scanning }, .1f).Wave, Is.False);
            Assert.That(brain.Step(new PetInput { Phase = Phase.Guiding }, .1f).Wave, Is.True, "guidance start");
            Assert.That(brain.Step(new PetInput { Phase = Phase.Guiding }, .1f).Wave, Is.False);
            Assert.That(brain.Step(new PetInput { Phase = Phase.Arrived }, .1f).Wave, Is.True, "arrival");
            Assert.That(brain.Step(new PetInput { Phase = Phase.Arrived }, .1f).Wave, Is.False);
        }

        [Test]
        public void RelocalizingMidRouteDoesNotWaveAgain()
        {
            var brain = new IndoorPetBrain();

            Assert.That(brain.Step(new PetInput { Phase = Phase.Guiding }, .1f).Wave, Is.True, "guidance start");
            Assert.That(brain.Step(new PetInput { Phase = Phase.Scanning }, .1f).Wave, Is.False);
            Assert.That(brain.Step(new PetInput { Phase = Phase.Guiding }, .1f).Wave, Is.False, "relocalized");
        }

        [Test]
        public void WavesOnTheFirstPokeOnly()
        {
            var brain = new IndoorPetBrain();
            brain.Step(default, 1f);

            brain.Poke();
            Assert.That(brain.Step(default, 0f).Wave, Is.True, "first poke");
            brain.Poke();
            Assert.That(brain.Step(default, .5f).Wave, Is.False, "second poke");
        }

        [Test]
        public void WalkingStraightWavesEveryTwentyToThirtySeconds()
        {
            var brain = new IndoorPetBrain();
            var straight = new PetInput { Phase = Phase.Guiding, Title = "Go straight", Distance = "200 ft" };
            var waves = new System.Collections.Generic.List<float>();

            for (var t = 0f; t <= 120f; t += .25f)
                if (brain.Step(straight, .25f).Wave) waves.Add(t);

            Assert.That(waves[0], Is.Zero, "guidance start");
            Assert.That(waves.Count, Is.GreaterThanOrEqualTo(4));
            for (var i = 1; i < waves.Count; i++)
                Assert.That(waves[i] - waves[i - 1], Is.InRange(20f, 30f), $"gap before wave {i}");
            Assert.That(120f - waves[^1], Is.LessThan(30f));
        }

        [Test]
        public void TurningDoesNotWave()
        {
            var brain = new IndoorPetBrain();
            var turning = new PetInput { Phase = Phase.Guiding, TurnSide = 1 };
            brain.Step(turning, .25f);

            for (var t = 0f; t <= 60f; t += .25f)
                Assert.That(brain.Step(turning, .25f).Wave, Is.False, $"t={t}");
        }

        static PetInput FloorChange() => new PetInput
        {
            Phase = Phase.Guiding,
            Title = "Go straight",
            Detail = "28 ft",
            FloorChangeNeeded = true,
            DestinationRoom = "214",
            DestinationAbove = true,
            StairsM = 8.5f,
            ElevatorM = 24f,
        };
    }
}
