using System.Collections.Generic;
using UnityEngine;

namespace IndoorAr.Editor.FlowScenarios
{
    public sealed class S19 : FlowScenario
    {
        public override string Id => "S19";
        public override string Spec => "#130: the first calibrated sign after an elevator exit corrects the map and redraws the route";

        public override IEnumerable<FlowStep> Steps()
        {
            Vector3 exitAnchor = default;
            Vector3[] exitRoute = null;
            yield return Start(new FlowStart { Door = "VEC330", Near = "VECelev1", StepFree = true });
            yield return WalkLeg();
            yield return Ride(3);
            yield return Tap("I'm on Floor 3");
            yield return TurnToRoute();
            yield return Do("remember the exit pose and route", d =>
            {
                exitAnchor = d.Map.position;
                exitRoute = d.Plan.Route;
            });
            yield return Check("exit-pose", new Expect { RouteFloor = 3, State = IndoorArState.Pinned });
            yield return Advance(.1f);
            yield return Do("read a calibrated room sign with a 0.8 m correction", d =>
            {
                var along = (exitRoute[1] - exitRoute[0]).normalized;
                d.ReadArrivalSign("VEC301", d.CameraInMap + along * .8f);
            });
            yield return Check("sign-correction", new Expect { RouteFloor = 3, State = IndoorArState.Pinned }
                .And("map shift in metres", "0.80", d => Vector3.Distance(exitAnchor, d.Map.position).ToString("F2"))
                .And("route redrawn", "True", d => (!ReferenceEquals(exitRoute, d.Plan.Route)).ToString()));
        }
    }

    public sealed partial class FlowDriver
    {
        internal void ReadArrivalSign(string room, Vector3 solvedCamera)
        {
            var heading = Quaternion.Euler(0f, 90f, 0f);
            var sign = new IndoorSignCalibrationEntry
            {
                doorKey = room, widthM = .3f, heightM = .15f, intoWallHeadingDeg = 90f,
                centerInMap = solvedCamera + Vector3.right * 1.2f,
                validated = true, validatedDevice = SystemInfo.deviceModel
            };
            Runner.SetSignCalibration(new IndoorSignCalibration { signs = new[] { sign } });

            const float focal = 1500f;
            var corners = new[] { new Vector2(-1f, 1f), new Vector2(1f, 1f), new Vector2(1f, -1f), new Vector2(-1f, -1f) };
            for (var i = 0; i < corners.Length; i++)
                corners[i] = new Vector2(960f + corners[i].x * focal * sign.widthM / 2.4f,
                    540f - corners[i].y * focal * sign.heightM / 2.4f);

            var sighting = new IndoorSignObservation
            {
                RoomId = room, DeviceModel = SystemInfo.deviceModel, CornersPx = corners,
                Fx = focal, Fy = focal, Cx = 960f, Cy = 540f,
                CameraWorldPosition = Camera.transform.position, CameraWorldRotation = Map.rotation * heading
            };
            var match = IndoorRoomIdentityMatcher.MatchSign(room, Directory);
            var started = Time.realtimeSinceStartup;
            Call("OnSignRead", room, match, started, sighting);
            Call("OnSignRead", room, match, started, sighting);
            Update();
        }
    }
}
