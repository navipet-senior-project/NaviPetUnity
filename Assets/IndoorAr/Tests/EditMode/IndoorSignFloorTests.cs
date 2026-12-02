using IndoorAr;
using NUnit.Framework;

public class IndoorSignFloorTests
{
    [TestCase("101", 1)]
    [TestCase("120", 1)]
    [TestCase("215", 2)]
    [TestCase("331", 3)]
    [TestCase("512", 5)]
    [TestCase("599", 5)]
    public void ARoomNumberGivesItsFirstDigitAsTheFloor(string number, int expected)
    {
        Assert.IsTrue(IndoorSignFloor.TryFloor(number, out var floor));
        Assert.AreEqual(expected, floor);
    }

    [TestCase("100")]
    [TestCase("600")]
    [TestCase("999")]
    [TestCase("5")]
    [TestCase("52")]
    [TestCase("5120")]
    [TestCase("")]
    [TestCase(null)]
    [TestCase("5a2")]
    public void OtherNumbersGiveNoFloor(string number)
    {
        Assert.IsFalse(IndoorSignFloor.TryFloor(number, out var floor));
        Assert.AreEqual(0, floor);
    }

    [TestCase("VEC 512", 5)]
    [TestCase("VEC512", 5)]
    [TestCase("vec-512", 5)]
    [TestCase("VEC\n512", 5)]
    [TestCase("VEC \r\n512", 5)]
    [TestCase("ROOM\n120", 1)]
    [TestCase("ROOM 331", 3)]
    [TestCase("425\nAssistive\nTechnology Lab\nCollege of Engineering\nCHLS 390\nWINTER 2027 (4 WEEKS)\nDec 20, 2026 -", 4)]
    [TestCase("140", 1)]
    [TestCase("VEC 512\nVEC 524", 5)]
    [TestCase("VEC 215\nMAXIMUM OCCUPANCY 49 PERSONS", 2)]
    [TestCase("VEC 301\nOCCUPANCY 119", 3)]
    [TestCase("VEC 301\nMAXIMUM OCCUPANCY 119", 3)]
    public void AFrameWhoseNumbersAgreeGivesThatFloor(string text, int expected)
    {
        Assert.IsTrue(IndoorSignFloor.TryFrameFloor(text, out var floor));
        Assert.AreEqual(expected, floor);
    }

    [TestCase("VEC 312\nVEC 512")]
    [TestCase("EXIT")]
    [TestCase("2 5")]
    [TestCase("Since 2024")]
    [TestCase("VEC 100")]
    [TestCase("600A")]
    [TestCase("VEC 999")]
    [TestCase("OCCUPANCY 140")]
    [TestCase("EXT 412")]
    [TestCase("120V")]
    [TestCase("208V")]
    [TestCase("200m")]
    [TestCase("VEC 512A")]
    [TestCase("MAXIMUM OCCUPANCY FOR THIS\nROOM 119\nPERSONS")]
    [TestCase("(562) 985-4111")]
    [TestCase("562-985-4111")]
    [TestCase("VEC 562-985-4111")]
    [TestCase("VEC\n\n512")]
    [TestCase("512\nA")]
    [TestCase("512 A")]
    [TestCase("AVEC 512")]
    [TestCase("X512A")]
    [TestCase("512AB")]
    [TestCase("1512A")]
    [TestCase("  ")]
    [TestCase(null)]
    public void AFrameWithoutOneFloorIsIgnored(string text)
    {
        Assert.IsFalse(IndoorSignFloor.TryFrameFloor(text, out var floor));
        Assert.AreEqual(0, floor);
    }

    [TestCase("VEC 512", IndoorSignLabel.Vec)]
    [TestCase("room\n120", IndoorSignLabel.Room)]
    [TestCase("VEC 512 ROOM 524", IndoorSignLabel.Vec | IndoorSignLabel.Room)]
    [TestCase("VEC 512\nROOM 120", IndoorSignLabel.Vec | IndoorSignLabel.Room)]
    [TestCase("120V", IndoorSignLabel.None)]
    [TestCase("OCCUPANCY 140", IndoorSignLabel.None)]
    public void ReportsTheLabelTypesSeenInTheFrame(string text, IndoorSignLabel expected)
    {
        IndoorSignFloor.TryFrameFloor(text, out _, out var label);
        Assert.AreEqual(expected, label);
    }
}
