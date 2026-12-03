using System;
using System.Collections.Generic;
using UnityEngine;

namespace IndoorAr.Editor.FlowScenarios
{
    public sealed class S01 : FlowScenario
    {
        public override string Id => "S01";
        public override string Spec => "#108 destination sign arrival while the elevator exit is pending";

        public override IEnumerable<FlowStep> Steps()
        {
            foreach (var poseFloor in new[] { 2, 3 })
            {
                yield return Start(new FlowStart { Door = "VEC330", Near = "VECelev1", Offset = new Vector3(3f, 0f, 0f), StepFree = true });
                yield return WalkLeg();
                yield return Ride(3);
                // Reproduce the tracked pose beside the destination, including the one-storey VPS error.
                yield return Do($"tracked pose on floor {poseFloor} by the door", d =>
                {
                    var grid = d.Grids[poseFloor];
                    var doorOnPoseFloor = new Vector3(d.Door.x, grid.FloorY, d.Door.z);
                    if (!grid.TryApproach(doorOnPoseFloor + Vector3.forward * 1.8f, out var foot))
                        throw new InvalidOperationException($"no walkable point by the door on floor {poseFloor}");
                    var eye = Vector3.up * IndoorRouteProgress.EyeHeightM;
                    d.Camera.transform.position = d.Map.TransformPoint(foot + eye);
                    d.Camera.transform.LookAt(d.Map.TransformPoint(doorOnPoseFloor + eye));
                    d.Update();
                });
                yield return Check($"pose-{poseFloor}-exit-pending", new Expect
                {
                    Connector = "elevator", Title = "Go up to Floor 3", Detail = "Take the elevator",
                    Buttons = new[] { "I'm on Floor 3" },
                }.And("awaiting exit", "True", d => (d.Plan.ElevatorLeg?.AwaitingExit == true).ToString())
                 .And("tracked floor", poseFloor.ToString(), d => d.PoseFloor.ToString()));
                yield return Plate("VEC330");
                yield return Check($"pose-{poseFloor}-arrival-card", new Expect
                {
                    State = IndoorArState.Arrived, Title = "You've arrived", Detail = "Found the VEC 330 sign · Floor 3",
                    Buttons = new[] { "Done" }, NoButtons = new[] { "I'm on Floor 3" }, RouteLine = false,
                });
                yield return Tap("Done");
                yield return Check($"pose-{poseFloor}-arrived", new Expect { State = IndoorArState.Done, Result = "\"status\":\"arrived\"" });
            }
        }
    }
}
