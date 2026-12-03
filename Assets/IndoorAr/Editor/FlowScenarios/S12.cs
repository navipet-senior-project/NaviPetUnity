using System.Collections.Generic;
using UnityEngine;

namespace IndoorAr.Editor.FlowScenarios
{
    /// <summary>Elevator 1->3 with no tap: the settled barometer confirms the exit, the exit fix lands, the exit route shows.</summary>
    public sealed class S12 : FlowScenario
    {
        public override string Id => "S12";
        public override string Spec => "#113 no tap: barometer settles on floor 3 -> exit confirmed automatically, exit route shows";

        static string Chip(FlowDriver d) => d.View?.FloorTrendText ?? "none";

        public override IEnumerable<FlowStep> Steps()
        {
            yield return Start(new FlowStart { Door = "VEC330", Near = "VECelev1", Offset = new Vector3(3f, 0f, 0f), StepFree = true });
            yield return Walk(1f);
            yield return WalkLeg();
            yield return Ride(3);
            yield return Check("riding", new Expect
            {
                Connector = "elevator", Buttons = new[] { "I'm on Floor 3" },
            }.And("floor trend chip", "Moving up", Chip));
            yield return Advance(12f); // doors open on 3, pressure holds past the settle window
            yield return Check("barometer-settled-on-3", new Expect
            {
                Connector = "elevator", State = IndoorArState.Localizing, NotTitle = "Wrong floor",
            }.And("settled barometer floor", "3", d => d.Session.Fusion.SettledBarometerFloor(d.Session.PressureClock()).ToString())
             .And("exit fixes requested", "1", d => d.Localizer.ElevatorExitCalls.ToString())
             .And("floor trend chip", "none", Chip));
            yield return LocalizeOn(3);
            yield return Walk(1f); // step out of the car onto the exit route (the fake pose lands ~0.6 m off the lobby pin)
            yield return Check("exit-route-confirmed", new Expect
            {
                Connector = "elevator", RouteFloor = 3, EndPin = "door", RouteLine = true,
                NoButtons = new[] { "I'm on Floor 3" }, NotTitle = LiveDoorHud.FindingWayTitle, State = IndoorArState.Pinned,
            }.And("floor trend chip", "none", Chip));
            yield return WalkLeg();
            yield return Check("at-door", new Expect { RouteFloor = 3, Buttons = new[] { "I'm here" }, State = IndoorArState.Pinned });
        }
    }
}
