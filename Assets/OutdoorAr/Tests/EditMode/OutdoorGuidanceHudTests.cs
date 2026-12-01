using IndoorAr;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.XR.ARSubsystems;

namespace OutdoorAr.Tests
{
    public class OutdoorGuidanceHudTests
    {
        static IndoorArRequest Request(string name = "Veterans Memorial", bool route = false)
        {
            var request = new IndoorArRequest
            {
                destination = new IndoorArDestination { name = name, latitude = 1, longitude = 1 }
            };
            if (route) request.route = new IndoorArRoute { waypoints = new[] { new IndoorArWaypoint(), new IndoorArWaypoint() } };
            return request;
        }

        static IndoorHudView Compose(IndoorArRequest request, OutdoorArState state = OutdoorArState.Ready,
            bool pose = true, bool arrived = false, float readyFor = 5f, double distance = 80, double turn = 30) =>
            OutdoorGuidanceHud.Compose(request, state, pose, arrived, distance, 120, turn, false, readyFor, null);

        [TestCase(" VEC ")]
        [TestCase("VEC217")]
        [TestCase("VEC 217")]
        public void VecPinTargetsBuildingCenterAndKeepsTheRequestName(string name)
        {
            var request = Request(name);
            var target = OutdoorGuidanceHud.PinTarget(request.destination);
            Assert.AreEqual(33.78282420612733, target.Latitude, 1e-9);
            Assert.AreEqual(-118.11040173365433, target.Longitude, 1e-9);
            var view = OutdoorGuidanceHud.Compose(request, OutdoorArState.Ready, true, false, 50, 60, 0,
                false, 5f, Vector3.forward, pinBuilding: target.Building, pinDistanceM: 10);
            Assert.AreEqual(name.Trim(), view.Destination);
            Assert.AreEqual("VEC building center · 33 ft", view.PinLabel);
            Assert.AreEqual(OutdoorGuidanceHud.PinHeight(10), view.PinScreenHeight);
            Assert.AreEqual(50, view.DistanceM);
        }

        [TestCase("VEC - North Entrance")]
        [TestCase("VEC217 West")]
        [TestCase("VEC · Room 217")]
        [TestCase("VEC · Room 217 West")]
        [TestCase("VEC-WEST")]
        public void OtherDestinationsKeepTheirSuppliedCoordinates(string name)
        {
            var destination = Request(name).destination;
            var target = OutdoorGuidanceHud.PinTarget(destination);
            Assert.IsNull(target.Building);
            Assert.AreEqual(destination.latitude, target.Latitude);
            Assert.AreEqual(destination.longitude, target.Longitude);
        }

        [Test]
        public void PinUsesAtLeastOneFifthOfScreenHeightAndGrowsNearTheBuilding()
        {
            Assert.AreEqual(.2f, OutdoorGuidanceHud.PinHeight(200));
            Assert.AreEqual(.2f, OutdoorGuidanceHud.PinHeight(30));
            Assert.Greater(OutdoorGuidanceHud.PinHeight(10), .2f);
        }

        [TestCase(OutdoorArState.Approximate, " · approx. 33 ft")]
        [TestCase(OutdoorArState.Ready, " · 33 ft")]
        public void BuildingDistanceUsesThePoseOnceThePinIsAnchored(OutdoorArState state, string suffix)
        {
            Vector3? anchor = Vector3.forward;
            var view = OutdoorGuidanceHud.Compose(Request("VEC", route: true), state, true,
                false, 80, 120, 30, false, 2f, anchor, pinBuilding: "VEC", pinDistanceM: 10);
            Assert.AreEqual(IndoorHudState.Straight, view.State);
            Assert.AreEqual(anchor, view.LabelAnchor);
            Assert.AreEqual("VEC building center" + suffix, view.PinLabel);
            Assert.AreEqual(OutdoorGuidanceHud.PinHeight(10), view.PinScreenHeight);
            Assert.AreEqual(120, view.DistanceM);
        }

        [TestCase(OutdoorArState.Approximate)]
        [TestCase(OutdoorArState.Ready)]
        public void NoPinLabelUntilTheAnchorResolves(OutdoorArState state)
        {
            var view = OutdoorGuidanceHud.Compose(Request("VEC", route: true), state, true,
                false, 80, 120, 30, false, 2f, null, pinBuilding: "VEC", pinDistanceM: 10);
            Assert.IsNull(view.LabelAnchor);
            Assert.IsNull(view.PinLabel);
        }

