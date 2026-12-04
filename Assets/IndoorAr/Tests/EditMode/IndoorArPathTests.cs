using System.IO;
using System.Linq;
using IndoorAr;
using NUnit.Framework;
using UnityEngine;

public class IndoorArPathTests
{
    static readonly string Scan = Resources.Load<TextAsset>("IndoorWalkGrid").text;
    static readonly string Directory = File.ReadAllText("Assets/IndoorNavigation/Data/vec_floors12345.json");

    [Test]
    public void FourMetresOfDriftRequestsOneReplanStrictlyAfterTwoSeconds()
    {
        var tracker = new IndoorArPath.OffRouteTracker();
        var route = new[] { Vector3.zero, Vector3.forward * 10f };
        var drift = new Vector3(4f, 1.6f, 5f);
        Assert.IsFalse(tracker.NeedsReplan(route, drift, 0f));
        Assert.IsFalse(tracker.NeedsReplan(route, drift, 1.9f));
        Assert.IsFalse(tracker.NeedsReplan(route, drift, 2f));
        Assert.IsTrue(tracker.NeedsReplan(route, drift, 2.1f));
        Assert.IsFalse(tracker.NeedsReplan(route, drift, 4.2f));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void BriefDriftStartsOverAfterReturningWithinThreeMetresOrLosingTheRoute(bool loseRoute)
    {
        var tracker = new IndoorArPath.OffRouteTracker();
        var route = new[] { Vector3.zero, Vector3.forward * 10f };
        var drift = new Vector3(4f, 1.6f, 5f);
        Assert.IsFalse(tracker.NeedsReplan(route, drift, 0f));
        Assert.IsFalse(tracker.NeedsReplan(loseRoute ? null : route, new Vector3(2.9f, 1.6f, 5f), 1.9f));
        Assert.IsFalse(tracker.NeedsReplan(route, drift, 2f));
        Assert.IsFalse(tracker.NeedsReplan(route, drift, 3.9f));
        Assert.IsTrue(tracker.NeedsReplan(route, drift, 4.1f));
    }

    [TestCase("hallway", 1)]
    [TestCase("stairs", 1)]
    [TestCase("stairs", 3)]
    [TestCase("elevator", 1)]
    [TestCase("elevator", 3)]
    public void VecRoutesUseTheWalkableMiddle(string connector, int floor)
    {
        var grids = IndoorWalkGrid.LoadFloors(Scan);
        var grid = grids[floor];
        var destination = Door(connector == "hallway" ? "VEC119" : "VEC330");
        var lobby = Marker("VECelev1") + Vector3.right * 3f;
        Vector3[] route;
        if (connector == "stairs")
        {
            var stairs = new IndoorStairsLeg(Resources.Load<TextAsset>("IndoorStairs").text);
            Assert.IsTrue(stairs.TryPlan(1, 3, lobby, destination, grids[1], grids[3], out var plan));
            route = floor == 1 ? plan.Approach : plan.Exit;
        }
        else if (connector == "elevator")
        {
            Assert.IsTrue(IndoorElevatorLeg.TryPlan(Directory, 1, 3, Marker("VECstairsF1A"),
                destination, grids[1], grids[3], out var plan));
            if (floor == 3) plan.ConfirmExit();
            route = plan.PathForFloor(floor);
        }
        else
        {
            const string mapCode = "MSET_XTBY7AM7ZK77";
            var session = new IndoorArSession(new IndoorArRequest
            {
                schemaVersion = 1, room = "119", doorKey = "VEC119", floor = "1",
                position = new IndoorArVector3 { x = destination.x, y = destination.y, z = destination.z },
                mapCode = mapCode, frame = "multiset-mapset",
            }, mapCode);
            session.OnArSupport(true);
            session.OnAuthenticated();
            session.OnLocalized();
            var plan = new IndoorRoutePlan(null, grids, new[] { (1, grid.FloorY) }, "1", () => Directory);
            route = plan.Update(session, lobby + Vector3.up * 1.6f);
        }

        Assert.That(route, Has.Length.GreaterThan(1));
        var longRuns = 0;
        var gridRight = (grid.CenterOf(1, 0) - grid.CenterOf(0, 0)).normalized;
        for (var i = 1; i < route.Length; i++)
        {
            var start = route[i - 1];
            var end = route[i];
            var samples = Mathf.Max(1, Mathf.CeilToInt(Vector3.Distance(start, end) / .05f));
            for (var j = 0; j <= samples; j++)
            {
                var point = Vector3.Lerp(start, end, j / (float)samples);
                Assert.IsTrue(grid.IsWalkableAt(point), $"Segment {i} leaves the floor at {point}");
            }

            if (Vector3.Distance(start, end) < 3f) continue;
            var delta = end - start;
            var acrossColumns = Mathf.Abs(Vector3.Dot(delta, gridRight)) < 1e-3f;
            Assert.IsTrue(acrossColumns || Vector3.Cross(delta, gridRight).magnitude < 1e-3f,
                $"Segment {i} follows a grid axis");
            var crossSections = Enumerable.Range(1, 9).Select(j =>
            {
                var point = Vector3.Lerp(start, end, j / 10f);
                var column = grid.ColumnOf(point);
                var row = grid.RowOf(point);
                var lane = acrossColumns ? column : row;
                bool Walkable(int offset) => acrossColumns
                    ? grid.IsWalkable(column + offset, row)
                    : grid.IsWalkable(column, row + offset);
                var low = 0;
                var high = 0;
                while (Walkable(low - 1)) low--;
                while (Walkable(high + 1)) high++;
                return lane + (low + high) / 2f;
            }).OrderBy(lane => lane).ToArray();
            var actual = acrossColumns ? grid.ColumnOf(start) : grid.RowOf(start);
            Assert.That(actual, Is.EqualTo(crossSections[4]).Within(1f), $"Segment {i}: {start} to {end}");
            longRuns++;
        }

        Assert.That(longRuns, Is.GreaterThan(0));
    }

    static Vector3 Door(string id) => IndoorRoomIdentityMatcher.MatchSign(id, Directory).Landmark.DoorPositionInMap;

    static Vector3 Marker(string id) => IndoorRoomIdentityMatcher.FloorConnectors(Directory, 1)
        .Find(c => c.Id == id).PositionInMap;
}
