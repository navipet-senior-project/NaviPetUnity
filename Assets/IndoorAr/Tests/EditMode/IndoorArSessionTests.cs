using IndoorAr;
using NUnit.Framework;
using UnityEngine;

public class IndoorArSessionTests
{
    const string MapCode = "MSET_XTBY7AM7ZK77";

    static IndoorArRequest Vec119(string frame = "multiset-mapset", string mapCode = MapCode) =>
        new IndoorArRequest
        {
            schemaVersion = 1, room = "119", doorKey = "VEC119", floor = "1",
            position = new IndoorArVector3 { x = -5.7651f, y = -1.8186f, z = 22.6689f },
            headingDeg = 185.36f, mapCode = mapCode, frame = frame,
        };

    static IndoorArSession Localizing(out int localizeRequests)
    {
        var session = new IndoorArSession(Vec119(), MapCode);
        var count = 0;
        session.LocalizeRequested += () => count++;
        session.OnArSupport(true);
        session.OnAuthenticated();
        localizeRequests = count;
        return session;
    }

    [TestCase("unity-world", MapCode)]
    [TestCase("multiset-mapset", "MSET_OTHER")]
    public void WrongFrameOrMapIsMapMismatch(string frame, string mapCode)
    {
        var session = new IndoorArSession(Vec119(frame, mapCode), MapCode);
        Assert.AreEqual(IndoorArState.Done, session.State);
        Assert.AreEqual(
            "{\"status\":\"error\",\"errorCode\":\"MAP_MISMATCH\",\"localizationQueries\":0,\"durationMs\":0}",
            session.ResultJson);
    }

    [Test]
    public void UnsupportedDeviceIsArcoreUnsupported()
    {
        var session = new IndoorArSession(Vec119(), MapCode);
        session.OnArSupport(false);
        StringAssert.Contains("\"errorCode\":\"ARCORE_UNSUPPORTED\"", session.ResultJson);
    }

