using IndoorAr;
using NUnit.Framework;
using System.IO;
using UnityEngine;

public class IndoorRoomIdentityMatcherTests
{
    static readonly string VecDirectory = File.ReadAllText(
        Path.Combine(Application.dataPath, "IndoorNavigation/Data/vec_floors12345.json"));

    [TestCase(" VEC 119 ")]
    [TestCase("Room 119")]
    [TestCase("119")]
    public void MatchesNormalizedVecRoomOnExplicitFloor(string text)
    {
        var result = IndoorRoomIdentityMatcher.Match(text, "VEC", "floor_1", VecDirectory);

        Assert.AreEqual(IndoorRoomMatchStatus.Matched, result.Status);
        Assert.AreEqual("VEC119", result.Landmark.Id);
    }

    [Test]
    public void RequiresBuildingAndFloor()
    {
        Assert.AreEqual(IndoorRoomMatchStatus.MissingBuilding,
            IndoorRoomIdentityMatcher.Match("119", " ", "floor_1", VecDirectory).Status);
        Assert.AreEqual(IndoorRoomMatchStatus.BuildingMismatch,
            IndoorRoomIdentityMatcher.Match("119", "OTHER", "floor_1", VecDirectory).Status);
        Assert.AreEqual(IndoorRoomMatchStatus.MissingFloor,
            IndoorRoomIdentityMatcher.Match("119", "VEC", null, VecDirectory).Status);
    }

    [Test]
    public void RejectsNoMatchAndDuplicateRoomOnSameFloor()
    {
        Assert.AreEqual(IndoorRoomMatchStatus.NoMatch,
            IndoorRoomIdentityMatcher.Match("119", "VEC", "floor_2", VecDirectory).Status);
        Assert.AreEqual(IndoorRoomMatchStatus.NoMatch,
            IndoorRoomIdentityMatcher.Match("119", "VEC", "floor_3", VecDirectory).Status);

        const string ambiguous = "{\"buildingId\":\"VEC\",\"objects\":[{\"id\":\"VEC119\",\"type\":\"door\",\"floorId\":\"floor_1\"},{\"id\":\"VEC 119\",\"type\":\"door\",\"floorId\":\"floor_1\"}]}";
        Assert.AreEqual(IndoorRoomMatchStatus.Ambiguous,
            IndoorRoomIdentityMatcher.Match("119", "VEC", "floor_1", ambiguous).Status);
    }

    [Test]
    public void RejectsUnknownRoomShownInReferenceImage()
    {
        // The supplied sign reads 118, which has no matching VEC directory entry here.
        Assert.AreEqual(IndoorRoomMatchStatus.NoMatch,
            IndoorRoomIdentityMatcher.Match("118", "VEC", "floor_1", VecDirectory).Status);
    }

    [Test]
    public void RejectsTextThatIsNotOneRoomNumber()
    {
        Assert.AreEqual(IndoorRoomMatchStatus.InvalidRoomNumber,
            IndoorRoomIdentityMatcher.Match("119 and 120", "VEC", "floor_1", VecDirectory).Status);
    }

    [TestCase("VEC 215", "VEC215", "floor_2")]
    [TestCase("ROOM\nVEC 120\nCLASSROOM", "VEC120", "floor_1")]
    [TestCase("VEC 119\nMAXIMUM OCCUPANCY 215", "VEC119", "floor_1")]
    [TestCase("VEC 215\nMAXIMUM OCCUPANCY\nROOM 119\nPERSONS", "VEC215", "floor_2")]
    [TestCase("VEC 301\nMAXIMUM OCCUPANCY 119", "VEC301", "floor_3")]
    [TestCase("VEC 301 / OCCUPANCY 119", "VEC301", "floor_3")]
    public void SignMatchesAnyFloorFromAnyLine(string text, string id, string floor)
    {
        var result = IndoorRoomIdentityMatcher.MatchSign(text, VecDirectory);
        Assert.AreEqual(IndoorRoomMatchStatus.Matched, result.Status);
        Assert.AreEqual(id, result.Landmark.Id);
        Assert.AreEqual(floor, result.Landmark.FloorId);
        Assert.AreEqual("VEC", result.Landmark.BuildingId);
    }

    [Test]
    public void OnlyTheLabeledRoomOnOneLineCanMatchTheDirectory()
    {
        var result = IndoorRoomIdentityMatcher.MatchSign("VEC\n119\nVEC 120", VecDirectory);
        Assert.AreEqual(IndoorRoomMatchStatus.Matched, result.Status);
        Assert.AreEqual("VEC120", result.Landmark.Id);
    }

    [Test]
    public void SignNamingTwoRoomsOrNoneIsNotAGuess()
    {
        Assert.AreEqual(IndoorRoomMatchStatus.Ambiguous,
            IndoorRoomIdentityMatcher.MatchSign("VEC 119\nVEC 120", VecDirectory).Status);
        Assert.AreEqual(IndoorRoomMatchStatus.InvalidRoomNumber,
            IndoorRoomIdentityMatcher.MatchSign("VEC 999", VecDirectory).Status);
        Assert.AreEqual(IndoorRoomMatchStatus.InvalidRoomNumber,
            IndoorRoomIdentityMatcher.MatchSign("EXIT", VecDirectory).Status);
        Assert.AreEqual(IndoorRoomMatchStatus.InvalidRoomNumber,
            IndoorRoomIdentityMatcher.MatchSign("  ", VecDirectory).Status);
        Assert.AreEqual(IndoorRoomMatchStatus.MissingBuilding,
            IndoorRoomIdentityMatcher.MatchSign("VEC 119", "{}").Status);
    }

