using IndoorAr;
using NUnit.Framework;
using UnityEngine;

public class SignFirstLocalizerTests
{
    [Test]
    public void WithoutDeviceValidatedCalibrationMultiSetStillWaitsForTheSignHold()
    {
        var host = new GameObject("fake");
        try
        {
            var inner = host.AddComponent<RunnerFakeLocalizer>();
            inner.DeferAnswer = true;
            var first = new SignFirstLocalizer(inner,
                new IndoorSignCalibration { signs = new[] { IndoorSignPoseTests.Sign(device: "OtherPhone2,1") } });
            Assert.IsFalse(first.SignsCanPose);
            var localized = 0;
            first.Localized += _ => localized++;
            first.Authenticate();
            first.Localize();
            first.Tick(SignFirstLocalizer.HoldS - 1f);
            Assert.AreEqual(0, inner.AttemptCount, "room signs get the hold even with no usable calibration");
            first.Tick(1f);
            Assert.AreEqual(1, inner.AttemptCount, "then MultiSet is the fallback");
            Assert.AreEqual(0, localized);
            Assert.IsFalse(first.FromSigns);
            Assert.AreEqual(Vector3.zero, host.transform.position);
        }
        finally { Object.DestroyImmediate(host); }
    }

    [Test]
    public void ExpiredSignHoldLogsTimeoutBeforeAskingMultiSet()
    {
        var host = new GameObject("fake");
        try
        {
            var inner = host.AddComponent<RunnerFakeLocalizer>();
            var first = new SignFirstLocalizer(inner);
            first.Authenticate();
            first.Localize();
            first.Tick(SignFirstLocalizer.HoldS - 1f);
            UnityEngine.TestTools.LogAssert.Expect(LogType.Log,
                "[IndoorAr] localization request attempt=1 kind=Sign elapsedMs=15000 outcome=Timeout lockBusy=na lockWaitMs=na sdkMs=na");
            first.Tick(1f);
        }
        finally { Object.DestroyImmediate(host); }
    }

    [Test]
    public void StoppingDuringSignHoldLogsCancellationOnce()
    {
        var host = new GameObject("fake");
        try
        {
            var first = new SignFirstLocalizer(host.AddComponent<RunnerFakeLocalizer>());
            first.Localize();
            first.Tick(2f);
            UnityEngine.TestTools.LogAssert.Expect(LogType.Log,
                "[IndoorAr] localization request attempt=1 kind=Sign elapsedMs=2000 outcome=Cancelled lockBusy=na lockWaitMs=na sdkMs=na");
            first.StopFallback();
            first.Reset();
            UnityEngine.TestTools.LogAssert.NoUnexpectedReceived();
        }
        finally { Object.DestroyImmediate(host); }
    }

    [Test]
    public void SignPoseAfterHoldLogsLateOutcome()
    {
        var host = new GameObject("fake");
        try
        {
            var inner = host.AddComponent<RunnerFakeLocalizer>();
            inner.DeferAnswer = true;
            var first = new SignFirstLocalizer(inner, IndoorSignPoseTests.ValidatedHere(out var sighting, out _));
            first.Authenticate();
            first.Localize();
            first.Tick(SignFirstLocalizer.HoldS);
            first.Tick(2f);
            UnityEngine.TestTools.LogAssert.Expect(LogType.Log,
                "[IndoorAr] localization request attempt=1 kind=Sign elapsedMs=17000 outcome=Late lockBusy=na lockWaitMs=na sdkMs=na");
            Assert.AreEqual(IndoorSignPoseStatus.Ok, first.ObservePose(sighting));
        }
        finally { Object.DestroyImmediate(host); }
    }

    [Test]
    public void ValidatedPoseIsCheckedBeforePlacementAndMultiSetRemainsFallback()
    {
        var host = new GameObject("fake");
        try
        {
            var inner = host.AddComponent<RunnerFakeLocalizer>();
            var calibration = IndoorSignPoseTests.ValidatedHere(out var sighting, out var camera);
            var first = new SignFirstLocalizer(inner, calibration);
            var localized = 0;
            first.Localized += _ => localized++;
            first.Authenticate();
            first.Localize();
            first.Tick(SignFirstLocalizer.HoldS - 1f);
            Assert.AreEqual(0, inner.AttemptCount);

            first.CandidatePoseValidator = _ => false;
            Assert.AreEqual(IndoorSignPoseStatus.Implausible, first.ObservePose(sighting));
            Assert.AreEqual(0, localized);
            Assert.AreEqual(Vector3.zero, host.transform.position);

            first.CandidatePoseValidator = null;
            Assert.AreEqual(IndoorSignPoseStatus.Ok, first.ObservePose(sighting));
            Assert.AreEqual(1, localized);
            Assert.IsTrue(first.FromSigns);
            Assert.Less(Vector3.Distance(sighting.CameraWorldPosition, host.transform.TransformPoint(camera)), .01f);
            first.Tick(5f);
            Assert.AreEqual(0, inner.AttemptCount);

            first.Localize();
            Assert.IsFalse(first.FromSigns);
            first.Tick(SignFirstLocalizer.HoldS);
            Assert.AreEqual(1, inner.AttemptCount);
            Assert.AreEqual(2, localized);
            Assert.IsFalse(first.FromSigns);

            host.transform.SetPositionAndRotation(new Vector3(9f, 9f, 9f), Quaternion.identity);
            Assert.AreEqual(IndoorSignPoseStatus.Ok, first.ObservePose(sighting));
            Assert.AreEqual(new Vector3(9f, 9f, 9f), host.transform.position);
            Assert.IsFalse(first.FromSigns);
            Assert.AreEqual(2, localized);
        }
        finally { Object.DestroyImmediate(host); }
    }

