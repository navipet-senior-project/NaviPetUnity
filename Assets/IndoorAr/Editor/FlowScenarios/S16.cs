using System.Collections.Generic;
using UnityEngine;

namespace IndoorAr.Editor.FlowScenarios
{
    /// <summary>The elevator fix retries after a failure. The finding-your-way card stays until heading is recovered.</summary>
    public sealed class S16 : FlowScenario
    {
        public override string Id => "S16";
        public override string Spec => "#149 tracking lost in ride + background fix fails: retry after 3 s, finding-your-way card stays";

        public override IEnumerable<FlowStep> Steps()
        {
            yield return Start(new FlowStart { Door = "VEC330", Near = "VECelev1", Offset = new Vector3(3f, 0f, 0f), StepFree = true });
            yield return Walk(1f);
            yield return WalkLeg();
            yield return Ride(3);
            yield return TrackingLost();
            yield return TrackingRegained();
            yield return Tap("I'm on Floor 3");
            yield return Check("finding-your-way", new Expect { Title = LiveDoorHud.FindingWayTitle, RouteLine = false }
                .And("exit fixes requested", "1", d => d.Localizer.ElevatorExitCalls.ToString()));
            yield return LocalizeFails();
            yield return Advance(1f);
            yield return Check("wait-before-retry", new Expect
            {
                Title = LiveDoorHud.FindingWayTitle, RouteLine = false, State = IndoorArState.Pinned,
            }.And("exit fixes requested", "1", d => d.Localizer.ElevatorExitCalls.ToString()));
            yield return Advance(2f);
            yield return Check("exit-fix-retries", new Expect
            {
                Title = LiveDoorHud.FindingWayTitle, RouteLine = false, State = IndoorArState.Pinned,
            }.And("exit fixes requested", "2", d => d.Localizer.ElevatorExitCalls.ToString()));
            yield return LocalizeOn(3);
            yield return Walk(1f); // step out of the car onto the exit route (the fake pose lands ~0.6 m off the lobby pin)
            yield return Check("retry-fix-lands", new Expect
            {
                NotTitle = LiveDoorHud.FindingWayTitle, RouteLine = true, RouteFloor = 3, EndPin = "door", State = IndoorArState.Pinned,
            });
        }
    }
}
