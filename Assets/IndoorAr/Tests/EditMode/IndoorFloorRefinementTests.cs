using IndoorAr;
using NUnit.Framework;
using UnityEngine;
using RefinementAction = IndoorAr.IndoorFloorRefinement.Action;
using RefinementSignal = IndoorAr.IndoorFloorRefinement.Signal;

public class IndoorFloorRefinementTests
{
    const int Floor = 3;
    const int AttemptId = 42;

    static IndoorFloorRefinement Begin()
    {
        var refinement = new IndoorFloorRefinement();
        refinement.Begin(Floor, 7f, Vector3.right, stairs: false,
            Matrix4x4.identity, Quaternion.identity, now: 10);
        return refinement;
    }

    static void StartAttempt(IndoorFloorRefinement refinement, double now = 10, int attemptId = AttemptId)
    {
        Assert.AreEqual(RefinementAction.Request, refinement.Tick(now, tracking: true, online: true, fallbackAvailable: true).Kind);
        refinement.On(RefinementSignal.AttemptStarted, attemptId);
    }

    [TestCase(.46f, .5f, 0f)]
    [TestCase(null, .5f, 0f)]
    [TestCase(.8f, 27f, 87f)]
    [TestCase(.8f, 27f, 0f)]
    [TestCase(.8f, .5f, 87f)]
    [TestCase(.93f, 12f, 180f)]
    [TestCase(.46f, 27f, 87f)]
    public void RejectsAnUnreliablePose(float? confidence, float shiftM, float turnDeg)
    {
        var refinement = Begin();
        StartAttempt(refinement);

        var candidate = refinement.On(RefinementSignal.Candidate, pose: (Vector3.zero, Vector3.right * shiftM,
            Quaternion.AngleAxis(turnDeg, Vector3.up), confidence, Floor));
        Assert.AreEqual(RefinementAction.DenyPose, candidate.Kind);

        var failure = refinement.On(RefinementSignal.NotLocalized, AttemptId, now: 20);
        Assert.AreEqual(RefinementAction.Reject, failure.Kind);
        var result = failure.Result;
        Assert.AreEqual(confidence, result.Confidence);
        Assert.That(result.ShiftM, Is.EqualTo(shiftM).Within(.001f));
        Assert.That(result.TurnDeg, Is.EqualTo(turnDeg).Within(.01f));
        Assert.AreEqual(1, result.Attempt);
    }

    [Test]
    public void RejectsAPoseOnTheWrongFloor()
    {
        var refinement = Begin();
        StartAttempt(refinement);

        var candidate = refinement.On(RefinementSignal.Candidate, pose: (Vector3.zero, Vector3.zero,
            Quaternion.identity, .8f, Floor + 1));

        Assert.AreEqual(RefinementAction.DenyPose, candidate.Kind);
        Assert.AreEqual((IndoorArDiagnostics.LocalizationHint.ElevatorExit, Floor, Floor + 1), candidate.WrongFloor);
    }

    [Test]
    public void StairTapRejectsAnAdjacentFloorEvenWhenThePosePassesTheMotionGate()
    {
        var refinement = new IndoorFloorRefinement();
        refinement.Begin(4, 9.968f, Vector3.zero, stairs: true,
            Matrix4x4.identity, Quaternion.identity, now: 10);
        StartAttempt(refinement);
        var hint = refinement.Hint;
        Assert.IsTrue(IndoorFloorRefinement.PassesPoseGate(.75f, 3.63f, 7.1f, out var usedOverride));
        Assert.IsFalse(usedOverride);

        var candidate = refinement.On(RefinementSignal.Candidate, pose: (Vector3.zero,
            Vector3.up * 3.63f, Quaternion.AngleAxis(7.1f, Vector3.up), .75f, 5));

        Assert.AreEqual(RefinementAction.DenyPose, candidate.Kind);
        Assert.AreEqual((IndoorArDiagnostics.LocalizationHint.StairLanding, 4, 5), candidate.WrongFloor);
        Assert.AreEqual(RefinementAction.Reject,
            refinement.On(RefinementSignal.NotLocalized, AttemptId, now: 20).Kind);
        Assert.AreEqual(RefinementAction.None, refinement.Tick(22.99, true, true, true).Kind);
        StartAttempt(refinement, now: 23, attemptId: AttemptId + 1);
        Assert.AreEqual(hint, refinement.Hint);
        Assert.AreEqual(IndoorArDiagnostics.LocalizationHint.StairLanding, refinement.Hint?.PositionKind);
    }