    [Test]
    public void ValidatedSignDoesNotWaitForMultiSetAuthentication()
    {
        var host = new GameObject("fake");
        try
        {
            var inner = host.AddComponent<RunnerFakeLocalizer>();
            inner.DeferAuth = true;
            var first = new SignFirstLocalizer(inner, IndoorSignPoseTests.ValidatedHere(out var sighting, out _));
            var authenticated = 0;
            var failed = 0;
            first.Authenticated += () => authenticated++;
            first.AuthFailed += _ => failed++;
            first.Authenticate();
            Assert.AreEqual(1, authenticated);
            Assert.AreEqual(1, inner.AuthenticationCalls);

            first.Localize();
            first.Tick(SignFirstLocalizer.HoldS);
            Assert.AreEqual(0, inner.AttemptCount);
            inner.CompleteAuth();
            Assert.AreEqual(1, authenticated);
            Assert.AreEqual(1, inner.AttemptCount);

            first.Reset();
            first.Authenticate();
            inner.FailAuth(true);
            Assert.AreEqual(0, failed);
            Assert.IsFalse(first.FallbackAvailable);
            Assert.AreEqual("unavailable: authentication failed", first.FallbackStatus);
            first.Localize();
            first.Tick(SignFirstLocalizer.HoldS);
            Assert.AreEqual(1, inner.AttemptCount);
            first.Localize();
            Assert.AreEqual(IndoorSignPoseStatus.Ok, first.ObservePose(sighting));
            Assert.IsTrue(first.FromSigns);
        }
        finally { Object.DestroyImmediate(host); }
    }

