using System.Collections.Generic;

namespace IndoorAr.Editor.FlowScenarios
{
    /// <summary>S09 going down: elevator 3->1, tracking held, "I'm on Floor 1" tap, walk the exit to VEC119.</summary>
    public sealed class S10 : FlowScenario
    {
        public override string Id => "S10";
        public override string Spec => "#113 down ride 3->1, tracking held, tap \"I'm on Floor 1\": exit route at once from the lobby pin, walk to the door -> arrived";

        public override IEnumerable<FlowStep> Steps()
        {
            yield return Start(new FlowStart { Door = "VEC119", Near = "VECelev3" });
            yield return Check("approach", new Expect
            {
                Connector = "elevator", RouteFloor = 3, EndPin = "VECelev3", Buttons = new[] { "I'm on Floor 1" },
            });
            yield return WalkLeg();
            yield return Ride(1);
            yield return Check("riding", new Expect
            {
                Connector = "elevator", Buttons = new[] { "I'm on Floor 1" }, State = IndoorArState.Pinned,
            });
            yield return Tap("I'm on Floor 1");
            yield return Check("exit-route-at-once", new Expect
            {
                Connector = "elevator", RouteFloor = 1, RouteStart = "VECelev1", EndPin = "door",
                NoButtons = new[] { "I'm on Floor 1" }, NotTitle = LiveDoorHud.FindingWayTitle, State = IndoorArState.Pinned,
            }.And("exit fixes requested", "1", d => d.Localizer.ElevatorExitCalls.ToString()));
            yield return TurnToRoute();
            yield return Check("exit-ribbon", new Expect { RouteFloor = 1, RouteLine = true, Title = "*", State = IndoorArState.Pinned });
            yield return WalkLeg();
            yield return Check("at-door", new Expect { RouteFloor = 1, Buttons = new[] { "I'm here" }, State = IndoorArState.Pinned });
            yield return Tap("I'm here");
            yield return Check("arrival-card", new Expect { State = IndoorArState.Arrived, Buttons = new[] { "Done" } });
            yield return Tap("Done");
            yield return Check("arrived", new Expect { Result = "\"status\":\"arrived\"" });
        }
    }
}
