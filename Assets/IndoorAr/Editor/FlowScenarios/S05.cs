using System.Collections.Generic;
using UnityEngine;

namespace IndoorAr.Editor.FlowScenarios
{
    public sealed class S05 : FlowScenario
    {
        public override string Id => "S05";
        public override string Spec => "#111 approaches on all five floors end at the lobby pin and up/down exits start there";

        public override IEnumerable<FlowStep> Steps()
        {
            for (var floor = 1; floor <= 5; floor++)
            {
                var destination = floor == 1 ? 3 : 1;
                var lobby = $"VECelev{floor}";
                var exitLobby = $"VECelev{destination}";
                var exitButton = $"I'm on Floor {destination}";
                yield return Start(new FlowStart
                {
                    Door = floor == 1 ? "VEC330" : "VEC119", Near = lobby, Offset = new Vector3(3f, 0f, 0f), StepFree = true,
                });
                yield return Walk(1f);
                yield return Check($"floor-{floor}-approach-lobby", new Expect
                {
                    Connector = "elevator", RouteFloor = floor, EndPin = lobby, Buttons = new[] { exitButton },
                }.And("departure marker", lobby, d => d.NamePoint(d.Plan.ElevatorLeg?.EntryMarker, d.Plan.ElevatorLeg != null))
                 .And("landing marker", exitLobby, d => d.NamePoint(d.Plan.ElevatorLeg?.ExitMarker, d.Plan.ElevatorLeg != null)));
                yield return WalkLeg();
                if (floor != 1 && floor != 3) continue;

                yield return Ride(destination);
                yield return Tap(exitButton);
                yield return TurnToRoute();
                yield return Advance(IndoorFloorBarometer.SettleWindowS + 1f);
                yield return Check($"floor-{floor}-to-{destination}-exit-lobby", new Expect
                {
                    Connector = "elevator", RouteFloor = destination, RouteStart = exitLobby, EndPin = "door",
                    RouteLine = true, NoButtons = new[] { exitButton },
                }.And("floor trend chip", "absent", d => d.View.FloorTrendText ?? "absent"));
                yield return WalkLeg();
            }
        }
    }
}
