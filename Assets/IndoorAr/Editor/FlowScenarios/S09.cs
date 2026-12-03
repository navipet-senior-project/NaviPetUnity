using System.Collections.Generic;
using UnityEngine;

namespace IndoorAr.Editor.FlowScenarios
{
    /// <summary>Reference scenario: elevator up, tracking held, "I'm on Floor 3" tap, walk the exit to the door.</summary>
    public sealed class S09 : FlowScenario
    {
        public override string Id => "S09";
        public override string Spec => "#113 up ride 1->3, tracking held, tap \"I'm on Floor 3\": exit route at once from the lobby pin, walk to the door -> arrived";

        public override IEnumerable<FlowStep> Steps()
        {
            yield return Start(new FlowStart { Door = "VEC330", Near = "VECelev1", Offset = new Vector3(3f, 0f, 0f), StepFree = true });
            yield return Walk(1f); // off the 0.5 m stub the start snaps onto, so the ribbon is in view
            yield return Check("approach", new Expect
            {
                Connector = "elevator", RouteFloor = 1, EndPin = "VECelev1", RouteLine = true,
                Buttons = new[] { "I'm on Floor 3" },
            });
            yield return WalkLeg();
            yield return Ride(3);
            yield return Check("riding", new Expect
            {
                Connector = "elevator", Buttons = new[] { "I'm on Floor 3" }, State = IndoorArState.Pinned,
            });
            yield return Tap("I'm on Floor 3");
            // No pose has answered: the route must not wait for a position check.
            yield return Check("exit-route-at-once", new Expect
            {
                Connector = "elevator", RouteFloor = 3, RouteStart = "VECelev3", EndPin = "door",
                NoButtons = new[] { "I'm on Floor 3" }, NotTitle = LiveDoorHud.FindingWayTitle, State = IndoorArState.Pinned,
            }.And("exit fixes requested", "1", d => d.Localizer.ElevatorExitCalls.ToString()));
            yield return TurnToRoute();
            yield return Check("exit-ribbon", new Expect { RouteFloor = 3, RouteLine = true, Title = "*", State = IndoorArState.Pinned });
            yield return WalkLeg();
            yield return Check("at-door", new Expect { RouteFloor = 3, Buttons = new[] { "I'm here" }, State = IndoorArState.Pinned });
            yield return Tap("I'm here");
            yield return Check("arrival-card", new Expect { State = IndoorArState.Arrived, Buttons = new[] { "Done" } });
            yield return Tap("Done");
            yield return Check("arrived", new Expect { Result = "\"status\":\"arrived\"" });
        }
    }
}
