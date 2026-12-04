using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace IndoorAr.Editor.FlowScenarios
{
    public sealed class S18 : FlowScenario
    {
        public override string Id => "S18";
        internal override bool CaptureTrimmedRibbon => true;
        public override string Spec => "#128–129: trim during a walk, guide back at 2 m, re-plan after a sustained 4 m drift";

        public override IEnumerable<FlowStep> Steps()
        {
            Vector3[] planned = null;
            double initialDistance = 0;
            Vector3 onRoute = default;
            Vector3 offRoute = default;
            Vector3[] replanned = null;
            yield return Start(new FlowStart { Door = "VEC119", Near = "VECelev1", Offset = new Vector3(3f, 0f, 0f) });
            yield return Do("remember the route", d =>
            {
                planned = d.Plan.Route;
                initialDistance = d.View.DistanceM;
            });
            yield return Check("start", new Expect { RouteFloor = 1, RouteLine = true });

            yield return Walk(3f);
            yield return Check("trimmed", new Expect { RouteLine = true }
                .And("walked part trimmed", "True", d =>
                {
                    var path = FlowDriver.Field<IndoorRoutePath>(d.Runner, "_path");
                    return (d.View.DistanceM < initialDistance - 2f && path.Centerline.Count >= 2
                        && Vector3.Distance(path.Centerline[0], d.View.RouteProgress.Foot) < .02f).ToString();
                }));

            yield return Do("step 2 m sideways", d =>
            {
                var grid = d.Grids[1];
                // The approach to the lobby is narrower than the lobby itself.
                for (var i = 0; i < 16 && d.View.DistanceM > 2.5f; i++, d.Walk(.5f, untilLegEnds: true))
                {
                    onRoute = d.CameraInMap;
                    var progress = d.View.RouteProgress;
                    var forward = (progress.Points[progress.LegEndIndex] - progress.Points[progress.LegEndIndex - 1]).normalized;
                    var sideways = Vector3.Cross(Vector3.up, forward) * 2f;
                    foreach (var pose in new[] { onRoute + sideways, onRoute - sideways })
                    {
                        var drift = IndoorRouteProgress.Hallway(planned, pose, grid);
                        if (!drift.HasDriftConnector || Mathf.Abs(drift.OffRouteDistanceM - 2f) > .01f) continue;
                        d.Camera.transform.position = d.Map.TransformPoint(pose);
                        d.Camera.transform.LookAt(d.Map.TransformPoint(progress.Foot + forward));
                        d.Update();
                        return;
                    }
                }
                throw new InvalidOperationException("No clear 2 m side step along the route.");
            });
            yield return Advance(2.5f);
            yield return Check("drift-connector", new Expect { RouteFloor = 1, RouteLine = true, NotTitle = "You're off the route" }
                .And("connector drawn", "True", d => d.Map.GetComponentsInChildren<MeshRenderer>()
                    .Any(r => r.enabled && r.sharedMaterial?.name == IndoorRoutePath.SideStepMaterialName).ToString())
                .And("guiding on the same plan", "True", d =>
                    (d.View.FollowingRoute && ReferenceEquals(planned, d.Plan.Route)).ToString()));

            yield return Do("step back onto the ribbon", d =>
            {
                d.Camera.transform.position = d.Map.TransformPoint(onRoute);
                d.FaceRoute();
                d.Update();
            });
            yield return Check("back-on-route", new Expect { RouteLine = true }
                .And("connector hidden", "True", d =>
                {
                    var connector = d.Map.GetComponentsInChildren<MeshRenderer>(true)
                        .FirstOrDefault(r => r.sharedMaterial?.name == IndoorRoutePath.SideStepMaterialName);
                    return (connector != null && (!connector.enabled || !connector.gameObject.activeInHierarchy)).ToString();
                }));

            yield return Do("walk 4 m off the route", d =>
            {
                var grid = d.Grids[1];
                for (var radius = 4f; radius <= 6f; radius += .25f)
                for (var angle = 0; angle < 360; angle += 5)
                {
                    var pose = onRoute + Quaternion.Euler(0f, angle, 0f) * Vector3.forward * radius;
                    IndoorArPath.Project(planned, pose, false, float.PositiveInfinity, out var foot, out _);
                    var flatPose = new Vector3(pose.x, foot.y, pose.z);
                    if (Mathf.Abs(Vector3.Distance(flatPose, foot) - 4f) > .05f || !grid.IsWalkableAt(pose)
                        || !grid.TryCentredRoute(pose, d.Door, out _)) continue;
                    offRoute = flatPose;
                    d.Camera.transform.position = d.Map.TransformPoint(pose);
                    d.Camera.transform.LookAt(d.Map.TransformPoint(foot));
                    d.Update();
                    return;
                }
                throw new InvalidOperationException("No walkable 4 m drift near the route.");
            });
            yield return Advance(1.9f);
            yield return Check("drift-1-9s", new Expect { RouteFloor = 1 }
                .And("original plan at 1.9 s", "True", d => ReferenceEquals(planned, d.Plan.Route).ToString()));
            yield return Advance(.2f);
            yield return Do("face the new route", d =>
            {
                replanned = d.Plan.Route;
                d.FaceRoute();
                d.Update();
            });
            yield return Advance(2.1f);
            yield return Check("replanned", new Expect { RouteFloor = 1, RouteLine = true }
                .And("one new plan from the standing pose", "True", d =>
                    (replanned != null && !ReferenceEquals(planned, replanned) && ReferenceEquals(replanned, d.Plan.Route)
                        && Vector3.Distance(replanned[0], offRoute) < .5f).ToString()));
        }
    }
}
