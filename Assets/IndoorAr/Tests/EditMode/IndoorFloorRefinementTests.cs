using IndoorAr;
using NUnit.Framework;
using UnityEngine;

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

    static void StartAttempt(IndoorFloorRefinement refinement, int attemptId = AttemptId)
    {
        refinement.OnRequestStarted();
        refinement.OnAttemptStarted(attemptId);
    }

    [TestCase(.46f, .5f, 0f)]
    [TestCase(null, .5f, 0f)]
    [TestCase(.8f, 27f, 87f)]
    [TestCase(.8f, 27f, 0f)]
    [TestCase(.8f, .5f, 87f)]
    public void RejectsAnUnreliablePose(float? confidence, float shiftM, float turnDeg)
    {
        var refinement = Begin();
        StartAttempt(refinement);

        var (allowed, _) = refinement.EvaluateCandidate(Vector3.zero, Vector3.right * shiftM,
            Quaternion.AngleAxis(turnDeg, Vector3.up), confidence, Floor);

        Assert.IsFalse(allowed);
        var result = refinement.Result;
        Assert.AreEqual(confidence, result.Confidence);
        Assert.That(result.ShiftM, Is.EqualTo(shiftM).Within(.001f));
        Assert.That(result.TurnDeg, Is.EqualTo(turnDeg).Within(.01f));
        Assert.AreEqual(1, result.Attempt);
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

        var (allowed, _) = refinement.EvaluateCandidate(camera, worldToMap.MultiplyPoint3x4(camera),
            rotation, .6f, Floor);

        Assert.IsTrue(allowed);
        Assert.That(refinement.Result.ShiftM, Is.EqualTo(0f).Within(.001f));
        Assert.That(refinement.Result.TurnDeg, Is.EqualTo(10f).Within(.01f));
    }

    [Test]
    public void RetriesThreeSecondsAfterFailureWithTheSameHint()
    {
        var refinement = Begin();
        Assert.IsFalse(refinement.CanRequest(9.99));
        Assert.IsTrue(refinement.CanRequest(10));
        StartAttempt(refinement);
        var hint = refinement.Hint;
        Assert.IsFalse(refinement.CanRequest(20));
        Assert.IsFalse(refinement.IsOutstandingAttempt(AttemptId - 1));
        Assert.IsTrue(refinement.IsOutstandingAttempt(AttemptId));
        Assert.AreEqual(((float?)null, (float?)null, (float?)null, 1), refinement.Result);

        refinement.Retry(now: 20);

        Assert.IsNull(refinement.Hint);
        Assert.IsTrue(refinement.KeepsPinOnTrackingLoss);
        Assert.IsFalse(refinement.CanRequest(22.99));
        Assert.IsTrue(refinement.CanRequest(23));
        StartAttempt(refinement, AttemptId + 1);
        Assert.AreEqual(hint, refinement.Hint);
        Assert.AreEqual(2, refinement.Result.Attempt);
    }

    [Test]
    public void AcceptanceStopsRetries()
    {
        var refinement = Begin();
        StartAttempt(refinement);
        var (allowed, _) = refinement.EvaluateCandidate(Vector3.zero, Vector3.right * .5f,
            Quaternion.identity, .6f, Floor);
        Assert.IsTrue(allowed);

        Assert.AreEqual(AttemptId, refinement.Clear());

        Assert.IsFalse(refinement.CanRequest(60));
    }

    [Test]
    public void ConnectorSwitchCancelsTheOutstandingAttempt()
    {
        var refinement = Begin();
        StartAttempt(refinement);

        Assert.AreEqual(AttemptId, refinement.Clear());

        Assert.IsFalse(refinement.IsOutstandingAttempt(AttemptId));
        Assert.IsNull(refinement.Hint);
        Assert.IsFalse(refinement.CanRequest(60));
    }

    [Test]
    public void TrackingLossHandsOffAnOutstandingAttempt()
    {
        var refinement = Begin();
        Assert.IsTrue(refinement.KeepsPinOnTrackingLoss);
        StartAttempt(refinement);

        Assert.IsFalse(refinement.KeepsPinOnTrackingLoss);
        Assert.AreEqual(AttemptId, refinement.Clear());
        Assert.IsFalse(refinement.CanRequest(60));
    }
}