        [TestCase(OutdoorArState.VpsCheckRequired)]
        [TestCase(OutdoorArState.VpsCheckFailed)]
        [TestCase(OutdoorArState.TrackingUncertain)]
        public void ATrackingPinRemainsVisibleWhileGuidanceIsUnavailable(OutdoorArState state)
        {
            var view = OutdoorGuidanceHud.Compose(Request("VEC", route: true), state, false, false, double.NaN,
                120, 0, false, 0f, Vector3.forward, pinBuilding: "VEC", pinDistanceM: 40);
            Assert.IsTrue(OutdoorGeospatialGate.CanKeepGuidanceAnchor(state, TrackingState.Tracking));
            Assert.IsFalse(OutdoorGeospatialGate.CanKeepGuidanceAnchor(state, TrackingState.None));
            Assert.IsFalse(OutdoorGeospatialGate.CanGuide(state));
            Assert.IsFalse(OutdoorGeospatialGate.CanPlaceGuidanceAnchor(state));
            Assert.AreEqual(Vector3.forward, view.LabelAnchor);
            Assert.AreEqual("VEC building center", view.PinLabel);
            Assert.IsTrue(double.IsNaN(view.DistanceM));
        }

        [Test]
        public void NoPoseYetIsScanning()
        {
            var view = Compose(Request(), OutdoorArState.TrackingUncertain, pose: false);
            Assert.AreEqual(IndoorHudState.Scanning, view.State);
            Assert.IsTrue(view.Outdoor);
        }

        [Test]
        public void FailedCoverageCheckIsNotFoundSoRetryShows()
        {
            Assert.AreEqual(IndoorHudState.NotFound, Compose(Request(), OutdoorArState.VpsCheckFailed, pose: false).State);
        }

        [Test]
        public void NoCoverageAndMissingPermissionsGetTheirOwnWords()
        {
            Assert.AreEqual("No outdoor AR coverage here", Compose(Request(), OutdoorArState.VpsUnavailable, pose: false).Title);
            Assert.AreEqual("Allow camera and location", Compose(Request(), OutdoorArState.CameraPermissionRequired, pose: false).Title);
        }

        [Test]
        public void FirstFixShowsLocationFoundThenGuides()
        {
            Assert.AreEqual(IndoorHudState.Localized, Compose(Request(), readyFor: 0.2f).State);
            Assert.AreEqual(IndoorHudState.Straight, Compose(Request(), readyFor: LiveDoorHud.LocationFoundHoldS + .1f).State);
        }

        [Test]
        public void ApproximateAccuracyIsLabelledBesideTheDistance()
        {
            var settled = LiveDoorHud.LocationFoundHoldS + .1f;
            var view = Compose(Request(), OutdoorArState.Approximate, readyFor: settled, distance: 80);
            Assert.AreEqual(IndoorHudState.Straight, view.State);
            Assert.AreEqual(IndoorHudText.DistanceLabel(80) + " · " + OutdoorGuidanceHud.ApproximateNote, view.Detail);
            Assert.AreEqual("262 ft · Direction only, not a route", Compose(Request(), OutdoorArState.Ready, readyFor: settled).Detail);
            Assert.AreEqual("Direction to Veterans Memorial is ready", Compose(Request(), OutdoorArState.Approximate, readyFor: 0.2f).Detail);
        }

        [Test]
        public void OffRouteTextOutranksTheApproximateLabel()
        {
            var view = OutdoorGuidanceHud.Compose(Request(route: true), OutdoorArState.Approximate, true, false,
                80, 120, 30, true, LiveDoorHud.LocationFoundHoldS + .1f, null);
            Assert.AreEqual("394 ft · Walk back to the route", view.Detail);
        }

        [Test]
        public void ArrivalWins()
        {
            Assert.AreEqual(IndoorHudState.Arrived, Compose(Request(), arrived: true, readyFor: 0f).State);
        }

        [Test]
        public void RejectedArrivalExplainsPreciseAccuracyRequirement()
        {
            var view = OutdoorGuidanceHud.Compose(Request(), OutdoorArState.Approximate, true, false,
                80, 120, 30, false, LiveDoorHud.LocationFoundHoldS + .1f, null,
                "Precise location needed to confirm arrival.");
            Assert.AreEqual("Precise location needed to confirm arrival.", view.Detail);
        }

        [Test]
        public void ArrowFollowsTheTurnAndDistanceIsTheRouteWhenThereIsOne()
        {
            var direct = Compose(Request());
            Assert.AreEqual(30f, direct.ArrowYaw);
            Assert.IsFalse(direct.FollowingRoute);
            Assert.AreEqual(80, direct.DistanceM);
            var route = Compose(Request(route: true));
            Assert.IsTrue(route.FollowingRoute);
            Assert.AreEqual(120, route.DistanceM);
        }

        [Test]
        public void LongOrMissingNamesAreTamed()
        {
            Assert.AreEqual("Your destination", Compose(Request(name: "  ")).Destination);
            var name = Compose(Request(name: new string('x', 60))).Destination;
            Assert.AreEqual(OutdoorGuidanceHud.MaxNameLength, name.Length);
            Assert.IsTrue(name.EndsWith("…"));
        }
    }
}
