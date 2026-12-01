using IndoorAr;
using NUnit.Framework;
using UnityEngine;

// Synthetic pressure traces like IndoorFloorBarometerTests: storey step 0.47 hPa, 1.07 s samples, small noise.
public class IndoorFloorFusionTests
{
    const float Dt = 1.07f;
    const float Step = 0.47f;
    static readonly Vector3 SignAt = new Vector3(-5.8f, 2.1f, 22.7f);

    IndoorFloorFusion _fusion;
    double _t;
    int _i;

    [SetUp]
    public void SetUp()
    {
        _fusion = new IndoorFloorFusion();
        _t = 0;
        _i = 0;
    }

    void Hold(float level, float seconds)
    {
        for (var end = _t + seconds; _t < end; _t += Dt)
            _fusion.OnPressure(level + (_i++ % 2 == 0 ? 0.01f : -0.01f), _t, _t);
    }

    void Ramp(float from, float to, float seconds)
    {
        var start = _t;
        for (var end = _t + seconds; _t < end; _t += Dt)
            _fusion.OnPressure(from + (to - from) * (float)((_t - start) / seconds), _t, _t);
    }

    (bool Ok, int Floor, Vector3? Position) Hint()
    {
        var ok = _fusion.TryHint(_t, out var floor, out var position);
        return (ok, floor, position);
    }

    [Test]
    public void NoEvidenceGivesNoHint()
    {
        Hold(0f, 30f);
        Assert.AreEqual((false, 0, (Vector3?)null), Hint());
        Assert.IsFalse(_fusion.Contradicts(3, _t));
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(4)]
    [TestCase(5)]
    public void DirectorySignHintsItsFloorAndPosition(int floor)
    {
        Hold(0f, 15f);
        _fusion.OnSign(floor, SignAt, _t);
        Hold(0f, 5f);
        Assert.AreEqual((true, floor, (Vector3?)SignAt), Hint());
    }

    [TestCase(2)]
    [TestCase(5)]
    public void OtherSignHintsTheFloorOnly(int floor)
    {
        Hold(0f, 15f);
        _fusion.OnSign(floor, null, _t);
        Assert.AreEqual((true, floor, (Vector3?)null), Hint());
    }

    [TestCase(0)]
    [TestCase(6)]
    public void FloorsOutsideTheBuildingAreNeverHinted(int floor)
    {
        Hold(0f, 15f);
        _fusion.OnSign(floor, SignAt, _t);
        Assert.IsFalse(Hint().Ok);
    }

    [Test]
    public void SignStaysValidOnTheSameLevel()
    {
        Hold(0f, 15f);
        _fusion.OnSign(3, SignAt, _t);
        Hold(0.05f, 120f);
        Assert.IsTrue(_fusion.SignValid(_t));
        Assert.AreEqual(3, _fusion.Floor(_t));
    }

    [TestCase(-Step, 4)]
    [TestCase(Step, 2)]
    [TestCase(-2 * Step, 5)]
    public void SignExpiresOnASettledChangeThenFloorIsSignPlusStoreyOffset(float delta, int expected)
    {
        Hold(0f, 15f);
        _fusion.OnSign(3, SignAt, _t);
        _t += 20; // travel, no samples
        Hold(delta, 15f);
        Assert.IsFalse(_fusion.SignValid(_t));
        Assert.AreEqual((true, expected, (Vector3?)null), Hint(), "barometer floor: band only, no sign position");
    }

    [Test]
    public void AnExpiredSignStaysExpiredWhenPressureReturns()
    {
        Hold(0f, 15f);
        _fusion.OnSign(3, SignAt, _t);
        Hold(-Step, 15f);
        Hold(0f, 15f);
        Assert.IsFalse(_fusion.SignValid(_t));
        Assert.AreEqual(3, _fusion.Floor(_t), "back at the anchor level");
        Assert.IsNull(Hint().Position);
    }

    [Test]
    public void SignExpiresAfterTwentyMinutesAndTheOldAnchorNamesNoFloor()
    {
        Hold(0f, 15f);
        _fusion.OnSign(3, SignAt, _t);
        Hold(0f, IndoorFloorBarometer.MaxAnchorAgeS + 5f);
        Assert.IsFalse(_fusion.SignValid(_t));
        Assert.IsFalse(Hint().Ok);
    }

    [Test]
    public void SignReadWhileUnsettledStaysValidButCannotAnchor()
    {
        Ramp(0f, -Step, 10f);
        _fusion.OnSign(3, SignAt, _t);
        Hold(-Step, 60f);
        Assert.IsTrue(_fusion.SignValid(_t));
        Assert.AreEqual((true, 3, (Vector3?)SignAt), Hint());
    }