    [TestCase(false, "MULTISET_AUTH")]
    [TestCase(true, "NETWORK")]
    public void AuthFailureIsReported(bool offline, string code)
    {
        var session = new IndoorArSession(Vec119(), MapCode);
        session.OnArSupport(true);
        Assert.AreEqual(IndoorArState.Auth, session.State);
        session.OnAuthFailed(offline);
        StringAssert.Contains($"\"errorCode\":\"{code}\"", session.ResultJson);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void StartupTimeoutReportsNetworkAndIgnoresLateAuthentication(bool auth)
    {
        var session = new IndoorArSession(Vec119(), MapCode);
        if (auth) session.OnArSupport(true);
        session.Tick(19f);
        Assert.AreEqual(auth ? IndoorArState.Auth : IndoorArState.Init, session.State);
        session.Tick(1f);
        Assert.AreEqual(IndoorArState.Done, session.State);
        var code = auth ? "MULTISET_AUTH" : "NETWORK";
        Assert.AreEqual($"{{\"status\":\"error\",\"errorCode\":\"{code}\",\"localizationQueries\":0,\"durationMs\":20000}}", session.ResultJson);
        session.OnArSupport(true);
        session.OnAuthenticated();
        Assert.AreEqual(IndoorArState.Done, session.State);
    }

    [Test]
    public void AuthenticationGetsItsOwnTimeoutBudget()
    {
        var session = new IndoorArSession(Vec119(), MapCode);
        session.Tick(19f);
        session.OnArSupport(true);
        session.Tick(19f);
        Assert.AreEqual(IndoorArState.Auth, session.State);
        session.Tick(1f);
        StringAssert.Contains("\"errorCode\":\"MULTISET_AUTH\"", session.ResultJson);
    }

    [Test]
    public void AuthStartsLocalizingAndCountsAttempts()
    {
        var session = Localizing(out var requests);
        Assert.AreEqual(IndoorArState.Localizing, session.State);
        Assert.AreEqual(1, requests);
        session.OnAttemptStarted();
        session.OnAttemptStarted();
        Assert.AreEqual(2, session.Queries);
    }

    [Test]
    public void TimeoutRetriesOnceThenFailsInsideArAndStartsOver()
    {
        var session = new IndoorArSession(Vec119(), MapCode);
        var requests = 0;
        var retrying = 0;
        var stopped = 0;
        session.LocalizeRequested += () => requests++;
        session.Retrying += () => retrying++;
        session.FallbackStopped += () => stopped++;
        session.OnArSupport(true);
        session.OnAuthenticated();
        session.OnAttemptStarted();

        session.Tick(IndoorArSession.LocalizeTimeoutS);
        Assert.AreEqual(IndoorArState.Localizing, session.State);
        Assert.AreEqual(2, requests);
        Assert.IsFalse(session.LocalizationFailed);

        session.Tick(IndoorArSession.LocalizeTimeoutS);
        Assert.IsTrue(session.LocalizationFailed);
        Assert.AreEqual(IndoorArState.Localizing, session.State, "the failure stays in AR");
        Assert.IsNull(session.ResultJson, "nothing goes to the host");
        Assert.AreEqual(3, requests, "the next attempt pair starts by itself");
        Assert.AreEqual((1, 0), (retrying, stopped));
        Assert.AreEqual(IndoorHudState.NotFound, LiveDoorHud.Compose(session, Vector3.zero, Vector3.forward, 0f).State);

        session.Tick(IndoorArSession.LocalizeTimeoutS);
        Assert.AreEqual(4, requests, "the new pair keeps its one retry");
        session.Tick(IndoorArSession.LocalizeTimeoutS);
        Assert.AreEqual((5, 2), (requests, retrying));
        Assert.IsNull(session.ResultJson);

        session.OnLocalized();
        Assert.IsFalse(session.LocalizationFailed);
        Assert.AreEqual(IndoorArState.Pinned, session.State);
    }

    [Test]
    public void ExitFromTheFailureCardIsTheOnlyResultAndItIsCancelled()
    {
        var session = Localizing(out _);
        session.Tick(IndoorArSession.LocalizeTimeoutS);
        session.Tick(IndoorArSession.LocalizeTimeoutS);
        Assert.IsTrue(session.LocalizationFailed);
        session.Tick(600f);
        Assert.IsNull(session.ResultJson);

        session.Cancel();
        Assert.AreEqual(IndoorArState.Done, session.State);
        StringAssert.StartsWith("{\"status\":\"cancelled\"", session.ResultJson);
    }

    [Test]
    public void NoPoseAnswerSpendsTheOneRetrySoonInsteadOfAtTheTimeout()
    {
        var session = new IndoorArSession(Vec119(), MapCode);
        var requests = 0;
        session.LocalizeRequested += () => requests++;
        session.OnArSupport(true);
        session.OnAuthenticated();
        session.OnAttemptStarted();
        session.Tick(1f);
        session.OnNotLocalized();

        session.Tick(IndoorArSession.NoPoseRetryS - 0.1f);
        Assert.AreEqual(1, requests, "the retry waits for a new view");
        session.Tick(0.2f);
        Assert.AreEqual(2, requests);

        session.OnNotLocalized();
        session.Tick(IndoorArSession.NoPoseRetryS);
        Assert.AreEqual(2, requests, "the attempt budget is unchanged");
        Assert.AreEqual(IndoorArState.Localizing, session.State);
        session.Tick(IndoorArSession.LocalizeTimeoutS);
        Assert.IsTrue(session.LocalizationFailed);
    }

    [Test]
    public void LateNoPoseUsesExistingTimeoutForTheOneRetry()
    {
        var session = new IndoorArSession(Vec119(), MapCode);
        var requests = 0;
        session.LocalizeRequested += () => requests++;
        session.OnArSupport(true);
        session.OnAuthenticated();
        session.Tick(IndoorArSession.LocalizeTimeoutS - 1f);
        session.OnNotLocalized();
        session.Tick(0.9f);
        Assert.AreEqual(1, requests);
        session.Tick(0.1f);
        Assert.AreEqual(2, requests);
        session.Tick(IndoorArSession.NoPoseRetryS);
        Assert.AreEqual(2, requests);
    }

    [Test]
    public void SignRecoveryOutlivesVpsBudgetWithoutRetryingFallback()
    {
        var session = new IndoorArSession(Vec119(), MapCode, allowSignRecovery: true);
        var requests = 0;
        var stopped = 0;
        session.LocalizeRequested += () => requests++;
        session.FallbackStopped += () => stopped++;
        session.OnArSupport(true);
        session.OnAuthenticated();
        session.Tick(IndoorArSession.LocalizeTimeoutS);
        session.Tick(IndoorArSession.LocalizeTimeoutS);
        Assert.IsTrue(session.FallbackExpired);
        Assert.AreEqual(1, stopped);
        Assert.AreEqual(IndoorArState.Localizing, session.State);
        Assert.IsNull(session.ResultJson);
        session.OnNotLocalized();
        session.OnSignConfirmed(Sign120);
        session.OnSignInView();
        session.Tick(300f);
        Assert.AreEqual(2, requests);
        Assert.AreEqual(1, stopped);
        Assert.AreSame(Sign120, session.SignRoom);
        session.OnLocalized();
        Assert.AreEqual(IndoorArState.Pinned, session.State);
        session.Cancel();
        Assert.AreEqual(2, stopped);
        StringAssert.Contains("\"status\":\"cancelled\"", session.ResultJson);
        session.OnLocalized();
        Assert.AreEqual(IndoorArState.Done, session.State);
    }

    [TestCase("auth")]
    [TestCase("cancel")]
    [TestCase("arrival")]
    [TestCase("unavailable")]
    public void EveryTerminalTransitionStopsFallback(string terminal)
    {
        var session = new IndoorArSession(Vec119(), MapCode);
        var stopped = 0;
        session.FallbackStopped += () => stopped++;
        session.OnArSupport(true);
        if (terminal == "auth") session.OnAuthFailed(false);
        else
        {
            session.OnAuthenticated();
            switch (terminal)
            {
                case "cancel": session.Cancel(); break;
                case "arrival":
                    session.OnLocalized();
                    session.ImHere(Vector3.zero);
                    session.ConfirmArrival();
                    break;
                case "unavailable": session.OnStepFreeUnverified(); break;
            }
        }
        Assert.AreEqual(IndoorArState.Done, session.State);
        Assert.AreEqual(1, stopped);
    }

    [Test]
    public void TrackingLossGoesBackToLocalizingWithAFreshRetry()
    {
        var session = new IndoorArSession(Vec119(), MapCode);
        var requests = 0;
        session.LocalizeRequested += () => requests++;
        session.OnArSupport(true);
        session.OnAuthenticated();
        session.Tick(IndoorArSession.LocalizeTimeoutS);
        session.OnLocalized();
        Assert.AreEqual(IndoorArState.Pinned, session.State);

        session.OnTrackingLost();
        Assert.AreEqual(IndoorArState.Localizing, session.State);
        Assert.IsTrue(session.WasPinned);
        Assert.AreEqual(3, requests);
        session.Tick(IndoorArSession.LocalizeTimeoutS);
        Assert.AreEqual(IndoorArState.Localizing, session.State, "retry budget resets after tracking loss");
    }

    [Test]
    public void ImHereReportsHorizontalDistanceOnlyWhenPinned()
    {
        var session = Localizing(out _);
        var camera = new Vector3(-5.7651f + 3f, 10f, 22.6689f + 4f);
        session.ImHere(camera);
        Assert.AreEqual(IndoorArState.Localizing, session.State, "ignored before the pin shows");

        session.OnLocalized();
        session.Tick(1.5f);
        session.ImHere(camera);
        Assert.AreEqual(IndoorArState.Arrived, session.State);
        Assert.IsNull(session.ResultJson);
        session.ConfirmArrival();
        Assert.AreEqual(
            "{\"status\":\"arrived\",\"checkDistanceM\":5,\"localizationQueries\":0,\"durationMs\":1500}",
            session.ResultJson);
    }

    [Test]
    public void ArrivalUsesLatestLocalizationConfidence()
    {
        var session = Localizing(out _);
        session.OnLocalized(0.2f);
        session.OnTrackingLost();
        session.OnLocalized(0.73f);
        session.ImHere(new Vector3(-5.7651f, 0f, 22.6689f));
        session.ConfirmArrival();
        StringAssert.Contains("\"confidence\":0.73,", session.ResultJson);
    }

    [Test]
    public void FailedScanRetriesAndLocalizeOnlyCannotArrive()
    {
        var request = new IndoorArRequest { schemaVersion = 1, mode = "localize", mapCode = MapCode, frame = IndoorArContract.Frame };
        var session = new IndoorArSession(request, MapCode);
        int attempts = 0;
        session.LocalizeRequested += () => attempts++;
        session.OnArSupport(true);
        session.OnAuthenticated();
        session.Tick(IndoorArSession.LocalizeTimeoutS);
        session.Tick(IndoorArSession.LocalizeTimeoutS);
        Assert.IsTrue(session.LocalizationFailed);
        Assert.AreEqual(3, attempts);
        session.OnLocalized();
        session.ImHere(Vector3.zero);
        Assert.AreEqual(IndoorArState.Pinned, session.State);
        var view = LiveDoorHud.Compose(session, Vector3.zero, Vector3.forward, 10f);
        Assert.AreEqual(IndoorHudState.Localized, view.State);
        Assert.IsTrue(view.LocalizeOnly);
        session.Cancel();
        StringAssert.Contains("cancelled", session.ResultJson);
    }

    [Test]
    public void AttemptCanCountWithoutALocalizationResponse()
    {
        var session = Localizing(out _);
        session.OnAttemptStarted(); // capture/blur/offline checks may prevent a real VPS call
        Assert.AreEqual(1, session.Queries);
        session.Cancel();
        StringAssert.Contains("\"localizationQueries\":1,", session.ResultJson);
    }

    [Test]
    public void HorizontalDistanceIgnoresHeight()
    {
        var session = new IndoorArSession(Vec119(), MapCode);
        Assert.AreEqual(0f, session.HorizontalDistance(new Vector3(-5.7651f, 50f, 22.6689f)), 1e-4f);
    }

    [Test]
    public void FloorEvidenceNeverUsesDestinationOrUnknownHeight()
    {
        var session = new IndoorArSession(Vec119(), MapCode);
        Assert.AreEqual(0, session.CurrentFloor(2.2f, new[] { (1, -2f), (2, 2.2f) }), "destination floor 1 is not inferred from height");
        Assert.AreEqual(0, session.CurrentFloor(20f, new[] { (1, -2f), (2, 2.2f) }), "out-of-range height is unknown");
        Assert.IsFalse(session.IsWrongFloor(0));
        Assert.IsTrue(session.IsWrongFloor(2));
    }

    [Test]
    public void CancelWorksInAnyStateAndOnlyOnce()
    {
        var session = Localizing(out _);
        session.Tick(0.25f);
        session.Cancel();
        session.Cancel();
        session.OnLocalized();
        Assert.AreEqual(IndoorArState.Done, session.State);
        Assert.AreEqual(
            "{\"status\":\"cancelled\",\"localizationQueries\":0,\"durationMs\":250}",
            session.ResultJson);
    }

    static readonly IndoorRoomLandmark Sign120 = new IndoorRoomLandmark("VEC120", "VEC", "floor_1");

    [Test]
    public void AConfirmedSignFloorOverridesTheCameraHeight()
    {
        var session = Localizing(out _);
        var upstairsHeight = 4f;
        Assert.AreEqual(2, session.CurrentFloor(upstairsHeight, new[] { (1, -2f), (2, 2.2f) }));
        session.OnSignConfirmed(Sign120);
        Assert.AreEqual(1, session.CurrentFloor(upstairsHeight, new[] { (1, -2f), (2, 2.2f) }), "confirmed sign wins over height");
        session.OnSignConfirmed(new IndoorRoomLandmark("VEC215", "VEC", "floor_2"));
        Assert.IsTrue(session.IsWrongFloor(session.CurrentFloor(0f, new[] { (1, -2f), (2, 2.2f) })), "sign floor is current-floor evidence");
        Assert.AreEqual(2, new IndoorRoomLandmark("VEC215", "VEC", "floor_2").Floor);
        Assert.AreEqual(0, new IndoorRoomLandmark("VEC1", "VEC", "lobby").Floor);
    }

    [Test]
    public void OverlappingEyeHeightBandsCannotAcceptAPoseOrChangeTheTrackedFloor()
    {
        var floors = new[] { (1, -2f), (3, 3f), (2, 2.2f) };
        var session = Localizing(out _);
        const float overlap = 4.3f;
        Assert.AreEqual(0, session.CurrentFloor(overlap, floors));
        Assert.IsTrue(session.PoseConflictsWithSign(overlap, floors));
        session.OnSignConfirmed(Sign120);
        session.OnLocalized();
        session.OnTrackedPose(0f, floors);
        session.OnTrackedPose(overlap, floors);
        Assert.AreSame(Sign120, session.FloorSign);
        session.OnTrackedPose(5f, floors);
        Assert.IsNull(session.FloorSign);
        Assert.AreEqual(3, session.CurrentFloor(5f, floors));
    }

    [Test]
    public void TrackedWalkToAnotherFloorSupersedesTheLastSignUntilASignIsReadAgain()
    {
        const float floor1 = 0f, floor2 = 4f, between = 2f;
        var session = Localizing(out _);
        session.OnSignConfirmed(Sign120);
        session.OnTrackedPose(floor2, new[] { (1, -2f), (2, 2.2f) });
        Assert.AreSame(Sign120, session.FloorSign, "no accepted pose yet: height is not tracked motion");

        session.OnLocalized();
        session.OnTrackedPose(floor1, new[] { (1, -2f), (2, 2.2f) });
        session.OnTrackedPose(between, new[] { (1, -2f), (2, 2.2f) });
        session.OnTrackedPose(20f, new[] { (1, -2f), (2, 2.2f) });
        Assert.AreSame(Sign120, session.FloorSign, "between or outside floors changes nothing");
        session.OnTrackedPose(floor2, new[] { (1, -2f), (2, 2.2f) });
        Assert.IsNull(session.FloorSign, "tracked ascent supersedes the floor-1 sign");
        Assert.AreSame(Sign120, session.SignRoom, "the sign that was read is still shown");
        Assert.AreEqual(2, session.CurrentFloor(floor2, new[] { (1, -2f), (2, 2.2f) }));
        Assert.IsFalse(session.PoseConflictsWithSign(floor2, new[] { (1, -2f), (2, 2.2f) }));

        session.OnSignConfirmed(Sign120);
        Assert.AreEqual(1, session.CurrentFloor(floor2, new[] { (1, -2f), (2, 2.2f) }), "a fresh sign wins again");
        Assert.IsTrue(session.PoseConflictsWithSign(floor2, new[] { (1, -2f), (2, 2.2f) }));

        // Tracked floor is 2. Tracking loss breaks continuity: the first height after the next pose is a new baseline.
        session.OnTrackingLost();
        session.OnTrackedPose(floor1, new[] { (1, -2f), (2, 2.2f) });
        session.OnLocalized();
        session.OnTrackedPose(floor1, new[] { (1, -2f), (2, 2.2f) });
        Assert.AreSame(Sign120, session.FloorSign, "a jump across a tracking gap is not a tracked walk");
    }

    [TestCase(1, 2)]
    [TestCase(2, 1)]
    public void FreshMatchingSignSurvivesTheNextTrackedFloorSample(int from, int to)
    {
        var session = Localizing(out _);
        var original = new IndoorRoomLandmark("original", "VEC", "floor_" + from);
        var fresh = new IndoorRoomLandmark("fresh", "VEC", "floor_" + to);
        session.OnSignConfirmed(original);
        session.OnLocalized();
        session.OnTrackedPose(from == 1 ? 0f : 4f, new[] { (1, -2f), (2, 2.2f) });
        session.OnSignConfirmed(fresh);
        session.OnTrackedPose(to == 1 ? 0f : 4f, new[] { (1, -2f), (2, 2.2f) });
        Assert.AreSame(fresh, session.FloorSign);
        session.OnTrackingLost();
        Assert.IsTrue(session.PoseConflictsWithSign(from == 1 ? 0f : 4f, new[] { (1, -2f), (2, 2.2f) }));
        Assert.IsFalse(session.PoseConflictsWithSign(to == 1 ? 0f : 4f, new[] { (1, -2f), (2, 2.2f) }));
    }

    [Test]
    public void MultiSetPoseConflictRetriesAndAgreeingPoseIsAccepted()
    {
        var session = Localizing(out _);
        var retries = 0;
        session.LocalizeRequested += () => retries++;
        session.OnSignConfirmed(new IndoorRoomLandmark("VEC215", "VEC", "floor_2"));
        Assert.IsTrue(session.PoseConflictsWithSign(6.5f, new[] { (1, -2f), (2, 2.2f) }), "floor-3-height pose conflicts with floor-2 sign");
        session.OnNotLocalized();
        session.OnSignInView();
        Assert.AreEqual(1, retries);
        Assert.IsFalse(session.WasPinned);

        var agreeing = Localizing(out _);
        agreeing.OnSignConfirmed(new IndoorRoomLandmark("VEC215", "VEC", "floor_2"));
        Assert.IsFalse(agreeing.PoseConflictsWithSign(4f, new[] { (1, -2f), (2, 2.2f) }));
        agreeing.OnLocalized();
        Assert.IsTrue(agreeing.WasPinned);
    }

    [Test]
    public void UnsupportedSignAndUnmappedPoseCannotEstablishRouteFloor()
    {
        var session = Localizing(out _);
        Assert.AreEqual(0, session.CurrentFloor(6.5f, new[] { (1, -2f), (2, 2.2f) }));
        Assert.IsTrue(session.PoseConflictsWithSign(6.5f, new[] { (1, -2f), (2, 2.2f) }), "a pose resolving above supported floors is rejected even without a sign");
        Assert.AreEqual(0, session.CurrentFloor(-5f, new[] { (1, -2f), (2, 2.2f) }));
        Assert.IsTrue(session.PoseConflictsWithSign(-5f, new[] { (1, -2f), (2, 2.2f) }), "a pose below Floor 1 is rejected");
        var inBand = Localizing(out _);
        Assert.IsFalse(inBand.PoseConflictsWithSign(-0.4f, new[] { (1, -2f), (2, 2.2f) }), "a pose in Floor 1's eye-height band is accepted");
        inBand.OnLocalized();
        Assert.IsTrue(inBand.WasPinned);
        session.OnSignConfirmed(new IndoorRoomLandmark("VEC999", "VEC", "floor_3"));
        Assert.AreEqual(0, session.CurrentFloor(0f, new[] { (1, -2f), (2, 2.2f) }));
        Assert.IsTrue(session.PoseConflictsWithSign(0f, new[] { (1, -2f), (2, 2.2f) }));
    }

    [Test]
    public void StepFreeWithoutEvidenceReturnsUnavailableAndNoHudRoute()
    {
        var request = Vec119();
        request.stepFree = true;
        request.floor = "2";
        var session = new IndoorArSession(request, MapCode);
        session.OnArSupport(true);
        session.OnAuthenticated();
        session.OnLocalized();
        session.OnSignConfirmed(Sign120);
        session.OnStepFreeUnverified();
        StringAssert.Contains("\"status\":\"unavailable\"", session.ResultJson);
        StringAssert.Contains("\"errorCode\":\"STEP_FREE_UNVERIFIED\"", session.ResultJson);
        var view = LiveDoorHud.Compose(session, Vector3.zero, Vector3.forward, 2f);
        Assert.IsFalse(view.FollowingRoute);
        Assert.AreEqual(IndoorHudState.NotFound, view.State);
        Assert.AreEqual("A step-free route to this destination cannot be confirmed.", view.DetailOverride);
    }


    [TestCase("VEC119", "floor_1", true)]
    [TestCase("VEC119", "floor_2", false)]
    [TestCase("VEC120", "floor_1", false)]
    public void OnlyMatchingDestinationSignStopsNavigation(string room, string floor, bool arrived)
    {
        var session = Localizing(out _);
        session.OnSignConfirmed(new IndoorRoomLandmark(room, "VEC", floor));
        var view = LiveDoorHud.Compose(session, Vector3.zero, Vector3.forward, 0f);
        Assert.AreEqual(arrived ? IndoorHudState.Arrived : IndoorHudState.Scanning, view.State);
        Assert.AreEqual(session.SignRoom.Floor, view.CurrentFloor);
        Assert.IsFalse(view.FollowingRoute);
        Assert.IsFalse(session.WasPinned);
        if (arrived)
        {
            Assert.AreEqual("Found the VEC 119 sign · Floor 1", view.DetailOverride);
            session.ConfirmArrival();
            StringAssert.Contains("\"status\":\"arrived\"", session.ResultJson);
            StringAssert.Contains("\"signRoom\":\"VEC119\"", session.ResultJson);
        }
    }

    [Test]
    public void SignArrivalOmitsDistanceOnlyForHostsThatSentTheCapability()
    {
        var capable = Vec119();
        capable.capabilities = new[] { IndoorArContract.SignArrivalCapability };
        var session = new IndoorArSession(capable, MapCode);
        session.OnArSupport(true);
        session.OnAuthenticated();
        session.OnSignConfirmed(new IndoorRoomLandmark("VEC119", "VEC", "floor_1"));
        session.ConfirmArrival();
        Assert.AreEqual(
            "{\"status\":\"arrived\",\"localizationQueries\":0,\"durationMs\":0,\"signRoom\":\"VEC119\"}",
            session.ResultJson);

        var legacy = Localizing(out _);
        legacy.OnSignConfirmed(new IndoorRoomLandmark("VEC119", "VEC", "floor_1"));
        legacy.ConfirmArrival();
        StringAssert.Contains("\"checkDistanceM\":0,", legacy.ResultJson, "legacy hosts still require the field");
        StringAssert.Contains("\"signRoom\":\"VEC119\"", legacy.ResultJson);

        var other = Vec119();
        other.capabilities = new[] { "somethingElse" };
        Assert.IsFalse(other.SupportsSignArrival);
    }

    [Test]
    public void CapableHostStillGetsTheMeasuredDistanceForManualArrival()
    {
        var request = Vec119();
        request.capabilities = new[] { IndoorArContract.SignArrivalCapability };
        var session = new IndoorArSession(request, MapCode);
        session.OnArSupport(true);
        session.OnAuthenticated();
        session.OnLocalized();
        session.Tick(1.5f);
        session.ImHere(new Vector3(-5.7651f + 3f, 10f, 22.6689f + 4f));
        session.ConfirmArrival();
        StringAssert.Contains("\"checkDistanceM\":5", session.ResultJson);
    }

    [Test]
    public void ConfirmedSignIsReportedButNeverPins()
    {
        var session = Localizing(out _);
        session.OnSignConfirmed(Sign120);
        session.OnSignInView();
        Assert.AreEqual(IndoorArState.Localizing, session.State, "room identity is not a pose");
        Assert.IsFalse(session.WasPinned);
        session.Cancel();
        Assert.AreEqual(
            "{\"status\":\"cancelled\",\"localizationQueries\":0,\"durationMs\":0,\"signRoom\":\"VEC120\"}",
            session.ResultJson);
        session.OnSignConfirmed(new IndoorRoomLandmark("VEC119", "VEC", "floor_1"));
        StringAssert.Contains("VEC120", session.ResultJson, "a finished result does not change");
    }

    [Test]
    public void SignInViewSpendsTheRetryEarlyOnlyAfterANoPoseAnswer()
    {
        var session = new IndoorArSession(Vec119(), MapCode);
        var requests = 0;
        session.LocalizeRequested += () => requests++;
        session.OnArSupport(true);
        session.OnAuthenticated();
        session.OnAttemptStarted();
        session.OnSignConfirmed(Sign120);
        session.OnSignInView();
        Assert.AreEqual(1, requests, "no early retry while the attempt is still open");

        session.OnNotLocalized();
        session.OnSignInView();
        Assert.AreEqual(2, requests);
        session.OnNotLocalized();
        session.OnSignInView();
        Assert.AreEqual(2, requests, "one retry per localizing pass");

        session.Tick(IndoorArSession.LocalizeTimeoutS);
        Assert.IsTrue(session.LocalizationFailed, "the attempt budget is unchanged");
        Assert.AreEqual(3, requests);
        session.Cancel();
        StringAssert.StartsWith("{\"status\":\"cancelled\"", session.ResultJson);
        StringAssert.EndsWith(",\"signRoom\":\"VEC120\"}", session.ResultJson);
    }

    [Test]
    public void ResultHasNoSignRoomWithoutASign()
    {
        var session = Localizing(out _);
        session.OnNotLocalized();
        session.OnSignInView();
        session.Cancel();
        StringAssert.DoesNotContain("signRoom", session.ResultJson);
    }

    [Test]
    public void UnknownGapPoseIsRejectedWithOrWithoutSignEvidence()
    {
        var session = Localizing(out _);
        Assert.AreEqual(0, session.PoseFloor(1f, new[] { (1, -2f), (2, 2.3f) }));
        Assert.IsTrue(session.PoseConflictsWithSign(1f, new[] { (1, -2f), (2, 2.3f) }), "gap remains unsupported without a sign");
        session.OnSignConfirmed(Sign120);
        Assert.IsTrue(session.PoseConflictsWithSign(1f, new[] { (1, -2f), (2, 2.3f) }), "a sign cannot make an unknown pose acceptable");
        Assert.IsFalse(session.PoseConflictsWithSign(-0.5f, new[] { (1, -2f), (2, 2.3f) }), "a supported floor-1 pose remains acceptable");
    }

    // ---- floor fusion: hints on every request, first fix, rejection ----

    // Floor-level Y of the VEC walk grid (Resources/IndoorWalkGrid.json), rounded.
    static readonly (int Floor, float Y)[] VecFloors = { (1, -2f), (2, 2.08f), (3, 6.03f), (4, 9.97f), (5, 14.31f) };
    static float CameraOn(int floor) => VecFloors[floor - 1].Y + 1.5f;
    static readonly Vector3 DoorAt = new Vector3(-5.8f, 2.1f, 22.7f);
    double _clock;

    sealed class Fixture
    {
        public IndoorArSession Session;
        public int Requests;
    }

    Fixture Started(float firstFixWaitS = 0f)
    {
        _clock = 0;
        var f = new Fixture();
        f.Session = new IndoorArSession(Vec119(), MapCode, firstFixWaitS: firstFixWaitS) { PressureClock = () => _clock };
        f.Session.LocalizeRequested += () => f.Requests++;
        f.Session.OnArSupport(true);
        f.Session.OnAuthenticated();
        return f;
    }

    // Pressure at 1 Hz with a small wobble, on the session's clock.
    void Pressure(IndoorArSession s, float hpa, float seconds)
    {
        for (var end = _clock + seconds; _clock < end; _clock += 1)
            s.OnPressure(hpa + ((int)_clock % 2 == 0 ? 0.01f : -0.01f), _clock);
    }

    static (int Floor, Vector3? Position) Hint(IndoorArSession s) => (s.HintFloor(null, out var at), at);

    static void Pin(IndoorArSession s, int floor)
    {
        s.OnAttemptStarted();
        s.OnLocalized();
        s.OnTrackedPose(CameraOn(floor), VecFloors);
    }

    static void Relocalize(IndoorArSession s)
    {
        s.OnTrackingLost();
        Assert.AreEqual(IndoorArState.Localizing, s.State);
    }

    [TestCase(1)]
    [TestCase(2)]
    [TestCase(3)]
    [TestCase(4)]
    [TestCase(5)]
    public void DirectorySignHintsFloorAndPositionOnFirstRequestAndRelocalization(int floor)
    {
        var f = Started();
        Pressure(f.Session, 0f, 15f);
        f.Session.OnSignConfirmed(new IndoorRoomLandmark($"VEC{floor}20", "VEC", $"floor_{floor}", DoorAt));
        Assert.AreEqual((floor, (Vector3?)DoorAt), Hint(f.Session), "first request");
        Pin(f.Session, floor);
        Pressure(f.Session, 0f, 30f);
        Relocalize(f.Session);
        Assert.AreEqual((floor, (Vector3?)DoorAt), Hint(f.Session), "relocalization");
    }

    [TestCase(1)]
    [TestCase(3)]
    [TestCase(5)]
    public void OtherRoomSignHintsTheFloorOnlyOnFirstRequestAndRelocalization(int floor)
    {
        var f = Started();
        Pressure(f.Session, 0f, 15f);
        f.Session.OnSignFloor(floor);
        Assert.AreEqual((floor, (Vector3?)null), Hint(f.Session));
        Pin(f.Session, floor);
        Relocalize(f.Session);
        Assert.AreEqual((floor, (Vector3?)null), Hint(f.Session));
    }

    [TestCase(1, -0.47f, 2)]
    [TestCase(2, -0.94f, 4)]
    [TestCase(3, -0.94f, 5)]
    [TestCase(5, 0.47f, 4)]
    [TestCase(4, 1.41f, 1)]
    public void BarometerFloorHintsTheBandOnRelocalization(int signFloor, float delta, int expected)
    {
        var f = Started();
        Pressure(f.Session, 0f, 15f);
        f.Session.OnSignFloor(signFloor, DoorAt);
        Pin(f.Session, signFloor);
        _clock += 30; // stairs: no tracked pose, no samples
        Pressure(f.Session, delta, 15f);
        Relocalize(f.Session);
        Assert.AreEqual((expected, (Vector3?)null), Hint(f.Session));
    }

    [Test]
    public void BarometerFloorFromAProvisionalFixHintsTheBand()
    {
        var f = Started();
        Pressure(f.Session, 0f, 15f);
        Assert.AreEqual((0, (Vector3?)null), Hint(f.Session), "no evidence: unhinted");
        Pin(f.Session, 3);
        Assert.IsTrue(f.Session.Fusion.Provisional);
        Relocalize(f.Session);
        Assert.AreEqual((3, (Vector3?)null), Hint(f.Session));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void UnsettledPressureWithoutAFreshSignIsUnhinted(bool hadSign)
    {
        var f = Started();
        Pressure(f.Session, 0f, 15f);
        if (hadSign) f.Session.OnSignFloor(3, DoorAt);
        Pin(f.Session, 3);
        for (var k = 0; k < 6; k++, _clock += 1) f.Session.OnPressure(-0.08f * k, _clock); // climbing
        Relocalize(f.Session);
        Assert.AreEqual((0, (Vector3?)null), Hint(f.Session));
        Assert.IsFalse(f.Session.PoseConflictsWithSign(CameraOn(4), VecFloors), "no veto mid-travel");
    }

    [Test]
    public void WorksWithoutHostFloorFields()
    {
        var f = Started();
        Assert.IsTrue(f.Session.PressureSamplingAllowed, "pressure is sampled on device without host evidence");
        Assert.AreEqual(0, f.Session.TrustedStartFloor);
        Assert.AreEqual(1, f.Requests);
    }

    [Test]
    public void FirstRequestWaitsForASignThenGoesOutHinted()
    {
        var f = Started(IndoorFloorFusion.FirstFixWaitS);
        Assert.AreEqual(0, f.Requests);
        Assert.IsTrue(f.Session.AwaitingSign);
        f.Session.Tick(2f);
        f.Session.OnSignFloor(4, DoorAt);
        Assert.AreEqual(1, f.Requests);
        Assert.IsFalse(f.Session.AwaitingSign);
        Assert.AreEqual((4, (Vector3?)DoorAt), Hint(f.Session));
    }

    [Test]
    public void FirstRequestGoesOutUnhintedAfterFiveSecondsAndItsFloorIsProvisional()
    {
        var f = Started(IndoorFloorFusion.FirstFixWaitS);
        Pressure(f.Session, 0f, 15f);
        f.Session.Tick(4.9f);
        Assert.AreEqual(0, f.Requests);
        f.Session.Tick(0.2f);
        Assert.AreEqual(1, f.Requests);
        Assert.AreEqual((0, (Vector3?)null), Hint(f.Session));
        Pin(f.Session, 2);
        Assert.IsTrue(f.Session.Fusion.Provisional);
        Assert.AreEqual(2, f.Session.CurrentFloor(CameraOn(2), VecFloors));
    }

    [Test]
    public void ASignOnTheProvisionalFloorConfirmsIt()
    {
        var f = Started();
        Pressure(f.Session, 0f, 15f);
        Pin(f.Session, 2);
        f.Session.OnSignFloor(2, DoorAt);
        Assert.IsFalse(f.Session.Fusion.Provisional);
        Assert.IsFalse(f.Session.PoseConflictsWithSign(CameraOn(2), VecFloors), "the held pose stays");
    }

    [Test]
    public void ASignOnAnotherFloorCorrectsTheProvisionalFixWithAHintedRelocalization()
    {
        var f = Started();
        Pressure(f.Session, 0f, 15f);
        Pin(f.Session, 2);
        f.Session.OnSignFloor(3, DoorAt);
        Assert.IsFalse(f.Session.Fusion.Provisional);
        Assert.IsTrue(f.Session.PoseConflictsWithSign(CameraOn(2), VecFloors), "the runner drops this pose");
        Relocalize(f.Session);
        Assert.AreEqual((3, (Vector3?)DoorAt), Hint(f.Session));
    }

    [Test]
    public void ContradictedPoseIsRejectedAndRetriedWithTheHint()
    {
        var f = Started();
        Pressure(f.Session, 0f, 15f);
        f.Session.OnSignFloor(5, DoorAt);
        f.Session.OnAttemptStarted();
        Assert.IsTrue(f.Session.PoseConflictsWithSign(CameraOn(3), VecFloors));
        f.Session.OnNotLocalized(); // what the runner does with a conflicting pose
        f.Session.Tick(IndoorArSession.NoPoseRetryS);
        Assert.AreEqual(2, f.Requests);
        Assert.AreEqual((5, (Vector3?)DoorAt), Hint(f.Session));
        Assert.IsFalse(f.Session.PoseConflictsWithSign(CameraOn(5), VecFloors));
    }

    [Test]
    public void SignExpiresAfterASettledChangeAndTheFloorBecomesSignPlusOffset()
    {
        var f = Started();
        Pressure(f.Session, 0f, 15f);
        f.Session.OnSignConfirmed(new IndoorRoomLandmark("VEC320", "VEC", "floor_3", DoorAt));
        Pin(f.Session, 3);
        _clock += 30;
        Pressure(f.Session, -0.47f, 15f);
        Assert.IsNull(f.Session.FloorSign);
        Assert.AreEqual(4, f.Session.CurrentFloor(CameraOn(3), VecFloors));
        Assert.IsTrue(f.Session.PoseConflictsWithSign(CameraOn(3), VecFloors));
        Assert.IsFalse(f.Session.PoseConflictsWithSign(CameraOn(4), VecFloors));
    }

    [Test]
    public void SignExpiresAfterTwentyMinutes()
    {
        var f = Started();
        Pressure(f.Session, 0f, 15f);
        f.Session.OnSignConfirmed(new IndoorRoomLandmark("VEC320", "VEC", "floor_3", DoorAt));
        Pin(f.Session, 3);
        Pressure(f.Session, 0f, IndoorFloorBarometer.MaxAnchorAgeS + 5f);
        Assert.IsNull(f.Session.FloorSign);
        Relocalize(f.Session);
        Assert.AreEqual((0, (Vector3?)null), Hint(f.Session), "anchor too old to compare");
    }
}
