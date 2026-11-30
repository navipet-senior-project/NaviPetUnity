using System.IO;
using IndoorAr;
using NUnit.Framework;
using UnityEngine;

public sealed class IndoorElevatorLegTests
{
    [TestCase(3, 5, "VEC523")]
    [TestCase(5, 3, "VEC331")]
    public void GuidesToTheDoorAndShowsTheCachedHallwayOnlyAfterAHintedFix(int from, int to, string destination)
    {
        var directory = File.ReadAllText(Path.Combine(Application.dataPath, "IndoorNavigation/Data/vec_floors12345.json"));
        var grids = IndoorWalkGrid.LoadFloors(Resources.Load<TextAsset>("IndoorWalkGrid").text);
        var entryMarker = Door(from);
        var exitMarker = Door(to);
        var target = IndoorRoomIdentityMatcher.MatchSign(destination, directory).Landmark.DoorPositionInMap;
        Assert.IsTrue(grids[from].TryApproach(entryMarker, out var entry));
        Assert.IsTrue(grids[to].TryApproach(exitMarker, out var exit));
        Assert.AreNotEqual(entryMarker, entry, "the elevator marker lies inside the shaft");

        Assert.IsTrue(IndoorElevatorLeg.TryPlan(directory, from, to, entry, target, grids[from], grids[to], out var leg));
        Assert.AreEqual(entryMarker, leg.EntryMarker);
        Assert.AreEqual(exitMarker, leg.ExitMarker);
        Assert.AreEqual(entry, leg.PathForFloor(from)[^1]);
        Assert.That(leg.PathForFloor(from), Has.All.Matches<Vector3>(grids[from].IsWalkableAt));
        Assert.IsNull(leg.PathForFloor(4));
        Assert.IsFalse(leg.ConfirmExit(0, to));
        Assert.IsFalse(leg.ConfirmExit(to, from));
        Assert.IsNull(leg.PathForFloor(to));

        Assert.IsTrue(leg.ConfirmExit(to, to));
        var onward = leg.PathForFloor(to);
        Assert.AreEqual(exit, onward[0]);
        Assert.That(onward, Has.All.Matches<Vector3>(grids[to].IsWalkableAt));
        Assert.IsNull(leg.PathForFloor(from));
        Assert.IsFalse(leg.ConfirmExit(to, to));
        Assert.AreSame(onward, leg.PathForFloor(to));

        Vector3 Door(int floor) => IndoorRoomIdentityMatcher.FloorConnectors(directory, floor)
            .Find(c => c.Id == $"VECelev{floor}B").PositionInMap;
    }
}
