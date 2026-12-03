using System.Collections.Generic;
using UnityEngine;

namespace IndoorAr.Editor.FlowScenarios
{
    public sealed class S02 : FlowScenario
    {
        public override string Id => "S02";
        public override string Spec => "#109 one off-floor plate after a sign and exit fix keeps the pin and route";

        public override IEnumerable<FlowStep> Steps()
        {
            yield return Start(new FlowStart { Door = "VEC330", Near = "VECelev1", Offset = new Vector3(3f, 0f, 0f), StepFree = true });
            yield return WalkLeg();
            yield return Ride(3);
            yield return Plate("VEC326");
            yield return LocalizeOn(3);
            yield return Walk(2f);
            yield return Advance(IndoorFloorBarometer.SettleWindowS + 1f);
            foreach (var step in OffFloorPlateChecks()) yield return step;
        }

        // Both sources of a fresh floor fix must reject one distinct off-floor plate and accept corroboration.
        internal static IEnumerable<FlowStep> OffFloorPlateChecks()
        {
            Vector3[] exitRoute = null;
            Transform doorPin = null;
            Vector3 pinPosition = default;
            int attempts = 0;
            yield return Do("remember the floor-3 route and door pin", d =>
            {
                exitRoute = d.Plan.Route;
                doorPin = d.View.WorldPin;
                pinPosition = doorPin != null ? doorPin.position : default;
                attempts = d.Localizer.AttemptCount;
            });
            yield return Check("fresh-floor-3-exit", new Expect
            {
                State = IndoorArState.Pinned, RouteFloor = 3, EndPin = "door", RouteLine = true,
                NoButtons = new[] { "I'm on Floor 3" },
            }.And("door pin shown", "True", d => (d.View.WorldPin != null && d.View.LabelAnchor.HasValue).ToString())
             .And("floor trend chip", "absent", d => d.View.FloorTrendText ?? "absent"));
            yield return Plate("VEC201");
            yield return Check("one-off-floor-plate-keeps-exit", new Expect
            {
                State = IndoorArState.Pinned, RouteFloor = 3, EndPin = "door", RouteLine = true,
            }.And("same route", "True", d => ReferenceEquals(exitRoute, d.Plan.Route).ToString())
             .And("same door pin", "True", d => (doorPin != null && doorPin == d.View.WorldPin
                && d.View.LabelAnchor.HasValue && doorPin.position == pinPosition).ToString())
             .And("no new localization attempt", "0", d => (d.Localizer.AttemptCount - attempts).ToString())
             .And("evidence floor", "3", d => d.Session.EvidenceFloor.ToString()));
            yield return Plate("VEC202");
            yield return Check("second-distinct-plate-starts-recovery", new Expect
            {
                State = IndoorArState.Localizing, RouteLine = false,
            }.And("new localization attempts", "1", d => (d.Localizer.AttemptCount - attempts).ToString())
             .And("evidence floor", "2", d => d.Session.EvidenceFloor.ToString()));
            yield return LocalizeOn(2);
            yield return TurnToRoute();
            yield return Check("replanned-from-floor-2", new Expect
            {
                State = IndoorArState.Pinned, Connector = "elevator", RouteFloor = 2, EndPin = "VECelev2",
                Buttons = new[] { "I'm on Floor 3" },
            });
        }
    }
}