    [TestCase(-Step, IndoorFloorTrend.Up)]
    [TestCase(Step, IndoorFloorTrend.Down)]
    public void MidTravelKeepsTheSignHintUntilPressureSettles(float to, IndoorFloorTrend trend)
    {
        Hold(0f, 15f);
        _fusion.OnSign(3, SignAt, _t);
        Ramp(0f, to, 6f);
        Assert.AreEqual(trend, _fusion.Trend(_t));
        Assert.AreEqual((true, 3, (Vector3?)SignAt), Hint());
        Assert.IsTrue(_fusion.Contradicts(4, _t), "an unsettled pressure change cannot expire a sign");
        Hold(to, 15f);
        Assert.IsFalse(_fusion.SignValid(_t));
        Assert.IsNull(Hint().Position);
    }

    [Test]
    public void PressureAboveTheTopFloorCannotVetoASupportedPose()
    {
        Hold(0f, 15f);
        _fusion.OnSign(5, SignAt, _t);
        Hold(-Step, 15f);
        Assert.AreEqual(0, _fusion.Floor(_t));
        Assert.IsFalse(_fusion.Contradicts(5, _t));
        Assert.IsFalse(Hint().Ok);
    }

    [Test]
    public void ProvisionalPoseFixAnchorsTheBarometerAndASignConfirmsIt()
    {
        Hold(0f, 15f);
        _fusion.OnPoseFix(2, _t);
        Assert.IsTrue(_fusion.Provisional);
        Assert.AreEqual((true, 2, (Vector3?)null), Hint());

        _fusion.OnSign(2, SignAt, _t);
        Assert.IsFalse(_fusion.Provisional);
        Assert.AreEqual((true, 2, (Vector3?)SignAt), Hint());
    }

    [Test]
    public void ASignOnAnotherFloorCorrectsTheProvisionalFix()
    {
        Hold(0f, 15f);
        _fusion.OnPoseFix(2, _t);
        _fusion.OnSign(3, SignAt, _t);
        Assert.IsFalse(_fusion.Provisional);
        Assert.IsTrue(_fusion.Contradicts(2, _t), "the held pose is rejected and relocalized with the hint");
        Assert.AreEqual((true, 3, (Vector3?)SignAt), Hint());
    }

    [Test]
    public void ProvisionalFixFollowsTheBarometerAfterAMove()
    {
        Hold(0f, 15f);
        _fusion.OnPoseFix(2, _t);
        _t += 20;
        Hold(-Step, 15f);
        Assert.AreEqual(3, _fusion.Floor(_t));
        Assert.IsTrue(_fusion.Contradicts(2, _t), "barometer outranks the pose");
    }

    [Test]
    public void ProvisionalFixWaitsForSettledPressureToAnchor()
    {
        Ramp(0f, -Step, 10f);
        _fusion.OnPoseFix(2, _t);
        Assert.IsFalse(Hint().Ok);
        Hold(-Step, 15f);
        _fusion.OnPoseFix(2, _t);
        Assert.AreEqual(2, _fusion.Floor(_t));
    }

    [Test]
    public void APoseNeverOverridesASign()
    {
        Hold(0f, 15f);
        _fusion.OnSign(3, SignAt, _t);
        _fusion.OnPoseFix(2, _t);
        Assert.IsFalse(_fusion.Provisional);
        Assert.AreEqual(3, _fusion.Floor(_t));
        Assert.IsTrue(_fusion.Contradicts(2, _t));
        Assert.IsFalse(_fusion.Contradicts(3, _t));
    }

    [Test]
    public void BarometerNeverOverridesAValidSign()
    {
        Hold(0f, 15f);
        _fusion.OnPoseFix(2, _t);
        _fusion.OnSign(3, SignAt, _t); // the pose was wrong; same pressure level
        Hold(0f, 60f);
        Assert.AreEqual(3, _fusion.Floor(_t));
    }

    [Test]
    public void ReReadingTheSameSignWhileUnsettledKeepsTheBaseline()
    {
        Hold(0f, 15f);
        _fusion.OnSign(3, SignAt, _t);
        for (var k = 0; k < 8; k++, _t += Dt) _fusion.OnPressure(k % 2 == 0 ? 0f : 0.12f, _t, _t); // posture
        _fusion.OnSign(3, SignAt, _t);
        _t += 20;
        Hold(-Step, 15f);
        Assert.AreEqual(4, _fusion.Floor(_t), "the original settled baseline still detects the move");
    }

    [Test]
    public void TrackedPoseCanSetANewAnchorAfterTheSignAndAnchorAgeOut()
    {
        Hold(0f, 15f);
        _fusion.OnSign(3, SignAt, _t);
        _t += IndoorFloorBarometer.MaxAnchorAgeS + 1;
        Hold(-Step, 15f);
        Assert.IsFalse(Hint().Ok);
        _fusion.OnPoseFix(4, _t);
        Assert.AreEqual((true, 4, (Vector3?)null), Hint());
    }
}
