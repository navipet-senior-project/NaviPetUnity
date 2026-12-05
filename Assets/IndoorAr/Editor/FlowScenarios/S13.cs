using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace IndoorAr.Editor.FlowScenarios
{
    /// <summary>After the "I'm on Floor 3" tap, the background exit fix: floor-3 pose refines, wrong-floor pose is ignored, offline waits.</summary>
    public sealed class S13 : FlowScenario
    {
        public override string Id => "S13";
        public override string Spec => "#113 background re-localization after tap: floor-3 pose refines anchor, wrong-floor pose logged + ignored, offline waits then refines";

        const string Ignored = "[IndoorAr] elevator exit refinement ignored target=3 pose=2";
        Vector3 _anchor;

        static FlowStart Trip() => new() { Door = "VEC330", Near = "VECelev1", Offset = new Vector3(3f, 0f, 0f), StepFree = true };
        static string Refining(FlowDriver d) =>
            FlowDriver.Field<IndoorFloorRefinement>(d.Runner, "_floorRefinement").Active.ToString();
        FlowStep NoteAnchor() => Do("note anchor", d => _anchor = d.Map.position);
        string AnchorMoved(FlowDriver d) => ((d.Map.position - _anchor).magnitude > .1f).ToString();

        IEnumerable<FlowStep> RideUp()
        {
            yield return Start(Trip());
            yield return Walk(1f);
            yield return WalkLeg();
            yield return Ride(3);
        }

        public override IEnumerable<FlowStep> Steps()
        {
            // A: a floor-3 pose refines the lobby-pin anchor; the route stays up.
            foreach (var step in RideUp()) yield return step;
            yield return Tap("I'm on Floor 3");
            yield return NoteAnchor();
            yield return Check("tap-refining", new Expect
            {
                RouteFloor = 3, RouteStart = "VECelev3", EndPin = "door", State = IndoorArState.Pinned,
            }.And("exit fixes requested", "1", d => d.Localizer.ElevatorExitCalls.ToString()).And("refining", "True", Refining));
            yield return LocalizeOn(3);
            yield return Check("floor3-pose-refines", new Expect
            {
                RouteFloor = 3, EndPin = "door", RouteLine = true, NotTitle = LiveDoorHud.FindingWayTitle, State = IndoorArState.Pinned,
            }.And("refining", "False", Refining).And("anchor moved", "True", AnchorMoved)
             .And("ignored log", "absent", d => d.Logs.Any(l => l.Contains("refinement ignored")) ? "present" : "absent"));

            // B: a floor-2 pose is logged and ignored; anchor and route stay.
            foreach (var step in RideUp()) yield return step;
            yield return Tap("I'm on Floor 3");
            yield return NoteAnchor();
            yield return LocalizeOn(2);
            yield return Check("wrong-floor-pose-ignored", new Expect
            {
                RouteFloor = 3, RouteStart = "VECelev3", EndPin = "door", NotTitle = LiveDoorHud.FindingWayTitle,
                State = IndoorArState.Pinned, Log = Ignored,
            }.And("anchor moved", "False", AnchorMoved));

            // C: offline at the tap: route shows, the fix waits; reconnect starts it and a floor-3 pose refines.
            foreach (var step in RideUp()) yield return step;
            yield return Offline();
            yield return Tap("I'm on Floor 3");
            yield return Advance(3f);
            yield return Check("offline-route-fix-waits", new Expect
            {
                RouteFloor = 3, RouteStart = "VECelev3", EndPin = "door", NotTitle = LiveDoorHud.FindingWayTitle, State = IndoorArState.Pinned,
            }.And("exit fixes requested", "0", d => d.Localizer.ElevatorExitCalls.ToString()).And("refining", "True", Refining));
            yield return Online();
            yield return NoteAnchor();
            yield return Check("reconnect-requests-fix", new Expect { RouteFloor = 3, State = IndoorArState.Pinned }
                .And("exit fixes requested", "1", d => d.Localizer.ElevatorExitCalls.ToString()));
            yield return LocalizeOn(3);
            yield return Check("reconnect-refines", new Expect
            {
                RouteFloor = 3, EndPin = "door", RouteLine = true, State = IndoorArState.Pinned,
            }.And("refining", "False", Refining).And("anchor moved", "True", AnchorMoved));
        }
    }
}
