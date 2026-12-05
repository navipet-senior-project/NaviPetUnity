using System.Collections.Generic;
using System.Linq;
using IndoorAr;
using NUnit.Framework;
using UnityEngine;

public class IndoorRoutePlanTests
{
    const string MapCode = "MSET_XTBY7AM7ZK77";

    static IndoorArRequest Vec119(bool stepFree = false) => new IndoorArRequest
    {
        schemaVersion = 1, room = "119", doorKey = "VEC119", floor = "1",
        position = new IndoorArVector3 { x = -5.7651f, y = -1.8186f, z = 22.6689f },
        headingDeg = 185.36f, mapCode = MapCode, frame = "multiset-mapset", stepFree = stepFree,
    };

    static IndoorRoutePlan Plan(out IndoorWalkGrid floor1, out (int Floor, float Y)[] heights)
    {
        var grids = IndoorWalkGrid.LoadFloors(Resources.Load<TextAsset>("IndoorWalkGrid").text);
        heights = grids.Select(entry => (entry.Key, entry.Value.FloorY)).ToArray();
        floor1 = grids[1];
        return new IndoorRoutePlan(new IndoorStairsLeg(Resources.Load<TextAsset>("IndoorStairs")?.text),
            grids, heights, "1", () => null);
    }

    static IndoorArSession Pinned(IndoorArRequest request)
    {
        var session = new IndoorArSession(request, MapCode);
        session.OnArSupport(true);
        session.OnAuthenticated();
        session.OnLocalized();
        Assert.AreEqual(IndoorArState.Pinned, session.State);
        return session;
    }

    // A walkable floor-1 cell at least 8 m from the door, at eye height.
    static Vector3 StartAwayFromDoor(IndoorWalkGrid grid, Vector3 door)
    {
        for (var z = 0; z < 400; z++)
        for (var x = 0; x < 400; x++)
        {
            if (!grid.IsWalkable(x, z)) continue;
            var cell = grid.CenterOf(x, z);
            if (Vector3.Distance(new Vector3(cell.x, 0f, cell.z), new Vector3(door.x, 0f, door.z)) < 8f) continue;
            var eye = new Vector3(cell.x, grid.FloorY + 1.5f, cell.z);
            if (grid.TryRoute(eye, door, out _)) return eye;
        }
        Assert.Fail("no routable floor-1 cell");
        return default;
    }

    [Test]
    public void SameFloorWalkIsPlannedOnceAndKeptWhileWalking()
    {
        var plan = Plan(out var grid, out _);
        var request = Vec119();
        var session = Pinned(request);
        var door = new Vector3(request.position.x, request.position.y, request.position.z);
        var start = StartAwayFromDoor(grid, door);

        var route = plan.Update(session, start);

        Assert.IsNotNull(route);
        Assert.AreSame(route, plan.Route);
        Assert.AreEqual(1, plan.StartFloor);
        Assert.AreEqual(1, plan.Floor);
        Assert.IsNull(plan.FloorChange);
        Assert.IsFalse(plan.WrongFloor);
        Assert.AreSame(grid, plan.DestinationGrid);
        Assert.AreSame(route, plan.Update(session, start + new Vector3(.6f, 0f, 0f)), "walking reuses the plan");

        plan.Reset();
        Assert.AreEqual(0, plan.StartFloor);
        Assert.IsNull(plan.Route);
        Assert.AreNotSame(route, plan.Update(session, start), "a reset plans again");
    }

