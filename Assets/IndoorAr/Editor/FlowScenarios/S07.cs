using System.Collections.Generic;
using UnityEngine;

namespace IndoorAr.Editor.FlowScenarios
{
    public sealed class S07 : FlowScenario
    {
        public override string Id => "S07";
        public override string Spec => "#112 unavailable stairs leave the elevator route intact and show a brief notice";

        public override IEnumerable<FlowStep> Steps()
        {
            const string notice = "No stairs route from here";
            Vector3[] route = null;
            yield return Start(new FlowStart { Door = "VEC119", Near = "VEC202" });
            yield return Walk(4f);
            yield return Do("remember elevator route", d => route = d.Plan.Route);
            yield return Check("elevator-before-switch", new Expect
            {
                Connector = "elevator", RouteFloor = 2, EndPin = "VECelev2", RouteLine = true,
                Buttons = new[] { "Use stairs" },
            });
            yield return Tap("Use stairs");
            yield return Check("unavailable-stairs-notice", new Expect
            {
                Detail = notice, Connector = "elevator", RouteFloor = 2, EndPin = "VECelev2", RouteLine = true,
                Buttons = new[] { "Use stairs" },
            }.And("same route", "True", d => ReferenceEquals(route, d.Plan.Route).ToString()));
            yield return Advance(2.5f);
            yield return Check("notice-still-visible", new Expect { Detail = notice });
            yield return Advance(.6f);
            yield return Check("notice-cleared", new Expect
            {
                Connector = "elevator", RouteFloor = 2, EndPin = "VECelev2", RouteLine = true,
                Buttons = new[] { "Use stairs" },
            }.And("notice visible", "False", d => (d.View.Detail == notice).ToString())
             .And("same route", "True", d => ReferenceEquals(route, d.Plan.Route).ToString()));
        }
    }
}
