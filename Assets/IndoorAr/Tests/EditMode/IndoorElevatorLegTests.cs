using System.IO;
using IndoorAr;
using NUnit.Framework;
using UnityEngine;

public sealed class IndoorElevatorLegTests
{
    [TestCase(1, "VEC119", 3, "VEC330")]
    [TestCase(3, "VEC330", 1, "VEC119")]
    [TestCase(3, "VEC331", 5, "VEC523")]
    [TestCase(5, "VEC523", 3, "VEC331")]
    public void GuidesToTheLobbyAndShowsTheCachedHallwayOnlyAfterAHintedFix(
        int from, string origin, int to, string destination)
    {
        var directory = File.ReadAllText(Path.Combine(Application.dataPath, "IndoorNavigation/Data/vec_floors12345.json"));
        var grids = IndoorWalkGrid.LoadFloors(Resources.Load<TextAsset>("IndoorWalkGrid").text);
        var entryMarker = Lobby(from);
        var exitMarker = Lobby(to);
        var start = Room(origin);
        var target = Room(destination);
        Assert.IsTrue(grids[from].TryApproach(entryMarker, out var entry));
        Assert.IsTrue(grids[to].TryApproach(exitMarker, out var exit));

        Assert.IsTrue(IndoorElevatorLeg.TryPlan(directory, from, to, start, target, grids[from], grids[to], out var leg));
        Assert.AreEqual(entryMarker, leg.EntryMarker);
        Assert.AreEqual(exitMarker, leg.ExitMarker);
        Assert.That(Vector3.Distance(entry, leg.PathForFloor(from)[^1]), Is.LessThan(0.5f));
        Assert.That(leg.PathForFloor(from), Has.All.Matches<Vector3>(grids[from].IsWalkableAt));
        Assert.IsNull(leg.PathForFloor(4));
        Assert.IsFalse(leg.ConfirmExit(0, to));
        Assert.IsFalse(leg.ConfirmExit(to, from));
        Assert.IsNull(leg.PathForFloor(to));

        Assert.IsTrue(leg.ConfirmExit(to, to));
        var onward = leg.PathForFloor(to);
        Assert.That(Vector3.Distance(exit, onward[0]), Is.LessThan(0.5f));
        Assert.That(onward, Has.All.Matches<Vector3>(grids[to].IsWalkableAt));
        Assert.IsNull(leg.PathForFloor(from));
        Assert.IsFalse(leg.ConfirmExit(to, to));
        Assert.AreSame(onward, leg.PathForFloor(to));

        Vector3 Lobby(int floor) => IndoorRoomIdentityMatcher.FloorConnectors(directory, floor)
            .Find(c => c.Id == $"VECelev{floor}").PositionInMap;
        Vector3 Room(string id) => IndoorRoomIdentityMatcher.MatchSign(id, directory).Landmark.DoorPositionInMap;
    }
}