    [Test]
    public void SignWithUnknownThreeDigitRoomIsAmbiguous()
    {
        Assert.AreEqual(IndoorRoomMatchStatus.Ambiguous,
            IndoorRoomIdentityMatcher.MatchSign("VEC 120\nVEC 101", VecDirectory).Status);
    }

    [Test]
    public void SignIgnoresNonThreeDigitNumbers()
    {
        var result = IndoorRoomIdentityMatcher.MatchSign("VEC 120\nVEC 12\nVEC 999\nVEC 9999", VecDirectory);
        Assert.AreEqual(IndoorRoomMatchStatus.Matched, result.Status);
        Assert.AreEqual("VEC120", result.Landmark.Id);
    }

    [TestCase("VEC 119 VEC 120")]
    [TestCase("VEC 119 120A")]
    public void SignWithTwoRoomsOnOneLineIsAmbiguous(string text)
    {
        Assert.AreEqual(IndoorRoomMatchStatus.Ambiguous,
            IndoorRoomIdentityMatcher.MatchSign(text, VecDirectory).Status);
    }

    [Test]
    public void SignDoesNotMatchDigitsEmbeddedInWords()
    {
        Assert.AreEqual(IndoorRoomMatchStatus.InvalidRoomNumber,
            IndoorRoomIdentityMatcher.MatchSign("VEC119XY", VecDirectory).Status);
        Assert.AreEqual(IndoorRoomMatchStatus.InvalidRoomNumber,
            IndoorRoomIdentityMatcher.MatchSign("ABC119", VecDirectory).Status);
        Assert.AreEqual(IndoorRoomMatchStatus.InvalidRoomNumber,
            IndoorRoomIdentityMatcher.MatchSign("X119Y", VecDirectory).Status);
    }

    [TestCase("VEC119")]
    [TestCase("VEC 119")]
    [TestCase("vec-119")]
    public void SignMatchesCompactAndSpacedPrefixes(string text)
    {
        var result = IndoorRoomIdentityMatcher.MatchSign(text, VecDirectory);
        Assert.AreEqual(IndoorRoomMatchStatus.Matched, result.Status);
        Assert.AreEqual("VEC119", result.Landmark.Id);
    }

    [TestCase("FIRE CODE LIMIT FOR THIS\nROOM\n119")]
    [TestCase("119")]
    [TestCase("119 120")]
    [TestCase("MAXIMUM OCCUPANCY FOR THIS ROOM\n119")]
    [TestCase("MAXIMUM OCCUPANCY FOR THIS ROOM\n119 PERSONS")]
    [TestCase("MAXIMUM OCCUPANCY FOR THIS\nROOM\n119\nPERSONS")]
    [TestCase("MAXIMUM OCCUPANCY FOR THIS\nROOM 119\nPERSONS")]
    [TestCase("ROOM\n119\nPERSONS")]
    [TestCase("THIS ROOM 119")]
    [TestCase("ROOM 119 PERSONS")]
    [TestCase("ROOM119")]
    [TestCase("Room 119")]
    [TestCase("VEC\r\n119")]
    [TestCase("119\nA")]
    public void TextWithoutACompleteRoomLabelCannotIdentifyAFloor(string text)
    {
        var match = IndoorRoomIdentityMatcher.MatchSign(text, VecDirectory);
        Assert.AreEqual(IndoorRoomMatchStatus.InvalidRoomNumber, match.Status);
        Assert.IsNull(match.Landmark);
    }

    [TestCase("VEC 119\nMAXIMUM OCCUPANCY 40 PERSONS")]
    [TestCase("MAXIMUM OCCUPANCY 40 PERSONS\nVEC 119")]
    [TestCase("VEC 119\nROOM 120")]
    public void RoomLabelBesideASeparateOccupancyNoticeStillMatches(string text)
    {
        var match = IndoorRoomIdentityMatcher.MatchSign(text, VecDirectory);
        Assert.AreEqual(IndoorRoomMatchStatus.Matched, match.Status);
        Assert.AreEqual("VEC119", match.Landmark.Id);
    }

    [Test]
    public void RoomLabelAndAnotherRoomLabelBesideOccupancyNoticeAreAmbiguous()
    {
        Assert.AreEqual(IndoorRoomMatchStatus.Ambiguous,
            IndoorRoomIdentityMatcher.MatchSign("VEC 119\nMAXIMUM OCCUPANCY 40 PERSONS\nVEC 120", VecDirectory).Status);
    }

    [Test]
    public void ARoomSuffixMustMatchTheDirectoryRoomExactly()
    {
        const string directory = "{\"buildingId\":\"VEC\",\"objects\":[{\"id\":\"VEC119A\",\"type\":\"door\",\"floorId\":\"floor_1\"}]}";
        var result = IndoorRoomIdentityMatcher.MatchSign("119a", directory);
        Assert.AreEqual(IndoorRoomMatchStatus.Matched, result.Status);
        Assert.AreEqual("VEC119A", result.Landmark.Id);
        Assert.AreEqual(IndoorRoomMatchStatus.NoMatch, IndoorRoomIdentityMatcher.MatchSign("119A", VecDirectory).Status);
    }
}
