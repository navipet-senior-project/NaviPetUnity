using System.Collections.Generic;
using UnityEngine;

namespace IndoorAr.Editor.FlowScenarios
{
    /// <summary>Tracking lost in the car, tap, background exit fix fails: a full re-localization starts and the card stays.</summary>
    public sealed class S16 : FlowScenario
    {
        public override string Id => "S16";
        public override string Spec => "#113 tracking lost in ride + background fix fails: full re-localization starts, finding-your-way card stays";

        int _attempts;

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
            yield return Do("note attempts", d => _attempts = d.Localizer.AttemptCount);
            yield return LocalizeFails();
            yield return Advance(1f);
            yield return Check("fix-fails-full-relocalization", new Expect
            {
                Title = LiveDoorHud.FindingWayTitle, RouteLine = false, State = IndoorArState.Localizing,
            }.And("new full attempt", "True", d => (d.Localizer.AttemptCount > _attempts).ToString())
             .And("exit fixes requested", "1", d => d.Localizer.ElevatorExitCalls.ToString()));
            yield return LocalizeOn(3);
            yield return Walk(1f); // step out of the car onto the exit route (the fake pose lands ~0.6 m off the lobby pin)
            yield return Check("full-fix-lands", new Expect
            {
                NotTitle = LiveDoorHud.FindingWayTitle, RouteLine = true, RouteFloor = 3, EndPin = "door", State = IndoorArState.Pinned,
            });
        }
    }
}
