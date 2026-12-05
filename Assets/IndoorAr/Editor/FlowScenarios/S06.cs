using System.Collections.Generic;
using UnityEngine;

namespace IndoorAr.Editor.FlowScenarios
{
    public sealed class S06 : FlowScenario
    {
        public override string Id => "S06";
        public override string Spec => "#112 switch elevator to stairs and back on a floor 1 to 3 route";

        public override IEnumerable<FlowStep> Steps()
        {
            yield return Start(new FlowStart { Door = "VEC330", Near = "VECelev1", Offset = new Vector3(3f, 0f, 0f) });
            yield return Walk(1f);
            yield return Check("elevator-offers-stairs", new Expect
            {
                Connector = "elevator", RouteFloor = 1, EndPin = "VECelev1", RouteLine = true,
                Buttons = new[] { "Use stairs" }, NoButtons = new[] { "Use elevator" },
            });
            yield return Tap("Use stairs");
            yield return TurnToRoute();
            yield return Check("stairs-offer-elevator", new Expect
            {
                Connector = "stairs", RouteFloor = 1, RouteLine = true,
                Buttons = new[] { "Use elevator" }, NoButtons = new[] { "Use stairs", "I'm on Floor 3" },
            }.And("ends at a floor 1 stairwell", "True", d => d.NamePoint(d.Plan.ConnectorPosition, d.Plan.Route != null)
                .StartsWith("VECstairsF1", System.StringComparison.Ordinal).ToString()));
            yield return Walk(1f);
            yield return Tap("Use elevator");
            yield return TurnToRoute();
            yield return Check("elevator-restored", new Expect
            {
                Connector = "elevator", RouteFloor = 1, EndPin = "VECelev1", RouteLine = true,
                Buttons = new[] { "Use stairs", "I'm on Floor 3" }, NoButtons = new[] { "Use elevator" },
            }.And("destination", "VEC330", d => d.Session.Request.doorKey));
        }
    }
}
