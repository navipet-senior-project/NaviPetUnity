using System.Collections.Generic;
using UnityEngine;

namespace IndoorAr.Editor.FlowScenarios
{
    /// <summary>A tracking blip on floor 1 before boarding does not count as lost-in-ride: the tap shows the route at once.</summary>
    public sealed class S15 : FlowScenario
    {
        public override string Id => "S15";
        public override string Spec => "#113 tracking blip on approach floor only, ride with tracking held, tap: route at once, no finding-your-way card";

        public override IEnumerable<FlowStep> Steps()
        {
            yield return Start(new FlowStart { Door = "VEC330", Near = "VECelev1", Offset = new Vector3(3f, 0f, 0f), StepFree = true });
            yield return Walk(1f);
            yield return TrackingLost();
            yield return TrackingRegained();
            yield return Check("approach-blip", new Expect { State = IndoorArState.Localizing });
            yield return LocalizeOn(1);
            yield return Check("approach-relocalized", new Expect
            {
                Connector = "elevator", RouteFloor = 1, EndPin = "VECelev1", State = IndoorArState.Pinned,
                Buttons = new[] { "I'm on Floor 3" },
            });
            yield return WalkLeg();
            yield return Ride(3);
            yield return Tap("I'm on Floor 3");
            yield return Check("exit-route-at-once", new Expect
            {
                Connector = "elevator", RouteFloor = 3, RouteStart = "VECelev3", EndPin = "door",
                NotTitle = LiveDoorHud.FindingWayTitle, State = IndoorArState.Pinned,
            }.And("tracking lost in ride", "False", d => FlowDriver.Field<bool>(d.Runner, "_elevatorTrackingLost").ToString()));
            yield return TurnToRoute();
            yield return Check("exit-ribbon", new Expect { RouteFloor = 3, RouteLine = true, NotTitle = LiveDoorHud.FindingWayTitle });
        }
    }
}
