using System.Collections.Generic;
using UnityEngine;

namespace IndoorAr.Editor.FlowScenarios
{
    /// <summary>Elevator 1->3, barometer settles on floor 2, user taps "I'm on Floor 3": the tap wins and the mismatch is logged.</summary>
    public sealed class S11 : FlowScenario
    {
        public override string Id => "S11";
        public override string Spec => "#113 tap vs barometer mismatch (tap 3, barometer 2): tap wins, mismatch logged";

        public override IEnumerable<FlowStep> Steps()
        {
            yield return Start(new FlowStart { Door = "VEC330", Near = "VECelev1", Offset = new Vector3(3f, 0f, 0f), StepFree = true });
            yield return Walk(1f);
            yield return WalkLeg();
            yield return Ride(2);
            yield return Advance(12f); // the car stops on 2: pressure holds past the settle window
            yield return Check("barometer-on-2", new Expect
            {
                Connector = "elevator", Buttons = new[] { "I'm on Floor 3" },
            }.And("settled barometer floor", "2", d => d.Session.Fusion.SettledBarometerFloor(d.Session.PressureClock()).ToString()));
            yield return Tap("I'm on Floor 3");
            yield return Check("tap-wins", new Expect
            {
                Connector = "elevator", RouteFloor = 3, RouteStart = "VECelev3", EndPin = "door",
                NoButtons = new[] { "I'm on Floor 3" }, NotTitle = "Wrong floor", State = IndoorArState.Pinned,
                Log = "[IndoorAr] elevator exit tap floor=3 barometer=2",
            });
            yield return TurnToRoute();
            yield return Check("exit-ribbon", new Expect { RouteFloor = 3, RouteLine = true, NotTitle = "Wrong floor", State = IndoorArState.Pinned });
        }
    }
}
