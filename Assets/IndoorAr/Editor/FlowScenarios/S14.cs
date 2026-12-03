using System.Collections.Generic;
using UnityEngine;

namespace IndoorAr.Editor.FlowScenarios
{
    /// <summary>Tracking lost in the car, then the tap: "Step out of the elevator" card with no route line until a floor-3 pose lands.</summary>
    public sealed class S14 : FlowScenario
    {
        public override string Id => "S14";
        public override string Spec => "#113 tracking lost during ride, then tap: finding-your-way card, no route line; floor-3 pose -> card gone, route shows without another tap";

        public override IEnumerable<FlowStep> Steps()
        {
            yield return Start(new FlowStart { Door = "VEC330", Near = "VECelev1", Offset = new Vector3(3f, 0f, 0f), StepFree = true });
            yield return Walk(1f);
            yield return WalkLeg();
            yield return Ride(3);
            yield return TrackingLost();
            yield return Check("tracking-lost-in-ride", new Expect { Buttons = new[] { "I'm on Floor 3" } });
            yield return TrackingRegained();
            yield return Tap("I'm on Floor 3");
            yield return Check("finding-your-way", new Expect
            {
                Title = LiveDoorHud.FindingWayTitle, RouteLine = false, NoButtons = new[] { "I'm on Floor 3" },
            }.And("exit fixes requested", "1", d => d.Localizer.ElevatorExitCalls.ToString()));
            yield return LocalizeOn(3);
            yield return Check("pose-lands-route-shows", new Expect
            {
                NotTitle = LiveDoorHud.FindingWayTitle, RouteLine = true, RouteFloor = 3, EndPin = "door",
                NoButtons = new[] { "I'm on Floor 3" }, State = IndoorArState.Pinned,
            });
        }
    }
}
