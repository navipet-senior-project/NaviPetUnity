using System.Collections.Generic;

namespace IndoorAr.Editor.FlowScenarios
{
    public sealed class S08 : FlowScenario
    {
        public override string Id => "S08";
        public override string Spec => "#112 step-free forces the elevator and hides connector switching";

        public override IEnumerable<FlowStep> Steps()
        {
            yield return Start(new FlowStart { Door = "VEC330", Near = "VECstairsF1A" });
            yield return Walk(1f);
            yield return Check("ordinary-route-uses-nearer-stairs", new Expect
            {
                Connector = "stairs", RouteFloor = 1, RouteLine = true, Buttons = new[] { "Use elevator" },
            });
            yield return Start(new FlowStart { Door = "VEC330", Near = "VECstairsF1A", StepFree = true });
            yield return Walk(4f);
            yield return Check("step-free-route-forces-elevator", new Expect
            {
                Connector = "elevator", RouteFloor = 1, EndPin = "VECelev1", RouteLine = true,
                Buttons = new[] { "I'm on Floor 3" }, NoButtons = new[] { "Use stairs", "Use elevator" },
            });
        }
    }
}