    [Test]
    public void FailedDriftReplanRetriesAfterAnotherTwoSecondHold()
    {
        var plan = Plan(out var grid, out _);
        var request = Vec119();
        var session = Pinned(request);
        var position = request.position;
        var door = new Vector3(position.x, position.y, position.z);
        var drift = StartAwayFromDoor(grid, door);
        Assert.IsNotNull(plan.Update(session, door + Vector3.up * 1.5f));

        Assert.AreSame(plan, plan.ReplanAfterDrift(session, drift, true, 0d));
        request.position = null;
        Assert.AreSame(plan, plan.ReplanAfterDrift(session, drift, true, 2.1d));

        request.position = position;
        Assert.AreSame(plan, plan.ReplanAfterDrift(session, drift, true, 4.1d));
        var replacement = plan.ReplanAfterDrift(session, drift, true, 4.2d);
        Assert.AreNotSame(plan, replacement);
        Assert.That(Vector3.Distance(replacement.Route[0], drift - Vector3.up * 1.5f), Is.LessThan(.5f));
    }

    static IndoorRoutePlan FloorChangePlan(out IndoorWalkGrid departureGrid, out Vector3 start,
        IndoorConnectorPreference preference = IndoorConnectorPreference.Automatic, bool elevatorAvailable = true)
    {
        var directory = System.IO.File.ReadAllText(
            System.IO.Path.Combine(Application.dataPath, "IndoorNavigation/Data/vec_floors12345.json"));
        var grids = IndoorWalkGrid.LoadFloors(Resources.Load<TextAsset>("IndoorWalkGrid").text);
        var heights = grids.Select(entry => (entry.Key, entry.Value.FloorY)).ToArray();
        departureGrid = grids[3];
        var lobby = IndoorRoomIdentityMatcher.FloorConnectors(directory, 3).Single(c => c.Id == "VECelev3");
        Assert.IsTrue(departureGrid.TryApproach(lobby.PositionInMap, out start));
        start += Vector3.up * 1.5f;
        return new IndoorRoutePlan(new IndoorStairsLeg(Resources.Load<TextAsset>("IndoorStairs").text),
            grids, heights, "1", () => elevatorAvailable ? directory : null, preference);
    }

    [TestCase("VECelev3A")]
    [TestCase("VECelev3B")]
    public void EitherCarDoorIsAtTheMergedElevator(string door)
    {
        var plan = FloorChangePlan(out _, out var start);
        plan.Update(Pinned(Vec119(false)), start);
        var directory = System.IO.File.ReadAllText(
            System.IO.Path.Combine(Application.dataPath, "IndoorNavigation/Data/vec_floors12345.json"));
        var car = IndoorRoomIdentityMatcher.FloorConnectors(directory, 3).Single(c => c.Id == door);

        Assert.AreEqual(IndoorRoutePlan.Elevator, plan.FloorChange);
        Assert.IsTrue(plan.AtElevator(car.PositionInMap + Vector3.up * 1.5f));
    }

    [TestCase(IndoorConnectorPreference.Automatic, false, IndoorRoutePlan.Elevator)]
    [TestCase(IndoorConnectorPreference.Stairs, false, IndoorRoutePlan.Stairs)]
    [TestCase(IndoorConnectorPreference.Stairs, true, IndoorRoutePlan.Elevator)]
    public void ConnectorPreferenceOverridesShortestApproachAndRespectsStepFree(
        IndoorConnectorPreference preference, bool stepFree, string expected)
    {
        var plan = FloorChangePlan(out _, out var start, preference);

        plan.Update(Pinned(Vec119(stepFree)), start);

        Assert.AreEqual(expected, plan.FloorChange);
    }