    [Test]
    public void AcceptsASmallTurnAroundTheCameraFarFromMapOrigin()
    {
        var refinement = Begin();
        StartAttempt(refinement);
        var camera = Vector3.right * 40f;
        var rotation = Quaternion.AngleAxis(10f, Vector3.up);
        var origin = camera - rotation * camera;
        var worldToMap = Matrix4x4.TRS(origin, rotation, Vector3.one).inverse;
        Assert.Greater(origin.magnitude, 5f);

        var candidate = refinement.On(RefinementSignal.Candidate, pose: (camera, worldToMap.MultiplyPoint3x4(camera),
            rotation, .6f, Floor));
        Assert.AreEqual(RefinementAction.AllowPose, candidate.Kind);

        var localized = refinement.On(RefinementSignal.Localized);
        Assert.AreEqual(RefinementAction.Accept, localized.Kind);
        Assert.That(localized.Result.ShiftM, Is.EqualTo(0f).Within(.001f));
        Assert.That(localized.Result.TurnDeg, Is.EqualTo(10f).Within(.01f));
    }

    [Test]
    public void AcceptsAVerySurePoseThatFlipsTheTapHeading()
    {
        var refinement = Begin();
        StartAttempt(refinement);

        var candidate = refinement.On(RefinementSignal.Candidate, pose: (Vector3.zero, Vector3.right * 5.38f,
            Quaternion.AngleAxis(180f, Vector3.up), .93f, Floor));
        Assert.AreEqual(RefinementAction.AllowPose, candidate.Kind);

        var localized = refinement.On(RefinementSignal.Localized);
        Assert.AreEqual(RefinementAction.Accept, localized.Kind);
        Assert.IsTrue(localized.Override);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void RetriesThreeSecondsAfterFailureWithTheSameHint(bool fallbackUnavailable)
    {
        var refinement = Begin();
        Assert.AreEqual(RefinementAction.None, refinement.Tick(9.99, true, true, true).Kind);
        Assert.AreEqual(RefinementAction.None, refinement.Tick(10, true, false, true).Kind);
        StartAttempt(refinement);
        var hint = refinement.Hint;
        Assert.IsNotNull(hint);
        Assert.AreEqual(RefinementAction.None, refinement.Tick(20, true, true, true).Kind);
        Assert.AreEqual(RefinementAction.None, refinement.On(RefinementSignal.NotLocalized, AttemptId - 1, now: 20).Kind);

        var failure = fallbackUnavailable
            ? refinement.Tick(20, true, true, fallbackAvailable: false)
            : refinement.On(RefinementSignal.NotLocalized, AttemptId, now: 20);

        Assert.AreEqual(RefinementAction.Reject, failure.Kind);
        Assert.AreEqual(AttemptId, failure.AttemptId);
        Assert.AreEqual(((float?)null, (float?)null, (float?)null, 1), failure.Result);
        Assert.IsNull(refinement.Hint);
        Assert.AreEqual(RefinementAction.KeepPin, refinement.On(RefinementSignal.TrackingLost).Kind);
        Assert.AreEqual(RefinementAction.None, refinement.Tick(22.99, true, true, true).Kind);
        StartAttempt(refinement, now: 23, attemptId: AttemptId + 1);
        Assert.AreEqual(hint, refinement.Hint);
        Assert.AreEqual(2, refinement.On(RefinementSignal.NotLocalized, AttemptId + 1, now: 24).Result.Attempt);
    }

    [Test]
    public void AcceptanceStopsRetries()
    {
        var refinement = Begin();
        StartAttempt(refinement);
        var candidate = refinement.On(RefinementSignal.Candidate, pose: (Vector3.zero, Vector3.right * .5f,
            Quaternion.identity, .6f, Floor));
        Assert.AreEqual(RefinementAction.AllowPose, candidate.Kind);

        var localized = refinement.On(RefinementSignal.Localized);

        Assert.AreEqual(RefinementAction.Accept, localized.Kind);
        Assert.IsFalse(localized.Override);
        Assert.AreEqual(AttemptId, localized.AttemptId);
        Assert.AreEqual(RefinementAction.None, refinement.Tick(60, true, true, true).Kind);
    }

    [Test]
    public void ConnectorSwitchCancelsTheOutstandingAttempt()
    {
        var refinement = Begin();
        StartAttempt(refinement);

        var cancelled = refinement.On(RefinementSignal.Cancel);

        Assert.AreEqual(RefinementAction.GiveUp, cancelled.Kind);
        Assert.AreEqual(AttemptId, cancelled.AttemptId);
        Assert.AreEqual(RefinementAction.None, refinement.On(RefinementSignal.NotLocalized, AttemptId, now: 20).Kind);
        Assert.IsNull(refinement.Hint);
        Assert.AreEqual(RefinementAction.None, refinement.Tick(60, true, true, true).Kind);
    }

    [Test]
    public void TrackingLossHandsOffAnOutstandingAttempt()
    {
        var refinement = Begin();
        Assert.AreEqual(RefinementAction.KeepPin, refinement.On(RefinementSignal.TrackingLost).Kind);
        StartAttempt(refinement);

        var lost = refinement.On(RefinementSignal.TrackingLost);

        Assert.AreEqual(RefinementAction.GiveUp, lost.Kind);
        Assert.AreEqual(AttemptId, lost.AttemptId);
        Assert.AreEqual(RefinementAction.None, refinement.Tick(60, true, true, true).Kind);
    }
}
