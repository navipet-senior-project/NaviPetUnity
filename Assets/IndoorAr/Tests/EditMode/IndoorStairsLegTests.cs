using System.IO;
using NUnit.Framework;
using UnityEngine;

namespace IndoorAr.Tests
{
    public sealed class IndoorStairsLegTests
    {
        static IndoorStairsLeg Bundled() => new(Resources.Load<TextAsset>("IndoorStairs")?.text);

        [TestCase("A", 1)]
        [TestCase("A", 2)]
        [TestCase("A", 3)]
        [TestCase("A", 4)]
        [TestCase("B", 1)]
        [TestCase("B", 2)]
        [TestCase("B", 3)]
        [TestCase("B", 4)]
        public void BundledSpansHaveTwoSlopedFlightsAndFlatLandings(string stairwell, int floor)
        {
            Assert.That(Bundled().TryGetPoints(stairwell, floor, floor + 1, out var points), Is.True);
            var climbs = 0;
            var flats = 0;
            for (var i = 1; i < points.Length; i++)
            {
                var delta = points[i] - points[i - 1];
                Assert.That(delta.y, Is.GreaterThanOrEqualTo(0));
                Assert.That(new Vector2(delta.x, delta.z).magnitude, Is.GreaterThan(.05f));
                if (delta.y > 1f) climbs++;
                if (delta.y == 0f) flats++;
            }
            Assert.That(climbs, Is.EqualTo(2));
            Assert.That(flats, Is.GreaterThanOrEqualTo(3));
        }

        [TestCase("A")]
        [TestCase("B")]
        public void AllStoreysJoinAndDescentReversesTheSameRoute(string stairwell)
        {
            var stairs = Bundled();
            Assert.That(stairs.TryGetPoints(stairwell, 1, 5, out var ascent), Is.True);
            Assert.That(stairs.TryGetPoints(stairwell, 5, 1, out var descent), Is.True);
            System.Array.Reverse(ascent);
            CollectionAssert.AreEqual(ascent, descent);
        }

        [TestCase("VEC331", "A")]
        [TestCase("VEC301", "B")]
        public void UsesTheNearestConnectedStairwell(string room, string expected)
        {
            var directory = File.ReadAllText("Assets/IndoorNavigation/Data/vec_floors12345.json");
            var grids = IndoorWalkGrid.LoadFloors(Resources.Load<TextAsset>("IndoorWalkGrid").text);
            var start = IndoorRoomIdentityMatcher.MatchSign(room, directory).Landmark.DoorPositionInMap;
            var destination = IndoorRoomIdentityMatcher.MatchSign("VEC523", directory).Landmark.DoorPositionInMap;
            Assert.That(Bundled().TryPlan(3, 5, start, destination, grids[3], grids[5], out var route), Is.True);
            Assert.That(route.Stairwell, Is.EqualTo(expected));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void EyePoseMidFlightKeepsGuidanceOnTheStairRibbon(bool down)
        {
            Assert.That(Bundled().TryGetPoints("A", down ? 5 : 3, down ? 3 : 5, out var points), Is.True);
            var segment = System.Array.FindIndex(points, p => down ? p.y < points[0].y - 1 : p.y > points[0].y + 1);
            var pose = Vector3.Lerp(points[segment - 1], points[segment], .5f) + Vector3.up * 1.6f;
            var progress = IndoorRouteProgress.Stairs(points, pose);
            Assert.That(progress.OnStairs, Is.True);
            Assert.That(progress.WaypointIndex, Is.EqualTo(segment));
        }
    }
}