    [TestCase(IndoorConnectorPreference.Automatic, false, IndoorRoutePlan.Elevator)]
    [TestCase(IndoorConnectorPreference.Stairs, false, IndoorRoutePlan.Stairs)]
    [TestCase(IndoorConnectorPreference.Stairs, true, IndoorRoutePlan.Elevator)]
    public void ApproachLengthsAndRouteReachTheHud(IndoorConnectorPreference preference, bool stepFree, string expected)
    {
        var plan = FloorChangePlan(out var grid, out var start, preference);
        var session = Pinned(Vec119(stepFree));

        var route = plan.Update(session, start);
        var frame = new IndoorGuidanceFrame(session, start, Vector3.forward, LiveDoorHud.LocationFoundHoldS, 3)
        {
            Leg = new IndoorGuidanceLeg(plan, grid),
        };
        var view = LiveDoorHud.Compose(frame);

        Assert.AreEqual(expected, plan.FloorChange);
        Assert.IsNotNull(route);
        Assert.AreSame(route, view.RoutePoints);
        Assert.AreEqual(stepFree, view.StepFree);
        Assert.That(plan.ElevatorApproachM, Is.InRange(0f, 1f), "the user starts at the elevator");
        if (stepFree) Assert.IsTrue(float.IsNaN(plan.StairsApproachM));
        else Assert.Greater(plan.StairsApproachM, plan.ElevatorApproachM);
        Assert.AreEqual(plan.ElevatorApproachM, view.ElevatorApproachM);
        Assert.AreEqual(plan.StairsApproachM, view.StairsApproachM);
    }

    [TestCase(IndoorConnectorPreference.Automatic, true, true)]
    [TestCase(IndoorConnectorPreference.Stairs, true, false)]
    [TestCase(IndoorConnectorPreference.Automatic, false, false)]
    public void ApproachLengthsRefreshWhileThePickerCanOfferBothConnectors(
        IndoorConnectorPreference preference, bool elevatorAvailable, bool refreshes)
    {
        var plan = FloorChangePlan(out var grid, out var start, preference, elevatorAvailable);
        var session = Pinned(Vec119());
        Assert.IsNotNull(plan.Update(session, start));
        var initialStairsM = plan.StairsApproachM;
        var initialElevatorM = plan.ElevatorApproachM;

        var directory = System.IO.File.ReadAllText("Assets/IndoorNavigation/Data/vec_floors12345.json");
        var door = IndoorRoomIdentityMatcher.MatchSign("VEC331", directory).Landmark.DoorPositionInMap;
        Assert.IsTrue(grid.TryApproach(door, out var hallway));
        Assert.IsNotNull(plan.Update(session, hallway + Vector3.up * 1.5f));

        if (refreshes)
        {
            Assert.AreNotEqual(initialStairsM, plan.StairsApproachM);
            Assert.AreNotEqual(initialElevatorM, plan.ElevatorApproachM);

            var pickedStairsM = plan.StairsApproachM;
            var pickedElevatorM = plan.ElevatorApproachM;
            Assert.IsNotNull(plan.Update(session, start, tracking: true, connectorPicked: true));
            Assert.AreEqual(pickedStairsM, plan.StairsApproachM);
            Assert.AreEqual(pickedElevatorM, plan.ElevatorApproachM);
        }
        else
        {
            Assert.AreEqual(initialStairsM, plan.StairsApproachM);
            Assert.AreEqual(initialElevatorM, plan.ElevatorApproachM);
        }
    }

    [Test]
    public void MissingElevatorLeavesTheStairsRouteAndNoElevatorLength()
    {
        var plan = FloorChangePlan(out _, out var start, elevatorAvailable: false);

        Assert.IsNotNull(plan.Update(Pinned(Vec119()), start));

        Assert.AreEqual(IndoorRoutePlan.Stairs, plan.FloorChange);
        Assert.Greater(plan.StairsApproachM, 0f);
        Assert.IsTrue(float.IsNaN(plan.ElevatorApproachM));
        plan.Reset();
        Assert.IsTrue(float.IsNaN(plan.StairsApproachM));
        Assert.IsTrue(float.IsNaN(plan.ElevatorApproachM));
    }