    // The shipped calibration is empty: room-sign OCR must still run when VPS sign-in fails or is slow.
    [Test]
    public void WithoutCalibrationRoomSignsDoNotWaitForMultiSetAuthentication()
    {
        var host = new GameObject("fake");
        try
        {
            var inner = host.AddComponent<RunnerFakeLocalizer>();
            inner.DeferAuth = true;
            var first = new SignFirstLocalizer(inner);
            Assert.IsFalse(first.SignsCanPose);
            var authenticated = 0;
            var failed = 0;
            var localized = 0;
            first.Authenticated += () => authenticated++;
            first.AuthFailed += _ => failed++;
            first.Localized += _ => localized++;

            first.Authenticate();
            Assert.AreEqual(1, authenticated, "the session starts, so OCR reads signs");
            first.Localize();
            Assert.AreEqual(0, inner.AttemptCount, "no VPS query before VPS sign-in");
            inner.FailAuth(true);
            Assert.AreEqual(0, failed, "offline VPS does not end the session");
            Assert.IsFalse(first.FallbackAvailable);
            Assert.AreEqual("unavailable: authentication failed", first.FallbackStatus);
            first.Localize();
            Assert.AreEqual(0, inner.AttemptCount);
            Assert.AreEqual(0, localized, "no pose without a calibrated sign or VPS");
            Assert.AreEqual(Vector3.zero, host.transform.position);

            // Delayed sign-in: the attempt the session asked for runs once VPS is ready, and its pose is the fallback.
            first.Reset();
            first.Authenticate();
            Assert.AreEqual(2, authenticated);
            first.Localize();
            inner.CompleteAuth();
            Assert.AreEqual(0, inner.AttemptCount, "signed in, but the sign hold still runs");
            first.Tick(SignFirstLocalizer.HoldS);
            Assert.AreEqual(1, inner.AttemptCount);
            Assert.AreEqual(1, localized);
            Assert.IsFalse(first.FromSigns);
            Assert.IsTrue(first.FallbackAvailable);
            Assert.AreEqual(0, failed);
        }
        finally { Object.DestroyImmediate(host); }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void WithOcrOffMultiSetAuthenticationStillGatesTheSession(bool calibrated)
    {
        var host = new GameObject("fake");
        try
        {
            var inner = host.AddComponent<RunnerFakeLocalizer>();
            inner.DeferAuth = true;
            var first = new SignFirstLocalizer(inner,
                calibrated ? IndoorSignPoseTests.ValidatedHere(out _, out _) : null, readsSigns: false);
            var authenticated = 0;
            var failed = 0;
            first.Authenticated += () => authenticated++;
            first.AuthFailed += _ => failed++;
            first.Authenticate();
            Assert.AreEqual(0, authenticated);
            inner.FailAuth(false);
            Assert.AreEqual(1, failed);

            first.Authenticate();
            inner.FailAuth(true);
            Assert.AreEqual(2, failed);

            first.Authenticate();
            inner.CompleteAuth();
            Assert.AreEqual(1, authenticated);
            first.Localize();
            Assert.AreEqual(1, inner.AttemptCount, "VPS-only: asked at once");
        }
        finally { Object.DestroyImmediate(host); }
    }

    [TestCase(false, false)]
    [TestCase(false, true)]
    [TestCase(true, false)]
    [TestCase(true, true)]
    public void DroppedFallbackCannotDispatchAfterDelayedAuthentication(bool calibrated, bool duringHold)
    {
        var host = new GameObject("fake");
        try
        {
            var inner = host.AddComponent<RunnerFakeLocalizer>();
            inner.DeferAuth = true;
            inner.DeferAnswer = true;
            var first = new SignFirstLocalizer(inner,
                calibrated ? IndoorSignPoseTests.ValidatedHere(out _, out _) : null);
            first.Authenticate();
            first.Localize();
            if (!duringHold) first.Tick(SignFirstLocalizer.HoldS);
            first.DropQueuedFallback();
            inner.CompleteAuth();
            first.Tick(SignFirstLocalizer.HoldS * 2f);
            Assert.AreEqual(0, inner.AttemptCount);

            first.Reset();
            first.Authenticate();
            first.Localize();
            first.Tick(SignFirstLocalizer.HoldS);
            inner.CompleteAuth();
            Assert.AreEqual(1, inner.AttemptCount);
        }
        finally { Object.DestroyImmediate(host); }
    }

    [Test]
    public void FailureCardRetriesInsideArOnceLateAuthArrives()
    {
        var host = new GameObject("Delayed authentication");
        try
        {
            var inner = host.AddComponent<RunnerFakeLocalizer>();
            inner.DeferAuth = true;
            var first = new SignFirstLocalizer(inner);
            var session = new IndoorArSession(new IndoorArRequest
            {
                frame = IndoorArContract.Frame, mapCode = inner.MapCode,
                position = new IndoorArVector3()
            }, inner.MapCode);
            first.Authenticated += session.OnAuthenticated;
            session.LocalizeRequested += first.Localize;
            session.FallbackStopped += first.StopFallback;
            session.Retrying += first.Reset; // as the runner does
            session.OnArSupport(true);
            first.Authenticate();
            first.Tick(SignFirstLocalizer.HoldS);
            session.Tick(IndoorArSession.LocalizeTimeoutS);
            session.Tick(IndoorArSession.LocalizeTimeoutS);
            Assert.IsTrue(LiveDoorHud.LocalizationFailed(session));
            Assert.AreEqual(IndoorHudState.NotFound,
                LiveDoorHud.Compose(new IndoorGuidanceFrame(session, Vector3.zero, Vector3.forward, 0f)).State);
            Assert.AreEqual(0, inner.AttemptCount);
            Assert.IsTrue(first.FallbackAvailable, "the failure card does not stop the fallback");
            inner.CompleteAuth();
            first.Tick(SignFirstLocalizer.HoldS);
            Assert.AreEqual(1, inner.AttemptCount);
            Assert.AreEqual(IndoorArState.Localizing, session.State);
        }
        finally { Object.DestroyImmediate(host); }
    }

    [Test]
    public void SessionRetryDuringHoldDoesNotQueryMultiSetEarly()
    {
        var host = new GameObject("fake");
        try
        {
            var inner = host.AddComponent<RunnerFakeLocalizer>();
            inner.Succeed = false;
            var first = new SignFirstLocalizer(inner, IndoorSignPoseTests.ValidatedHere(out _, out _));
            first.Authenticate();
            first.Localize();
            first.Localize();
            Assert.AreEqual(0, inner.AttemptCount);
            first.Tick(SignFirstLocalizer.HoldS);
            Assert.AreEqual(1, inner.AttemptCount);
            first.Localize();
            Assert.AreEqual(2, inner.AttemptCount);
        }
        finally { Object.DestroyImmediate(host); }
    }

    [TestCase(true)]
    [TestCase(false)]
    public void ElevatorExitOpensTheSignWindowAndAsksMultiSetOnlyWhenOnline(bool online)
    {
        var host = new GameObject("fake");
        try
        {
            var inner = host.AddComponent<RunnerFakeLocalizer>();
            inner.DeferAnswer = true;
            var first = new SignFirstLocalizer(inner, IndoorSignPoseTests.ValidatedHere(out var sighting, out _));
            var localized = 0;
            first.Localized += _ => localized++;
            first.Authenticate();
            first.LocalizeElevatorExit(online);
            Assert.AreEqual(online ? 1 : 0, inner.AttemptCount, "online asks MultiSet at once; offline never does");
            first.Tick(SignFirstLocalizer.HoldS * 10f);
            Assert.AreEqual(online ? 1 : 0, inner.AttemptCount, "the sign window has no hold expiry");
            Assert.AreEqual(IndoorSignPoseStatus.Ok, first.ObservePose(sighting));
            Assert.AreEqual(1, localized, "a sign pose answers the exit request");
            Assert.IsTrue(first.FromSigns);
        }
        finally { Object.DestroyImmediate(host); }
    }
}
