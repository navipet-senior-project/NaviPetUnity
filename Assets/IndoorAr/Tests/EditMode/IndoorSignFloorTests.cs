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
    [TestCase("512A", 5)]
    [TestCase("512a", 5)]
    [TestCase("VEC 512A", 5)]
    [TestCase("VEC 512\nVEC 524", 5)]
    [TestCase("VEC 215\nMAXIMUM OCCUPANCY 49 PERSONS", 2)]
    [TestCase("VEC 301\nMAXIMUM OCCUPANCY 119", 3)]
    [TestCase("VEC 301 / OCCUPANCY 119", 3)]
    public void AFrameWhoseNumbersAgreeGivesThatFloor(string text, int expected)
    {
        Assert.IsTrue(IndoorSignFloor.TryFrameFloor(text, out var floor));
        Assert.AreEqual(expected, floor);
    }

    [TestCase("VEC 312\nVEC 512")]
    [TestCase("VEC 312\n512A")]
    [TestCase("EXIT")]
    [TestCase("2 5")]
    [TestCase("Since 2024")]
    [TestCase("VEC 100")]
    [TestCase("600A")]
    [TestCase("VEC 999")]
    [TestCase("140")]
    [TestCase("OCCUPANCY 140")]
    [TestCase("EXT 412")]
    [TestCase("(562) 985-4111")]
    [TestCase("562-985-4111")]
    [TestCase("VEC 562-985-4111")]
    [TestCase("VEC\n512")]
    [TestCase("VEC \r\n512")]
    [TestCase("512\nA")]
    [TestCase("512 A")]
    [TestCase("ROOM 331")]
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

    [TestCase("VEC 512", IndoorSignLabel.Prefix)]
    [TestCase("512A", IndoorSignLabel.Suffix)]
    [TestCase("VEC 512A", IndoorSignLabel.PrefixAndSuffix)]
    [TestCase("VEC 512\n524A", IndoorSignLabel.PrefixAndSuffix)]
    [TestCase("OCCUPANCY 140", IndoorSignLabel.None)]
    public void ReportsTheLabelTypesSeenInTheFrame(string text, IndoorSignLabel expected)
    {
        IndoorSignFloor.TryFrameFloor(text, out _, out var label);
        Assert.AreEqual(expected, label);
    }
}
