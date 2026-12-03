using System.Linq;
using IndoorAr;
using NUnit.Framework;
using UnityEngine;
using PetConnectorPreference = IndoorAr.PetGuidance.IndoorConnectorPreference;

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

    [TearDown]
    public void ClearPetConnectorChoice() => PetConnectorPreference.Clear();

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

    [TestCase(null, false, IndoorRoutePlan.Elevator)]
    [TestCase(IndoorRoutePlan.Stairs, false, IndoorRoutePlan.Stairs)]
    [TestCase(IndoorRoutePlan.Stairs, true, IndoorRoutePlan.Elevator)]
    public void PetChoiceAndApproachLengthsReachTheHud(string choice, bool stepFree, string expected)
    {
        var plan = FloorChangePlan(out var grid, out var start);
        var session = Pinned(Vec119(stepFree));
        PetConnectorPreference.Set(choice);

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

    [Test]
    public void ChangingPetChoiceReplansImmediatelyOnTheStartFloor()
    {
        var plan = FloorChangePlan(out _, out var start);
        var session = Pinned(Vec119());
        var elevatorRoute = plan.Update(session, start);
        Assert.AreEqual(IndoorRoutePlan.Elevator, plan.FloorChange);

        PetConnectorPreference.Set(IndoorRoutePlan.Stairs);
        var stairsRoute = plan.Update(session, start);

        Assert.AreEqual(3, plan.StartFloor);
        Assert.AreEqual(IndoorRoutePlan.Stairs, plan.FloorChange);
        Assert.IsNull(plan.ElevatorLeg);
        Assert.IsNotNull(stairsRoute);
        Assert.AreNotSame(elevatorRoute, stairsRoute);

        PetConnectorPreference.Clear();
        plan.Update(session, start);
        Assert.AreEqual(IndoorRoutePlan.Elevator, plan.FloorChange);
        Assert.IsNull(plan.StairsRoute.Points);
    }

    [Test]
    public void ChangingPetChoiceOnAnotherFloorPreservesTheElevatorLeg()
    {
        var plan = FloorChangePlan(out _, out var start);
        var session = Pinned(Vec119());
        plan.Update(session, start);
        var elevator = plan.ElevatorLeg;
        Assert.IsNotNull(elevator);

        PetConnectorPreference.Set(IndoorRoutePlan.Stairs);
        start.y = plan.DestinationGrid.FloorY + 1.5f;
        plan.Update(session, start);

        Assert.AreEqual(1, plan.Floor);
        Assert.AreEqual(3, plan.StartFloor);
        Assert.AreSame(elevator, plan.ElevatorLeg);
    }

    [Test]
    public void MissingElevatorLeavesTheStairsRouteAndNoElevatorLength()
    {
        var plan = FloorChangePlan(out _, out var start, elevatorAvailable: false);
        PetConnectorPreference.Set(IndoorRoutePlan.Elevator);

        Assert.IsNotNull(plan.Update(Pinned(Vec119()), start));

        Assert.AreEqual(IndoorRoutePlan.Stairs, plan.FloorChange);
        Assert.Greater(plan.StairsApproachM, 0f);
        Assert.IsTrue(float.IsNaN(plan.ElevatorApproachM));
        plan.Reset();
        Assert.IsTrue(float.IsNaN(plan.StairsApproachM));
        Assert.IsTrue(float.IsNaN(plan.ElevatorApproachM));
    }

    [Test]
    public void ANewRoutePlanClearsThePreviousPetChoice()
    {
        PetConnectorPreference.Set(IndoorRoutePlan.Stairs);
        var plan = FloorChangePlan(out _, out var start);

        plan.Update(Pinned(Vec119()), start);

        Assert.IsNull(PetConnectorPreference.Choice);
        Assert.AreEqual(IndoorRoutePlan.Elevator, plan.FloorChange);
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