    [TestCase(0f)]
    [TestCase(1f)]
    public void StairLandingsAnnounceFloorsAndGuideTowardTheDestination(float destinationDriftM)
    {
        var grids = IndoorWalkGrid.LoadFloors(Resources.Load<TextAsset>("IndoorWalkGrid").text);
        var heights = grids.Select(entry => (entry.Key, entry.Value.FloorY)).ToArray();
        var stairs = new IndoorStairsLeg(Resources.Load<TextAsset>("IndoorStairs").text);
        Assert.IsTrue(stairs.TryGetPoints("A", 1, 2, out var firstFlight));
        Assert.IsTrue(stairs.TryGetPoints("A", 2, 3, out var secondFlight));
        Assert.IsTrue(stairs.TryGetPoints("A", 3, 4, out var overshootFlight));
        var directory = System.IO.File.ReadAllText("Assets/IndoorNavigation/Data/vec_floors12345.json");
        var door = IndoorRoomIdentityMatcher.MatchSign("VEC331", directory).Landmark.DoorPositionInMap;
        var request = Vec119();
        request.room = "331";
        request.doorKey = "VEC331";
        request.floor = "3";
        request.position = new IndoorArVector3 { x = door.x, y = door.y, z = door.z };
        var session = Pinned(request);
        var plan = new IndoorRoutePlan(stairs, grids, heights, request.floor, () => directory,
            IndoorConnectorPreference.Stairs);
        var banner = new IndoorFloorBanner();
        double now = 0;
        session.PressureClock = () => now;
        session.OnSignFloor(1);
        session.OnPressure(1000f, now);

        IndoorHudView Walk(Vector3 feet, float dt = 0f)
        {
            var camera = feet + Vector3.up * 1.6f;
            session.OnTrackedPose(camera.y, heights);
            plan.Update(session, camera);
            var currentFloor = session.State == IndoorArState.Pinned ? session.CurrentFloor(camera.y, heights) : 0;
            var frame = new IndoorGuidanceFrame(session, camera, Vector3.forward, LiveDoorHud.LocationFoundHoldS, currentFloor)
            {
                Leg = new IndoorGuidanceLeg(plan, grids.GetValueOrDefault(plan.Floor)),
            };
            frame.FloorBanner = banner.Update(frame.CurrentFloor, dt);
            return LiveDoorHud.Compose(frame);
        }

        Assert.IsNull(Walk(firstFlight[0]).FloorBannerText);
        Assert.AreEqual("A", plan.StairsRoute.Stairwell);
        now = 1;
        session.OnPressure(999.7f, now);
        var landing2 = firstFlight[^1];
        var belowLanding = Walk(landing2 - Vector3.up * .55f);
        Assert.IsNull(belowLanding.FloorBannerText, "still below the landing");
        Assert.IsNull(Walk(landing2 + Vector3.right * 1.15f).FloorBannerText, "too far across the floor");
        var floor2 = Walk(landing2);
        Assert.AreEqual(IndoorFloorTrend.Up, floor2.FloorTrend);
        Assert.AreEqual("You're on the 2nd floor", floor2.FloorBannerText);
        Assert.AreEqual("Keep going up to the 3rd floor", floor2.FloorTrendText);
        Assert.IsNull(belowLanding.FloorTrendText, "the pressure trend is suppressed before the first landing fix");
        var shuffling = Walk(landing2 + Vector3.right * .1f, 2f);
        Assert.IsNull(shuffling.FloorBannerText, "the banner expires while shuffling");
        Assert.AreEqual("You're on the 2nd floor", shuffling.CurrentFloorText);
        Assert.IsNull(Walk(landing2, .1f).FloorBannerText, "the same landing does not announce again");

        var landing3 = secondFlight[^1];
        var belowDestination = new Vector3(landing3.x, landing2.y, landing3.z);
        var lowerFloor = Walk(belowDestination);
        Assert.AreEqual(2, lowerFloor.CurrentFloor, "sharing the landing's horizontal position does not put the camera on floor 3");
        Assert.AreNotSame(plan.StairsRoute.Exit, lowerFloor.RoutePoints);

        now = 2;
        session.OnPressure(999.2f, now);
        var destination = Walk(landing3 - Vector3.up * destinationDriftM);
        Assert.AreEqual("You're on the 3rd floor", destination.FloorBannerText);
        Assert.IsNull(destination.FloorTrendText);
        Assert.AreSame(plan.StairsRoute.Exit, destination.RoutePoints);
        Assert.IsFalse(destination.RouteBlocked, "the exit route is usable on the arrival frame");
        Assert.IsTrue(plan.StairExitReady, "the landing auto-snaps even with the camera drifted low");
        var exit = plan.StairsRoute.Exit.First(point => Vector2.Distance(
            new Vector2(point.x, point.z), new Vector2(landing3.x, landing3.z)) > 1.1f);
        var hallwayWithDrift = Walk(exit - Vector3.up * destinationDriftM);
        Assert.IsFalse(hallwayWithDrift.RouteBlocked, "the exit route stays usable after walking out of landing reach");
        var overshoot = Walk(overshootFlight[^1]);
        Assert.AreEqual("You're on the 4th floor", overshoot.FloorBannerText);
        Assert.AreEqual("Go back down to the 3rd floor", overshoot.FloorTrendText);
        Assert.IsNull(Walk(secondFlight[^1]).FloorTrendText);
        now = 12;
        session.OnPressure(999.6f, now);
        now = 13;
        session.OnPressure(999.9f, now);
        var descent = Walk(landing2);
        Assert.AreEqual(IndoorFloorTrend.Down, descent.FloorTrend);
        Assert.AreEqual("You're on the 2nd floor", descent.FloorBannerText);
        Assert.AreEqual("Keep going up to the 3rd floor", descent.FloorTrendText);

        var hallway = IndoorRoomIdentityMatcher.MatchSign("VEC215", directory).Landmark.DoorPositionInMap;
        Assert.AreEqual("Keep going up to the 3rd floor", Walk(hallway).FloorTrendText);
        Assert.AreSame(plan, plan.ReplanAfterDrift(session, hallway + Vector3.up * 1.6f, true, now));
        Assert.AreSame(plan, plan.ReplanAfterDrift(session, hallway + Vector3.up * 1.6f, true, now + 3d));

        session.OnTrackingLost();
        Assert.AreEqual(2, Walk(secondFlight[^1]).CurrentFloor, "a lost pose cannot trigger a landing fix");
        Assert.AreEqual(2, session.HintFloor(out var hint));
        Assert.AreEqual(landing2, hint);

        for (now = 14; now <= 24; now++) session.OnPressure(999.9f, now);
        for (; now <= 36; now++) session.OnPressure(1000.36f, now);
        Assert.AreEqual(1, Walk(secondFlight[^1]).CurrentFloor, "settled pressure can detect a change after tracking loss");
    }

    [Test]
    public void NoLegUntilPinned()
    {
        var plan = Plan(out var grid, out _);
        var session = new IndoorArSession(Vec119(), MapCode);
        Assert.IsNull(plan.Update(session, new Vector3(0f, grid.FloorY + 1.5f, 0f)));
        Assert.AreEqual(0, plan.StartFloor);
    }

    [Test]
    public void StepFreeWrongFloorWithoutAnElevatorEndsTheSessionUnverified()
    {
        var plan = Plan(out _, out _);
        var session = new IndoorArSession(Vec119(stepFree: true), MapCode);
        session.OnArSupport(true);
        session.OnAuthenticated();
        session.OnSignConfirmed(new IndoorRoomLandmark("VEC215", "VEC", "floor_2"));
        session.OnLocalized();
        Assert.AreEqual(IndoorArState.Pinned, session.State);

        Assert.IsNull(plan.Update(session, Vector3.zero));

        Assert.AreEqual(IndoorArState.Done, session.State);
        StringAssert.Contains("\"errorCode\":\"STEP_FREE_UNVERIFIED\"", session.ResultJson);
        Assert.IsNull(plan.FloorChange);
        Assert.AreEqual(0, plan.StartFloor);
    }
}
