using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using IndoorAr;
using MultiSet;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.TestTools;

public sealed class RunnerFakeLocalizer : MonoBehaviour, IIndoorArLocalizer
{
    public event Action Authenticated;
    public event Action<bool> AuthFailed;
    public event Action<int> AttemptStarted;
    public event Action<float?> Localized;
    public event Action<int> NotLocalized;
    public event Action<Transform, string, float?> CandidateLocalized;
    public Func<Transform, bool> CandidatePoseValidator { get; set; }
    public Func<MultiSetHint?> HintProvider { get; set; }
    public float? LastConfidence { get; set; }
    public bool FallbackAvailable { get; set; } = true;
    public string FallbackStatus => FallbackAvailable ? "available" : "unavailable";
    public int AbandonCalls { get; private set; }
    public int DropFallbackCalls { get; private set; }
    public int StopFallbackCalls { get; private set; }
    public int ElevatorExitCalls { get; private set; }
    public Transform MapSpace { get => _mapSpace ?? transform; set => _mapSpace = value; }
    Transform _mapSpace;
    public string MapCode => "MSET_XTBY7AM7ZK77";
    public int AuthenticationCalls { get; private set; }
    public int AttemptCount { get; private set; }
    public int LastAttemptId { get; private set; }
    public MultiSetHint? LastHint { get; private set; }
    public bool DeferAuth;
    public void Authenticate() { AuthenticationCalls++; if (!DeferAuth) Authenticated?.Invoke(); }
    public void CompleteAuth() => Authenticated?.Invoke();
    public void FailAuth(bool network) => AuthFailed?.Invoke(network);
    public bool Succeed = true;
    public bool DeferAnswer;
    public void Localize()
    {
        LastAttemptId = ++AttemptCount;
        LastHint = HintProvider?.Invoke();
        AttemptStarted?.Invoke(LastAttemptId);
        if (DeferAnswer) return;
        if (Succeed) CompleteLocalized(0.73f);
        else NotLocalized?.Invoke(LastAttemptId);
    }
    public void CompleteWithoutPose(int attemptId) => NotLocalized?.Invoke(attemptId);
    public void CompleteLocalized(float? confidence)
    {
        CandidateLocalized?.Invoke(MapSpace, "unavailable", confidence);
        Localized?.Invoke(confidence);
    }

    public void CompleteCandidate(Transform candidate, float? confidence)
    {
        LastConfidence = confidence;
        CandidateLocalized?.Invoke(candidate, "unavailable", confidence);
        if (CandidatePoseValidator?.Invoke(candidate) != true)
        {
            CompleteWithoutPose(LastAttemptId);
            return;
        }
        MapSpace.SetPositionAndRotation(candidate.position, candidate.rotation);
        Localized?.Invoke(confidence);
    }

    public void LocalizeElevatorExit()
    {
        ElevatorExitCalls++;
        Localize();
    }

    public void AbandonPending() => AbandonCalls++;
    public void DropQueuedFallback() => DropFallbackCalls++;
    public void StopFallback() => StopFallbackCalls++;
}

public class IndoorArRunnerTests
{
    const float SimulatedFrameS = 1f / 60f;

    static Vector3 ElevatorLobbyDirection => Quaternion.Euler(0f, IndoorMapFrame.YawDeg, 0f) * Vector3.right;

    GameObject _host;
    GameObject _pinPrefab;
    string _request;

    static object Call(object target, string name, params object[] args) => target.GetType().GetMethod(name,
        BindingFlags.Instance | BindingFlags.NonPublic).Invoke(target, args);
    // The arrow waits out the ribbon's hold, so settle it before checking that a visible ribbon carries the route.
    static void SettlePathHold(IndoorArRunner runner)
    {
        Field<IndoorHud>(runner, "_hud").AdvancePathVisibility(IndoorPathVisibility.HoldS + .01f);
        Call(runner, "UpdateHud");
    }

    // The floor path is drawn flat along the current leg and stops at the checked waypoint.
    static void AssertPath(IndoorArRunner runner, bool shown)
    {
        var path = Field<IndoorRoutePath>(runner, "_path");
        Assert.AreEqual(shown, path != null && path.Root.activeInHierarchy && path.Root.GetComponent<MeshRenderer>().enabled, "floor path");
        if (!shown) return;
        SettlePathHold(runner);
        Assert.IsFalse(ArrowVisible(runner), "no arrow beside the path");
    }

    // The ribbon carries guidance; without a visible ribbon the route itself is still planned.
    static void AssertGuiding(IndoorArRunner runner)
    {
        var path = Field<IndoorRoutePath>(runner, "_path");
        var visible = path?.RefreshVisibility(Field<Camera>(runner, "arCamera")) == true;
        var arrow = ArrowVisible(runner);
        Assert.IsTrue(visible || arrow || Plan(runner).Route != null, "route guidance remains");
        if (!visible) return;
        SettlePathHold(runner);
        Assert.IsFalse(ArrowVisible(runner), "no reminder arrow beside a visible ribbon");
    }

    static bool ArrowVisible(IndoorArRunner runner)
    {
        var arrow = Field<IndoorHud>(runner, "_hud").transform.Find("HUD Canvas/Safe area/Guide arrow");
        return arrow != null && arrow.gameObject.activeInHierarchy;
    }

    static IndoorRoutePlan Plan(IndoorArRunner runner) => Field<IndoorRoutePlan>(runner, "_plan");

    static T Field<T>(object target, string name) => (T)target.GetType().GetField(name,
        BindingFlags.Instance | BindingFlags.NonPublic).GetValue(target);

    static readonly MethodInfo SetArState =
        typeof(UnityEngine.XR.ARFoundation.ARSession).GetProperty("state").GetSetMethod(true);
    UnityEngine.XR.ARFoundation.ARSessionState _arState;

    [SetUp]
    public void SetUp()
    {
        // Queries wait for AR tracking, so tests start from a tracking session unless they set another state.
        _arState = UnityEngine.XR.ARFoundation.ARSession.state;
        SetArState.Invoke(null, new object[] { UnityEngine.XR.ARFoundation.ARSessionState.SessionTracking });
        _request = "{\"schemaVersion\":1,\"room\":\"119\",\"doorKey\":\"VEC119\",\"floor\":\"1\"," +
            "\"position\":{\"x\":-5.7651,\"y\":-1.8186,\"z\":22.6689},\"headingDeg\":185.36," +
            "\"mapCode\":\"MSET_XTBY7AM7ZK77\",\"frame\":\"multiset-mapset\"}";
        IndoorArBridge.EditorRequestJson = _request;
        _host = new GameObject("Runner test");
        _pinPrefab = new GameObject("Pin");
    }

    [TearDown]
    public void TearDown()
    {
        SetArState.Invoke(null, new object[] { _arState });
        IndoorArBridge.EditorRequestJson = _request;
        UnityEngine.Object.DestroyImmediate(_host);
        UnityEngine.Object.DestroyImmediate(_pinPrefab);
    }

    IndoorArRunner Runner(IndoorLocalizationMode mode = IndoorLocalizationMode.MultiSet)
    {
        var localizer = _host.AddComponent<RunnerFakeLocalizer>();
        var runner = _host.AddComponent<IndoorArRunner>();
        runner.Configure(localizer, _pinPrefab, _host.AddComponent<Camera>());
        runner.SetLocalizationMode(mode);
        return runner;
    }

    [Test]
    public void EachWarmLaunchStartsFreshPressureSampling()
    {
        var runner = Runner();
        var starts = 0;
        var stops = 0;
        runner.StartPressureSampling = () => starts++;
        runner.StopPressureSampling = () => stops++;
        ((IEnumerator)Call(runner, "Start")).MoveNext();
        Assert.AreEqual((1, 0), (starts, stops));

        IndoorArBridge.EditorRequestJson = _request.Replace("\"119\"", "\"120\"");
        Call(runner, "Update");
        Assert.AreEqual((2, 1), (starts, stops));
    }

    [TestCase(false)]
    [TestCase(true)]
    public void FloorOneHintRejectsFloorThreePoseUntilAValidFix(bool floorOneSignBeforeAnswer)
    {
        var runner = Runner();
        var diagnostics = new List<string>();
        runner.DiagnosticSink = diagnostics.Add;
        var localizer = _host.GetComponent<RunnerFakeLocalizer>();
        localizer.DeferAnswer = true;
        localizer.MapSpace = new GameObject("Map origin").transform;
        localizer.MapSpace.SetParent(_host.transform, false);
        var candidate = new GameObject("Candidate").transform;
        candidate.SetParent(_host.transform, false);
        var gridJson = Resources.Load<TextAsset>("IndoorWalkGrid").text;
        var floorOne = IndoorWalkGrid.ForFloor(gridJson, 1);
        var floorThree = IndoorWalkGrid.ForFloor(gridJson, 3);
        Field<Camera>(runner, "arCamera").transform.position = Vector3.up * (floorOne.FloorY + 1.5f);
        candidate.position = Vector3.up * (floorOne.FloorY - floorThree.FloorY);
        var mapBefore = localizer.MapSpace.position;
        ((IEnumerator)Call(runner, "Start")).MoveNext();
        var session = Field<IndoorArSession>(runner, "_session");
        session.OnArSupport(true);
        localizer.Authenticate();
        Assert.AreEqual(1, localizer.AttemptCount);
        Assert.AreEqual(floorOne.FloorY - .3f, localizer.LastHint?.MinY);
        if (floorOneSignBeforeAnswer) session.OnSignFloor(1);

        localizer.CompleteCandidate(candidate, .71f);
        Call(runner, "UpdateHud");

        Assert.AreEqual(IndoorArState.Localizing, session.State);
        Assert.IsFalse(session.WasPinned);
        Assert.AreEqual(mapBefore, localizer.MapSpace.position);
        Assert.IsNull(Plan(runner).Route);
        AssertPath(runner, false);
        CollectionAssert.DoesNotContain(Labels(runner), IndoorHudText.CurrentFloorLine(3));
        CollectionAssert.Contains(diagnostics, "[IndoorAr] start pose held floor=3 confidence=0.71");

        if (!floorOneSignBeforeAnswer) session.OnSignFloor(1);
        session.OnSignInView();
        Assert.AreEqual(2, localizer.AttemptCount);
        Assert.AreEqual(floorOne.FloorY - .3f, localizer.LastHint?.MinY);
        candidate.position = Vector3.zero;
        localizer.CompleteCandidate(candidate, .76f);
        Assert.AreEqual(IndoorArState.Pinned, session.State);
    }

    [Test]
    public void FirstMultiSetRequestWithoutFloorEvidenceHintsOnlyTheEntryHeight()
    {
        IndoorArBridge.EditorRequestJson = _request.Replace("\"floor\":\"1\"", "\"floor\":\"4\"");
        var (runner, session, localizer, candidate) = StartWithDeferredMultiSet();
        var entry = IndoorWalkGrid.ForFloor(Resources.Load<TextAsset>("IndoorWalkGrid").text, 1);

        Assert.AreEqual(0, session.EvidenceFloor);
        Assert.AreEqual(1, localizer.AttemptCount);
        Assert.AreEqual(entry.FloorY - .3f, localizer.LastHint?.MinY);
        Assert.AreEqual(entry.FloorY + 3.3f, localizer.LastHint?.MaxY);
        Assert.IsNull(localizer.LastHint?.Position);

        var camera = Field<Camera>(runner, "arCamera").transform;
        candidate.position = camera.position - Vector3.up * (entry.FloorY + 1.5f);
        localizer.CompleteCandidate(candidate, .8f);

        Assert.AreEqual(IndoorArState.Pinned, session.State);
        Call(runner, "Update");
        Assert.AreEqual(2, localizer.AttemptCount, "a validated entry-floor pose still gets the heading check");
    }

    [TestCase("sign")]
    [TestCase("barometer")]
    [TestCase("user")]
    public void FirstMultiSetRequestHintsTheKnownStartFloor(string source)
    {
        var runner = Runner();
        var localizer = _host.GetComponent<RunnerFakeLocalizer>();
        localizer.DeferAnswer = true;
        ((IEnumerator)Call(runner, "Start")).MoveNext();
        var session = Field<IndoorArSession>(runner, "_session");
        var grid = IndoorWalkGrid.ForFloor(Resources.Load<TextAsset>("IndoorWalkGrid").text, 4);
        var position = grid.CenterOf(0, 0);
        double now = 0;
        session.PressureClock = () => now;
        if (source == "sign") session.OnSignFloor(4, position);
        if (source == "user") session.Fusion.OnUserFloor(4, now);
        if (source == "barometer")
        {
            for (; now <= 10; now++) session.OnPressure(1000f, now);
            session.Fusion.OnPoseFix(4, now);
            Assert.AreEqual(4, session.SettledBarometerFloor);
        }

        session.OnArSupport(true);
        localizer.Authenticate();

        Assert.AreEqual(1, localizer.AttemptCount);
        Assert.AreEqual(grid.FloorY - .3f, localizer.LastHint?.MinY);
        Assert.AreEqual(grid.FloorY + 3.3f, localizer.LastHint?.MaxY);
        Assert.AreEqual(source == "sign" ? position : (Vector3?)null, localizer.LastHint?.Position);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void UnhintedStartCannotPinEvenIfItsFloorIsConfirmedInFlight(bool signDuringRequest)
    {
        var (_, session, localizer, candidate) = StartWithDeferredMultiSet();
        localizer.CompleteWithoutPose(localizer.LastAttemptId);
        session.Tick(IndoorArSession.NoPoseRetryS);
        Assert.AreEqual(2, localizer.AttemptCount);
        Assert.IsNull(localizer.LastHint);
        if (signDuringRequest) session.OnSignFloor(4);

        localizer.CompleteCandidate(candidate, .71f);
        Assert.AreEqual(IndoorArState.Localizing, session.State);
        Assert.IsFalse(session.WasPinned);
        Assert.AreEqual(Quaternion.identity, localizer.MapSpace.rotation);
    }

    [TestCase(1.9f, 19f, 4, true)]
    [TestCase(2.1f, 0f, 4, false)]
    [TestCase(0f, 21f, 4, false)]
    [TestCase(0f, 0f, 3, false)]
    public void UnhintedStartNeedsAHintedMatchOnTheSameFloor(float shift, float turn, int floor, bool pins)
    {
        var (runner, session, localizer, candidate) = StartWithDeferredMultiSet();
        var floors = Field<(int Floor, float Y)[]>(runner, "_floorHeights");
        var floorFourY = floors.Single(f => f.Floor == 4).Y;
        localizer.CompleteWithoutPose(localizer.LastAttemptId);
        session.Tick(IndoorArSession.NoPoseRetryS);
        Assert.IsNull(localizer.LastHint);
        localizer.CompleteCandidate(candidate, .71f);
        Assert.IsFalse(session.WasPinned);

        session.Tick(4f);
        Assert.AreEqual(3, localizer.AttemptCount);
        Assert.AreEqual(floorFourY - .3f, localizer.LastHint?.MinY);
        var camera = Field<Camera>(runner, "arCamera").transform;
        var candidateCamera = new Vector3(shift, floors.Single(f => f.Floor == floor).Y + 1.5f, 0f);
        candidate.rotation = Quaternion.Euler(0f, turn, 0f);
        candidate.position = camera.position - candidate.rotation * candidateCamera;

        localizer.CompleteCandidate(candidate, .76f);

        Assert.AreEqual(pins ? IndoorArState.Pinned : IndoorArState.Localizing, session.State);
        Assert.AreEqual(pins ? candidate.position : Vector3.zero, localizer.MapSpace.position);
    }

    [TestCase(.93f, 178f, 4, true)]
    [TestCase(.89f, 178f, 4, false)]
    [TestCase(.93f, 150f, 4, false)]
    [TestCase(.93f, 178f, 3, false)]
    public void HintedStartHeadingCheckRepinsOnlyAConfidentFlipOnTheSameFloor(float confidence, float turn, int floor, bool repins)
    {
        var (runner, session, localizer, candidate) = StartWithDeferredMultiSet(knownFloor: true);
        var diagnostics = new List<string>();
        runner.DiagnosticSink = diagnostics.Add;
        localizer.CompleteCandidate(candidate, .64f);
        Assert.AreEqual(IndoorArState.Pinned, session.State);
        Call(runner, "Update");
        Assert.AreEqual(2, localizer.AttemptCount);
        var floors = Field<(int Floor, float Y)[]>(runner, "_floorHeights");
        Assert.AreEqual(floors.Single(f => f.Floor == 4).Y - .3f, localizer.LastHint?.MinY);
        var camera = Field<Camera>(runner, "arCamera").transform;
        candidate.rotation = Quaternion.Euler(0f, turn, 0f);
        candidate.position = camera.position - candidate.rotation * new Vector3(1f, floors.Single(f => f.Floor == floor).Y + 1.5f, 0f);

        localizer.CompleteCandidate(candidate, confidence);

        Assert.AreEqual(IndoorArState.Pinned, session.State);
        Assert.AreEqual(repins ? candidate.rotation : Quaternion.identity, localizer.MapSpace.rotation);
        Assert.That(diagnostics, Has.Some.Contains($"source=MultiSet turnDeg={turn:0.0}"));
        Assert.That(diagnostics.Any(line => line.StartsWith("[IndoorAr] re-pin jump ")), Is.EqualTo(repins));
    }

    (IndoorArRunner Runner, IndoorArSession Session, RunnerFakeLocalizer Localizer, Transform Candidate)
        StartWithDeferredMultiSet(bool knownFloor = false)
    {
        var runner = Runner();
        runner.NetworkReachable = () => true;
        var localizer = _host.GetComponent<RunnerFakeLocalizer>();
        localizer.DeferAnswer = true;
        localizer.MapSpace = new GameObject("Map origin").transform;
        localizer.MapSpace.SetParent(_host.transform, false);
        var candidate = new GameObject("Candidate").transform;
        candidate.SetParent(_host.transform, false);
        var grid = IndoorWalkGrid.ForFloor(Resources.Load<TextAsset>("IndoorWalkGrid").text, 4);
        Field<Camera>(runner, "arCamera").transform.position = Vector3.up * (grid.FloorY + 1.5f);
        localizer.MapSpace.position = candidate.position = Vector3.zero;
        ((IEnumerator)Call(runner, "Start")).MoveNext();
        var session = Field<IndoorArSession>(runner, "_session");
        if (knownFloor) session.OnSignFloor(4);
        session.OnArSupport(true);
        localizer.Authenticate();
        return (runner, session, localizer, candidate);
    }

    [TestCase(0.39f)]
    [TestCase(0.59f)]
    [TestCase(null)]
    public void WeakStartPoseIsRejectedWithoutMovingTheMapAndRetried(float? confidence)
    {
        var runner = Runner();
        var diagnostics = new List<string>();
        runner.DiagnosticSink = diagnostics.Add;
        var localizer = _host.GetComponent<RunnerFakeLocalizer>();
        localizer.DeferAnswer = true;
        localizer.MapSpace = new GameObject("Map origin").transform;
        localizer.MapSpace.SetParent(_host.transform, false);
        var floor = IndoorWalkGrid.ForFloor(Resources.Load<TextAsset>("IndoorWalkGrid").text, 1);
        Field<Camera>(runner, "arCamera").transform.position = Vector3.up * (floor.FloorY + 1.5f);
        ((IEnumerator)Call(runner, "Start")).MoveNext();
        var session = Field<IndoorArSession>(runner, "_session");
        session.OnArSupport(true);
        localizer.Authenticate();
        Assert.AreEqual(1, localizer.AttemptCount);
        var candidate = new GameObject("Candidate").transform;
        candidate.SetParent(_host.transform, false);
        candidate.position = Vector3.up * 5f;
        var mapBefore = localizer.MapSpace.position;

        localizer.CompleteCandidate(candidate, confidence);

        CollectionAssert.Contains(diagnostics, IndoorArDiagnostics.StartPoseRejectedLine(confidence));
        Assert.AreEqual(mapBefore, localizer.MapSpace.position, "a weak start pose does not move the map");
        Assert.AreEqual(IndoorArState.Localizing, session.State, "a weak start pose does not pin");
        Assert.IsFalse(session.WasPinned);
        session.OnSignFloor(1);
        session.Tick(IndoorArSession.NoPoseRetryS);
        Assert.AreEqual(2, localizer.AttemptCount, "the next attempt runs");

        candidate.position = Vector3.up * .3f;
        localizer.CompleteCandidate(candidate, .6f);
        Assert.AreEqual(IndoorArState.Pinned, session.State, "a confident start pose pins");
        Assert.AreEqual(candidate.position, localizer.MapSpace.position, "a confident start pose is applied");
    }

    [Test]
    public void OutdoorRequestInABuildWithoutTheOutdoorSceneDeliversUnavailableOnce()
    {
        IndoorArBridge.EditorRequestJson = "{\"schemaVersion\":2,\"mode\":\"outdoor\"," +
            "\"destination\":{\"name\":\"VEC\",\"latitude\":33.7829,\"longitude\":-118.1108},\"dataUseAccepted\":true}";
        var runner = Runner();
        runner.CanLoadScene = _ => false;
        LogAssert.Expect(LogType.Log, new Regex("\\[IndoorAr\\] result .*unavailable"));
        Assert.IsFalse(((IEnumerator)Call(runner, "Start")).MoveNext());
        Call(runner, "Update");
        Call(runner, "Update");
        LogAssert.NoUnexpectedReceived();
    }

    [TestCase("BAD_REQUEST")]
    [TestCase("MAP_MISMATCH")]
    public void InvalidLaunchDeliversExactlyOnce(string code)
    {
        IndoorArBridge.EditorRequestJson = code == "BAD_REQUEST" ? "bad json"
            : _request.Replace("\"schemaVersion\":1", "\"schemaVersion\":2")
                .Replace("multiset-mapset", "unity-world");
        var runner = Runner();
        var sensorStarts = 0;
        runner.StartPressureSampling = () => sensorStarts++;
        LogAssert.Expect(LogType.Log, new Regex("\\[IndoorAr\\] result .*" + code));
        Assert.IsFalse(((IEnumerator)Call(runner, "Start")).MoveNext());
        Call(runner, "Update");
        Call(runner, "Update");
        Assert.AreEqual(0, sensorStarts);
        LogAssert.NoUnexpectedReceived();
    }

    [Test]
    public void ExitDuringAvailabilityDeliversCancelledAndPreventsLaterAuth()
    {
        IndoorArBridge.EditorRequestJson = _request.Replace("\"schemaVersion\":1", "\"schemaVersion\":2");
        var runner = Runner();
        var starts = 0;
        var stops = 0;
        runner.StartPressureSampling = () => starts++;
        runner.StopPressureSampling = () => stops++;
        var start = (IEnumerator)Call(runner, "Start");
        Assert.IsTrue(start.MoveNext()); // availability is still pending
        Assert.AreEqual(1, starts);
        var session = Field<IndoorArSession>(runner, "_session");
        session.Cancel();
        Assert.AreEqual(1, stops);
        LogAssert.Expect(LogType.Log, new Regex("\\[IndoorAr\\] result .*cancelled"));
        Call(runner, "Update");
        Assert.IsFalse(start.MoveNext());
        Assert.AreEqual(IndoorArState.Done, session.State);
        Call(runner, "Update");
        Assert.AreEqual(1, stops);
        LogAssert.NoUnexpectedReceived();
    }

    // Fails the first attempt pair so the failure card is up; returns the pieces the retry tests share.
    (IndoorArRunner Runner, IndoorArSession Session, RunnerFakeLocalizer Localizer, IndoorRoomLandmark Sign, Func<float> Now)
        RunnerAtFailureCard(Action onStart = null, Action onStop = null)
    {
        var runner = Runner();
        runner.StartPressureSampling = onStart ?? (() => { });
        runner.StopPressureSampling = onStop ?? (() => { });
        var localizer = _host.GetComponent<RunnerFakeLocalizer>();
        localizer.DeferAnswer = true;
        Assert.IsTrue(((IEnumerator)Call(runner, "Start")).MoveNext());
        var session = Field<IndoorArSession>(runner, "_session");
        var now = 0f;
        session.PressureClock = () => now;
        session.OnArSupport(true);
        localizer.Authenticate();
        for (var i = 0; i < 21; i++)
        {
            now += 1f;
            session.OnPressure(1000f, now);
        }
        var sign = new IndoorRoomLandmark("VEC120", "VEC", "floor_1");
        session.OnSignConfirmed(sign);
        session.Tick(IndoorArSession.LocalizeTimeoutS);
        session.Tick(IndoorArSession.LocalizeTimeoutS);
        Assert.IsTrue(LiveDoorHud.LocalizationFailed(session));
        return (runner, session, localizer, sign, () => now);
    }

    [Test]
    public void FailedStartupPairRestartsPromptlyAndShowsThatItIsStillLooking()
    {
        var (runner, session, localizer, _) = StartWithDeferredMultiSet();

        localizer.CompleteWithoutPose(localizer.LastAttemptId);
        session.Tick(IndoorArSession.NoPoseRetryS);
        Assert.AreEqual(2, localizer.AttemptCount);
        Call(runner, "UpdateHud");
        CollectionAssert.Contains(Labels(runner), "Scanning the hallway");

        session.Tick(5f);
        Assert.AreEqual(2, localizer.AttemptCount, "an unanswered retry keeps its full timeout");
        localizer.CompleteWithoutPose(localizer.LastAttemptId);
        session.Tick(2f);
        Assert.AreEqual(2, localizer.AttemptCount, "give the camera time to find a new view");
        session.Tick(2f);

        Assert.AreEqual(3, localizer.AttemptCount);
        var entry = IndoorWalkGrid.ForFloor(Resources.Load<TextAsset>("IndoorWalkGrid").text, 1);
        Assert.AreEqual(entry.FloorY - .3f, localizer.LastHint?.MinY);
        Assert.IsNull(localizer.LastHint?.Position);
        Call(runner, "UpdateHud");
        var labels = Labels(runner);
        CollectionAssert.Contains(labels, "Still looking for your position");
        CollectionAssert.DoesNotContain(labels, "Couldn't find your position");
    }

    [Test]
    public void FailureCardRetriesInsideArRestartsSamplingAndOnlyExitReachesTheHost()
    {
        var starts = 0;
        var stops = 0;
        var (runner, session, _, sign, now) = RunnerAtFailureCard(() => starts++, () => stops++);
        Assert.AreEqual(IndoorArState.Localizing, session.State, "the failure stays in AR");
        Assert.AreEqual(3, session.Queries, "the next attempt started without a tap");
        Assert.AreEqual((2, 1), (starts, stops), "automatic retry restarts pressure sampling");
        Assert.AreSame(sign, session.FloorSign);
        var reads = 0;
        runner.ReadPressure = (out float hpa, out double capturedAtS) =>
        {
            reads++;
            hpa = 1000f;
            capturedAtS = now();
            return true;
        };
        for (var i = 0; i < 3; i++) Call(runner, "Update");
        Assert.AreEqual(3, reads);
        Assert.IsTrue(LiveDoorHud.LocalizationFailed(session));
        Assert.IsNull(session.ResultJson);
        var texts = Labels(runner);
        CollectionAssert.Contains(texts, "Still looking for your position");
        CollectionAssert.Contains(texts, "Try again");
        LogAssert.NoUnexpectedReceived();

        Call(runner, "OnHudExit");
        LogAssert.Expect(LogType.Log, new Regex("\\[IndoorAr\\] result .*cancelled"));
        Call(runner, "Update");
        Assert.AreEqual(2, stops);
        StringAssert.DoesNotContain("localizationFailed", session.ResultJson, "no result asks the host for a floor");
        LogAssert.NoUnexpectedReceived();
    }

    [Test]
    public void RetryButtonStartsANewAttemptAndClearsTheFailureCard()
    {
        var (runner, session, localizer, _, _) = RunnerAtFailureCard();
        Call(runner, "Update");
        Assert.IsTrue(LiveDoorHud.LocalizationFailed(session));
        CollectionAssert.Contains(Labels(runner), "Still looking for your position");
        var attempts = localizer.AttemptCount;
        var retry = Field<IndoorHud>(runner, "_hud").transform
            .Find("HUD Canvas/Safe area/Failure card/Retry").GetComponent<UnityEngine.UI.Button>();
        retry.onClick.Invoke();
        Assert.AreEqual(attempts + 1, localizer.AttemptCount, "Retry asks the localizer right away");
        Assert.IsFalse(LiveDoorHud.LocalizationFailed(session), "the failure card leaves as the new attempt starts");
        Call(runner, "Update");
        Assert.AreEqual(IndoorArState.Localizing, session.State);
        CollectionAssert.DoesNotContain(Labels(runner), "Still looking for your position");
        LogAssert.NoUnexpectedReceived();
    }

    [Test]
    public void TeardownUnsubscribesTheRetryHandler()
    {
        var (runner, session, localizer, _, _) = RunnerAtFailureCard();
        Call(runner, "Update");
        var hud = Field<IndoorHud>(runner, "_hud");
        var retryField = typeof(IndoorHud).GetField("RetryRequested", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.IsNotNull(retryField?.GetValue(hud), "the runner handles the retry event");
        var attempts = localizer.AttemptCount;
        Call(runner, "ReleaseSession");
        Assert.IsNull(retryField.GetValue(hud), "teardown clears the retry subscription");
        Assert.AreEqual(attempts, localizer.AttemptCount, "no attempt after teardown");
        Assert.AreEqual(IndoorArState.Localizing, session.State);
    }

    [Test]
    public void PressureCaptureTimestampsSurviveDelayedDeliveryAndASilenceOverTheGapLimitClearsTheWindow()
    {
        IndoorArBridge.EditorRequestJson = _request.Replace("\"schemaVersion\":1", "\"schemaVersion\":2");
        var runner = Runner();
        var localizer = _host.GetComponent<RunnerFakeLocalizer>();
        localizer.DeferAnswer = true;
        Assert.IsTrue(((IEnumerator)Call(runner, "Start")).MoveNext());
        var session = Field<IndoorArSession>(runner, "_session");
        var sign = new IndoorRoomLandmark("VEC120", "VEC", "floor_1");
        double clock = 0;
        session.PressureClock = () => clock;
        session.OnArSupport(true);
        localizer.Authenticate();
        for (var i = 1; i <= 21; i++)
        {
            clock = i;
            session.OnPressure(1000f, i);
        }
        session.OnSignConfirmed(sign);

        var next = (Hpa: 0f, CapturedAtS: 0d);
        runner.ReadPressure = (out float hpa, out double capturedAtS) =>
        {
            (hpa, capturedAtS) = next;
            return true;
        };
        void Deliver(double capturedAtS, double deliveredAtS)
        {
            next = (999.53f, capturedAtS);
            clock = deliveredAtS;
            Call(runner, "Update");
        }

        for (var t = 22; t <= 29; t++) Deliver(t, t); // still mixed with the old level: unsettled
        Deliver(29 + IndoorFloorBarometer.MinSpacingS, 30.4);
        Deliver(39.9, 39.9);
        Assert.AreSame(sign, session.FloorSign, "the 10.4 s capture gap cleared the window despite a 9.5 s delivery gap");

        for (var t = 41; t <= 58; t++) Deliver(t, t);
        Assert.IsNull(session.FloorSign, "a new settled window releases the sign");
    }

    [Test]
    public void EditorAvailabilityNeverAuthenticates()
    {
        var state = typeof(UnityEngine.XR.ARFoundation.ARSession).GetProperty("state").GetSetMethod(true);
        var previous = UnityEngine.XR.ARFoundation.ARSession.state;
        try
        {
            state.Invoke(null, new object[] { UnityEngine.XR.ARFoundation.ARSessionState.Ready });
            var runner = Runner();
            var start = (IEnumerator)Call(runner, "Start");
            Assert.IsTrue(start.MoveNext());
            Assert.IsFalse(start.MoveNext());
            Assert.AreEqual(0, _host.GetComponent<RunnerFakeLocalizer>().AuthenticationCalls);
            Assert.AreEqual(IndoorArState.Done, Field<IndoorArSession>(runner, "_session").State);
        }
        finally { state.Invoke(null, new object[] { previous }); }
    }

    [Test]
    public void BlockedCaptureStillCountsOneAttempt()
    {
        var runner = Runner();
        _host.GetComponent<RunnerFakeLocalizer>().Succeed = false;
        ((IEnumerator)Call(runner, "Start")).MoveNext();
        var session = Field<IndoorArSession>(runner, "_session");
        session.OnArSupport(true);
        session.OnAuthenticated();
        Assert.AreEqual(IndoorArState.Localizing, session.State);
        Assert.AreEqual(1, session.Queries);
    }

    [Test]
    public void PriorSessionNoPoseCannotTriggerCurrentSessionsSignRetry()
    {
        var runner = Runner();
        var start = (IEnumerator)Call(runner, "Start");
        start.MoveNext();
        var localizer = _host.GetComponent<RunnerFakeLocalizer>();
        localizer.DeferAnswer = true;
        var oldSession = Field<IndoorArSession>(runner, "_session");
        oldSession.OnArSupport(true);
        oldSession.OnAuthenticated();
        var oldAttempt = localizer.LastAttemptId;

        runner.GetType().GetMethod("BeginSession", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(runner, new object[] { _request });
        var currentSession = Field<IndoorArSession>(runner, "_session");
        currentSession.OnArSupport(true);
        currentSession.OnAuthenticated();
        var currentAttempt = localizer.LastAttemptId;
        localizer.CompleteWithoutPose(oldAttempt);

        var match = IndoorRoomIdentityMatcher.MatchSign("VEC 120", "{\"buildingId\":\"VEC\",\"objects\":[{\"id\":\"VEC120\",\"type\":\"door\",\"floorId\":\"floor_1\"}]}");
        var started = Field<float>(runner, "_sessionStarted");
        var onSignRead = runner.GetType().GetMethod("OnSignRead", BindingFlags.Instance | BindingFlags.NonPublic);
        onSignRead.Invoke(runner, new object[] { "VEC 120", match, started, null });
        onSignRead.Invoke(runner, new object[] { "VEC 120", match, started, null });
        Assert.AreEqual(2, localizer.AttemptCount, "old failure cannot spend current session retry");

        localizer.CompleteWithoutPose(currentAttempt);
        onSignRead.Invoke(runner, new object[] { "VEC 120", match, started, null });
        Assert.AreEqual(3, localizer.AttemptCount, "current session failure retains early sign retry");
    }

    [Test]
    public void StaleSignReadCannotSetNewSessionRoom()
    {
        var runner = Runner();
        ((IEnumerator)Call(runner, "Start")).MoveNext();
        var session = Field<IndoorArSession>(runner, "_session");
        var match = IndoorRoomIdentityMatcher.MatchSign("VEC 119", "{\"buildingId\":\"VEC\",\"objects\":[{\"id\":\"119\",\"type\":\"door\",\"floorId\":\"floor_1\"}]}");
        runner.GetType().GetMethod("OnSignRead", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(runner, new object[] { "VEC 119", match, Field<float>(runner, "_sessionStarted") - 1f, null });
        Assert.IsNull(session.SignRoom);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void PinEasesAfterTrackingOrFloorReturns(bool trackingLoss)
    {
        var runner = Runner();
        var localizer = _host.GetComponent<RunnerFakeLocalizer>();
        var camera = new GameObject("AR Camera", typeof(Camera)).GetComponent<Camera>();
        camera.transform.SetParent(_host.transform, false);
        runner.Configure(localizer, _pinPrefab, camera);
        ((IEnumerator)Call(runner, "Start")).MoveNext();
        var session = Field<IndoorArSession>(runner, "_session");
        session.OnArSupport(true);
        session.OnAuthenticated();
        Call(runner, "UpdateHud");
        var pin = Field<Transform>(runner, "_pin");
        var original = new Vector3(-5.7651f, -1.8186f, 22.6689f);
        Assert.IsNull(pin.parent);
        Assert.AreEqual(original, pin.position);
        Assert.IsNotNull(pin.Find("Amber pin"));
        Assert.IsNotNull(pin.Find("White core"));
        Assert.IsTrue(pin.gameObject.activeSelf);
        if (trackingLoss)
        {
            localizer.DeferAnswer = true;
            session.OnTrackingLost();
        }
        else camera.transform.localPosition = Vector3.up;
        Call(runner, "UpdateHud");
        Assert.IsFalse(pin.gameObject.activeSelf);

        localizer.transform.position += Vector3.right;
        camera.transform.localPosition = Vector3.zero;
        if (trackingLoss) localizer.CompleteLocalized(0.73f);
        Call(runner, "UpdateHud");
        Assert.IsTrue(pin.gameObject.activeSelf);
        Assert.That(pin.position.x, Is.GreaterThanOrEqualTo(original.x).And.LessThan(original.x + 1f));
        Assert.AreEqual(original + Vector3.right, Field<Vector3>(runner, "_pinTarget"));
    }

    [Test]
    public void PinAndItsRoomLabelStayBehindTheArrivalCard()
    {
        var localizer = _host.AddComponent<RunnerFakeLocalizer>();
        var camObject = new GameObject("AR Camera", typeof(Camera));
        camObject.transform.SetParent(_host.transform, false);
        // One meter short of the door, facing it.
        camObject.transform.localPosition = new Vector3(-5.7651f, -0.4f, 21.6689f);
        camObject.transform.LookAt(new Vector3(-5.7651f, -1.8186f, 22.6689f));
        var runner = _host.AddComponent<IndoorArRunner>();
        runner.Configure(localizer, _pinPrefab, camObject.GetComponent<Camera>());
        var arState = typeof(UnityEngine.XR.ARFoundation.ARSession).GetProperty("state").GetSetMethod(true);
        var previous = UnityEngine.XR.ARFoundation.ARSession.state;
        arState.Invoke(null, new object[] { UnityEngine.XR.ARFoundation.ARSessionState.SessionTracking });
        try
        {
            ((IEnumerator)Call(runner, "Start")).MoveNext();
            var session = Field<IndoorArSession>(runner, "_session");
            session.OnArSupport(true);
            session.OnAuthenticated();
            session.OnLocalized(0.5f);
            runner.GetType().GetField("_pinnedFor", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(runner, LiveDoorHud.LocationFoundHoldS);
            Call(runner, "Update");
            var hud = _host.GetComponentInChildren<IndoorHud>();
            var label = hud.transform.Find("HUD Canvas/Safe area/Pin label");
            Assert.IsTrue(label.gameObject.activeSelf);
            StringAssert.Contains("VEC 119", label.GetComponentInChildren<UnityEngine.UI.Text>().text);
            Assert.IsNull(hud.transform.Find("HUD Canvas/Safe area/Arrival card"));

            hud.transform.Find("HUD Canvas/Safe area/Here").GetComponent<UnityEngine.UI.Button>().onClick.Invoke();
            Call(runner, "Update");
            Assert.AreEqual(IndoorArState.Arrived, session.State);
            Assert.IsNotNull(hud.transform.Find("HUD Canvas/Safe area/Arrival card"));
            Assert.IsTrue(Field<Transform>(runner, "_pin").gameObject.activeSelf);
            Assert.IsTrue(hud.transform.Find("HUD Canvas/Safe area/Pin label").gameObject.activeSelf);
        }
        finally { arState.Invoke(null, new object[] { previous }); }
    }

    [Test]
    public void FrozenCameraHidesPinLabelAndArrowThenReleasesWhenThePoseMoves()
    {
        var localizer = _host.AddComponent<RunnerFakeLocalizer>();
        var camObject = new GameObject("AR Camera", typeof(Camera));
        camObject.transform.SetParent(_host.transform, false);
        camObject.transform.localPosition = new Vector3(-5.625f, -0.4f, 23.625f);
        camObject.transform.LookAt(new Vector3(-5.7651f, -1.8186f, 22.6689f)); // facing the door keeps the pin in view
        var runner = _host.AddComponent<IndoorArRunner>();
        runner.Configure(localizer, _pinPrefab, camObject.GetComponent<Camera>());
        SetArState.Invoke(null, new object[] { UnityEngine.XR.ARFoundation.ARSessionState.SessionTracking });
        ((IEnumerator)Call(runner, "Start")).MoveNext();
        var session = Field<IndoorArSession>(runner, "_session");
        session.OnArSupport(true);
        session.OnAuthenticated();
        session.OnLocalized(0.5f);
        runner.GetType().GetField("_pinnedFor", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(runner, LiveDoorHud.LocationFoundHoldS);
        Call(runner, "Update");
        var hud = _host.GetComponentInChildren<IndoorHud>();
        var pin = Field<Transform>(runner, "_pin");
        Assert.IsTrue(pin.gameObject.activeSelf);
        AssertGuiding(runner);
        Assert.IsTrue(hud.transform.Find("HUD Canvas/Safe area/Pin label").gameObject.activeSelf);

        var detector = Field<FrozenCameraDetector>(runner, "_frozenCamera");
        var frames = 0;
        for (var i = 0; i < 25; i++) detector.Observe(.1f, Vector3.one, Quaternion.identity, ++frames, true);
        Assert.IsTrue(detector.Frozen);
        Call(runner, "UpdateHud");
        Assert.IsFalse(pin.gameObject.activeSelf, "no world pin");
        Assert.IsFalse(hud.transform.Find("HUD Canvas/Safe area/Pin label").gameObject.activeSelf, "no room label");
        Assert.IsNull(hud.transform.Find("HUD Canvas/Safe area/Guide arrow"), "no arrow");
        AssertPath(runner, false);
        Assert.IsNull(hud.transform.Find("HUD Canvas/Safe area/Here"), "no I'm here button");
        Assert.AreEqual(LiveDoorHud.CameraFrozenTitle, hud.transform.Find("HUD Canvas/Safe area/Title").GetComponent<UnityEngine.UI.Text>().text);
        Assert.IsNotNull(hud.transform.Find("HUD Canvas/Safe area/Exit"), "the user can still leave");
        Assert.AreEqual(IndoorArState.Pinned, session.State, "the guard does not touch localization or the session");

        detector.Observe(.1f, Vector3.one + Vector3.right, Quaternion.identity, ++frames, true);
        Assert.IsFalse(detector.Frozen);
        Call(runner, "UpdateHud");
        Assert.IsTrue(pin.gameObject.activeSelf);
        AssertGuiding(runner);
    }

    [Test]
    public void BuiltSceneWiresTheSameMapSpaceAndArCamera()
    {
        var scene = EditorSceneManager.OpenScene("Assets/IndoorAr/Scenes/IndoorArSpike.unity", OpenSceneMode.Additive);
        try
        {
            var objects = scene.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<Transform>(true)).ToArray();
            var runner = objects.Select(t=>t.GetComponent<IndoorArRunner>()).FirstOrDefault(c=>c!=null);
            var iosOcr = objects.Select(t=>t.GetComponent<IndoorRoomMlKitOcr>()).FirstOrDefault(c=>c!=null);
            var androidOcr = objects.Select(t=>t.GetComponent<IndoorRoomOcrDemo>()).FirstOrDefault(c=>c!=null);
            var localizer = objects.Select(t=>t.GetComponent<MultiSetLocalizer>()).FirstOrDefault(c=>c!=null);
            var manager = objects.Select(t=>t.GetComponent<SingleFrameLocalizationManager>()).FirstOrDefault(c=>c!=null);
            Assert.IsNotNull(runner);
            Assert.AreEqual(IndoorLocalizationMode.MultiSet, Field<IndoorLocalizationMode>(runner, "localizationMode"));
            Assert.IsNotNull(iosOcr);
            Assert.IsNotNull(androidOcr);
            Assert.IsNotNull(localizer);
            Assert.IsNotNull(manager);
            var serialized = new SerializedObject(manager);
            Assert.AreNotSame(localizer.MapSpace, localizer.SdkMapSpace);
            Assert.AreSame(localizer.SdkMapSpace.gameObject, serialized.FindProperty("mapSpace").objectReferenceValue);
            Assert.IsFalse(serialized.FindProperty("enableBlurCheck").boolValue);
            var camera = (Camera)serialized.FindProperty("arCamera").objectReferenceValue;
            Assert.IsNotNull(camera);
            Assert.IsNotNull(camera.GetComponent<UnityEngine.XR.ARFoundation.ARCameraManager>());
            var iosSerialized = new SerializedObject(iosOcr);
            Assert.AreSame(camera.GetComponent<UnityEngine.XR.ARFoundation.ARCameraManager>(),
                iosSerialized.FindProperty("cameraManager").objectReferenceValue);
            var directory = (TextAsset)iosSerialized.FindProperty("directory").objectReferenceValue;
            Assert.IsNotNull(directory);
            Assert.AreEqual(3, IndoorRoomIdentityMatcher.MatchSign("VEC301", directory.text).Landmark.Floor);
            var androidSerialized = new SerializedObject(androidOcr);
            Assert.AreSame(camera.GetComponent<UnityEngine.XR.ARFoundation.ARCameraManager>(),
                androidSerialized.FindProperty("cameraManager").objectReferenceValue);
            Assert.AreEqual(iosSerialized.FindProperty("directory").objectReferenceValue,
                androidSerialized.FindProperty("directory").objectReferenceValue);
            Assert.IsNotNull(Field<GameObject>(runner,"doorPinPrefab"));
            Assert.IsFalse(manager.enabled);
            Assert.IsNotNull(camera.GetComponent<UnityEngine.XR.ARFoundation.ARCameraBackground>());
            Assert.AreEqual(CameraClearFlags.SolidColor, camera.clearFlags);
            Assert.IsFalse(objects.Any(t => t.name == "Left wall" || t.name == "Floor" || t.name == "Right wall"));
        }
        finally { EditorSceneManager.CloseScene(scene, true); }
    }

    [Test]
    public void PinnedHudDrawsOneFloorPathAlongTheClearRoute()
    {
        var localizer = _host.AddComponent<RunnerFakeLocalizer>();
        var camObject = new GameObject("AR Camera", typeof(Camera));
        camObject.transform.SetParent(_host.transform, false);
        camObject.transform.localPosition = new Vector3(-5.625f, -0.4f, 23.625f);
        var runner = _host.AddComponent<IndoorArRunner>();
        runner.Configure(localizer, _pinPrefab, camObject.GetComponent<Camera>());
        var arState = typeof(UnityEngine.XR.ARFoundation.ARSession).GetProperty("state").GetSetMethod(true);
        var previous = UnityEngine.XR.ARFoundation.ARSession.state;
        arState.Invoke(null, new object[] { UnityEngine.XR.ARFoundation.ARSessionState.SessionTracking });
        try
        {
            ((IEnumerator)Call(runner, "Start")).MoveNext();
            var session = Field<IndoorArSession>(runner, "_session");
            session.OnArSupport(true);
            session.OnAuthenticated();
            session.OnLocalized(0.5f);
            runner.GetType().GetField("_pinnedFor", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(runner, LiveDoorHud.LocationFoundHoldS);
            Call(runner, "Update");
            var hud = _host.GetComponentInChildren<IndoorHud>();
            Assert.AreSame(localizer.MapSpace, hud.transform.parent);
            var route = Plan(runner).Route;
            Assert.IsTrue(Plan(runner).DestinationGrid.TryNextWaypoint(route,
                camObject.transform.position, LiveDoorHud.RouteLookAheadM, out var target));
            camObject.transform.LookAt(target);
            Call(runner, "Update");
            AssertPath(runner, true);
            Assert.AreEqual(0, hud.GetComponentsInChildren<MeshRenderer>(true).Length);
            var path = Field<IndoorRoutePath>(runner, "_path");
            Assert.AreSame(localizer.MapSpace, path.Root.transform.parent);
            var mesh = path.Root.GetComponent<MeshFilter>().sharedMesh;
            Assert.GreaterOrEqual(mesh.vertexCount, 4);
            var floorY = Plan(runner).DestinationGrid.FloorY;
            var vertices = mesh.vertices.Select(path.Root.transform.TransformPoint).ToArray();
            Assert.IsTrue(vertices.All(v => Mathf.Approximately(v.y, floorY + IndoorRoutePath.LiftM)), "flat on the floor");
            Assert.Less(Vector3.Distance((vertices[1] + vertices[2]) * .5f, target + Vector3.up * IndoorRoutePath.LiftM), 1e-4f,
                "the ribbon stops at the waypoint checked for clearance");
            // Camera height is in the supported eye-height band above Floor 1.
            Assert.IsTrue(hud.GetComponentsInChildren<UnityEngine.UI.Text>().Any(t => t.text.Contains("Next: follow the path to VEC 119")));
            Assert.IsTrue(hud.GetComponentsInChildren<UnityEngine.UI.Text>(true).Any(t => t.text.Contains("VEC 119")));

            camObject.transform.localRotation = Quaternion.LookRotation(Vector3.right);
            Call(runner, "Update");
            AssertPath(runner, false);
            AssertGuiding(runner);
            // The look hint appears with the arrow, after the ribbon's hold.
            SettlePathHold(runner);
            Assert.IsTrue(hud.GetComponentsInChildren<UnityEngine.UI.Text>().Any(t => t.text.Contains("Look this way")));
        }
        finally { arState.Invoke(null, new object[] { previous }); }
    }

    [Test]
    public void SecondSessionShowsTheNewRoomAfterTheFirstWasDelivered()
    {
        var runner = Runner();
        Assert.IsTrue(((IEnumerator)Call(runner, "Start")).MoveNext());
        var first = Field<IndoorArSession>(runner, "_session");
        first.OnArSupport(true);
        first.OnAuthenticated();
        runner.GetType().GetField("_pinnedFor", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(runner, LiveDoorHud.LocationFoundHoldS);
        Call(runner, "Update");
        CollectionAssert.Contains(Labels(runner), "VEC 119 · Floor 1");

        LogAssert.Expect(LogType.Log, new Regex("\\[IndoorAr\\] result .*cancelled"));
        Call(runner, "OnHudExit");
        Call(runner, "Update");
        Assert.IsTrue(Field<bool>(runner, "_delivered"));

        IndoorArBridge.EditorRequestJson = _request
            .Replace("\"room\":\"119\"", "\"room\":\"127\"")
            .Replace("\"doorKey\":\"VEC119\"", "\"doorKey\":\"VEC127\"");
        Call(runner, "Update");
        var second = Field<IndoorArSession>(runner, "_session");
        Assert.AreNotSame(first, second);
        Assert.AreEqual("127", second.Request.room);
        Assert.AreEqual("VEC127", second.Request.doorKey);
        Assert.IsFalse(Field<bool>(runner, "_delivered"));
        CollectionAssert.Contains(Labels(runner), "VEC 127 · Floor 1");
        CollectionAssert.DoesNotContain(Labels(runner), "VEC 119 · Floor 1");
        LogAssert.NoUnexpectedReceived();
    }

    [Test]
    public void DestroyDuringSignHoldLogsCancellation()
    {
        var runner = Runner(IndoorLocalizationMode.SignFirst);
        Assert.IsTrue(((IEnumerator)Call(runner, "Start")).MoveNext());
        var session = Field<IndoorArSession>(runner, "_session");
        var signFirst = Field<SignFirstLocalizer>(runner, "_signFirst");
        session.OnArSupport(true);
        signFirst.Authenticate();
        signFirst.Tick(2f);
        LogAssert.Expect(LogType.Log, "[IndoorAr] localization request attempt=1 kind=Sign elapsedMs=2000 outcome=Cancelled lockBusy=na lockWaitMs=na sdkMs=na");
        Call(runner, "OnDestroy");
    }

    // X and the back key both call OnHudExit; arrival is "I'm here" then Done.
    [TestCase("cancel", "cancelled")]
    [TestCase("arrive", "arrived")]
    public void EveryExitDeliversOnceThenTheNextLaunchStartsClean(string exit, string status)
    {
        var runner = Runner(IndoorLocalizationMode.SignFirst);
        runner.SetSignCalibration(IndoorSignPoseTests.ValidatedHere(out _, out _));
        Assert.IsTrue(((IEnumerator)Call(runner, "Start")).MoveNext());
        var first = Field<IndoorArSession>(runner, "_session");
        var signFirst = Field<SignFirstLocalizer>(runner, "_signFirst");
        first.OnArSupport(true);
        signFirst.Authenticate(); // opens the sign hold
        var signOutcome = exit == "cancel" ? "Cancelled" : "Timeout";
        var signLine = new Regex($"\\[IndoorAr\\] localization request attempt=\\d+ kind=Sign .*outcome={signOutcome}");
        // Arriving logs the expired hold first; cancellation closes the hold before the result.
        LogAssert.Expect(LogType.Log, signLine);
        LogAssert.Expect(LogType.Log, new Regex($"\\[IndoorAr\\] result .*\"status\":\"{status}\""));
        if (exit == "cancel")
        {
            signFirst.Tick(SignFirstLocalizer.HoldS - 1f); // leave mid-hold: 1 s of it must not carry over
            Call(runner, "OnHudExit");
        }
        else
        {
            signFirst.Tick(SignFirstLocalizer.HoldS); // hold runs out: the fake MultiSet pins
            Assert.AreEqual(IndoorArState.Pinned, first.State);
            Call(runner, "OnHudHere");
            Call(runner, "OnHudDone");
        }
        Call(runner, "Update");
        Assert.IsTrue(Field<bool>(runner, "_delivered"));

        IndoorArBridge.EditorRequestJson = _request.Replace("\"room\":\"119\"", "\"room\":\"127\"")
            .Replace("\"doorKey\":\"VEC119\"", "\"doorKey\":\"VEC127\"");
        Call(runner, "Update");
        var second = Field<IndoorArSession>(runner, "_session");
        Assert.AreNotSame(first, second);
        Assert.IsFalse(Field<bool>(runner, "_delivered"));
        Assert.AreEqual(1, _host.GetComponentsInChildren<IndoorHud>(true).Length, "one shared HUD, not one per launch");
        Assert.IsFalse(signFirst.FromSigns);

        // A fresh hold: MultiSet is not asked the moment the new session authenticates.
        var localizer = _host.GetComponent<RunnerFakeLocalizer>();
        var queried = localizer.AttemptCount;
        second.OnArSupport(true);
        second.OnAuthenticated();
        signFirst.Tick(SignFirstLocalizer.HoldS - 1f);
        Assert.AreEqual(queried, localizer.AttemptCount);
        Assert.AreEqual(IndoorArState.Localizing, second.State);
        LogAssert.NoUnexpectedReceived();
    }

    [Test]
    public void SameRoomSearchedTwiceStartsAFreshSession()
    {
        var runner = Runner();
        var localizer = _host.GetComponent<RunnerFakeLocalizer>();
        Assert.IsTrue(((IEnumerator)Call(runner, "Start")).MoveNext());
        Assert.AreEqual(0, localizer.AbandonCalls);
        var first = Field<IndoorArSession>(runner, "_session");
        LogAssert.Expect(LogType.Log, new Regex("\\[IndoorAr\\] result .*cancelled"));
        Call(runner, "OnHudExit");
        Call(runner, "Update");
        Assert.IsTrue(Field<bool>(runner, "_delivered"));

        IndoorArBridge.EditorRequestJson = _request;
        Call(runner, "Update");
        Assert.AreNotSame(first, Field<IndoorArSession>(runner, "_session"));
        Assert.AreEqual(1, localizer.AbandonCalls);
        Assert.IsFalse(Field<bool>(runner, "_delivered"));
        CollectionAssert.Contains(Labels(runner), "VEC 119 · Floor 1");
        LogAssert.NoUnexpectedReceived();
    }

    [TestCase(false)]
    [TestCase(true)]
    public void FirstMultiSetRequestStartsOnFirstTrackingReadyFrame(bool hasOcr)
    {
        SetArState.Invoke(null, new object[] { UnityEngine.XR.ARFoundation.ARSessionState.SessionInitializing });
        if (hasOcr) _host.AddComponent<IndoorRoomMlKitOcr>().Configure(null, new TextAsset(VecDirectory));
        var runner = Runner();
        var localizer = _host.GetComponent<RunnerFakeLocalizer>();
        localizer.DeferAnswer = true;
        Assert.IsTrue(((IEnumerator)Call(runner, "Start")).MoveNext());
        var session = Field<IndoorArSession>(runner, "_session");
        session.OnArSupport(true);
        session.OnAuthenticated();
        Call(runner, "Update");
        Assert.AreEqual(IndoorArState.Localizing, session.State);
        Assert.AreEqual(0, localizer.AttemptCount, "no request before tracking");

        SetArState.Invoke(null, new object[] { UnityEngine.XR.ARFoundation.ARSessionState.SessionTracking });
        Call(runner, "Update");
        Assert.AreEqual(1, localizer.AttemptCount, "the first tracking-ready frame starts the request");
        Assert.IsTrue(localizer.LastHint.HasValue);
        Call(runner, "Update");
        Assert.AreEqual(1, localizer.AttemptCount, "one query, not one per frame");
    }

    [Test]
    public void ExitDeliversCancelledWhenTrackingIsLost()
    {
        var state = typeof(UnityEngine.XR.ARFoundation.ARSession).GetProperty("state").GetSetMethod(true);
        var previous = UnityEngine.XR.ARFoundation.ARSession.state;
        state.Invoke(null, new object[] { UnityEngine.XR.ARFoundation.ARSessionState.SessionTracking });
        try
        {
            var runner = Runner();
            Assert.IsTrue(((IEnumerator)Call(runner, "Start")).MoveNext());
            var session = Field<IndoorArSession>(runner, "_session");
            session.OnArSupport(true);
            session.OnAuthenticated();
            runner.GetType().GetField("_pinnedFor", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(runner, LiveDoorHud.LocationFoundHoldS);
            Call(runner, "Update");
            state.Invoke(null, new object[] { UnityEngine.XR.ARFoundation.ARSessionState.None });
            var button = _host.GetComponentInChildren<UnityEngine.UI.Button>();
            Assert.AreEqual(RenderMode.ScreenSpaceOverlay, button.GetComponentInParent<Canvas>().renderMode);
            button.onClick.Invoke();
            LogAssert.Expect(LogType.Log, new Regex("\\[IndoorAr\\] result .*cancelled"));
            Call(runner, "Update");
            Assert.AreEqual(IndoorArState.Done, session.State);
            StringAssert.Contains("\"status\":\"cancelled\"", session.ResultJson);
            Assert.AreEqual(1, session.Queries);
            LogAssert.NoUnexpectedReceived();
        }
        finally { state.Invoke(null, new object[] { previous }); }
    }

    [Test]
    public void StartupDiagnosticIsEmittedOncePerSessionWhenGuidanceFirstShows()
    {
        var runner = Runner();
        runner.FrameDeltaS = () => SimulatedFrameS;
        var camera = new GameObject("AR Camera").AddComponent<Camera>();
        camera.transform.SetParent(_host.transform, false);
        camera.transform.localPosition = new Vector3(-5.625f, -0.4f, 23.625f);
        var localizer = _host.GetComponent<RunnerFakeLocalizer>();
        runner.Configure(localizer, _pinPrefab, camera);
        var starts = new List<string>();
        runner.DiagnosticSink = line =>
        {
            if (line.StartsWith("[IndoorAr] start kind=", StringComparison.Ordinal)) starts.Add(line);
        };
        var pinnedFor = typeof(IndoorArRunner).GetField("_pinnedFor", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.IsTrue(((IEnumerator)Call(runner, "Start")).MoveNext());

        // Replace the first session before it gets a path, then show guidance on two warm launches.
        for (var launch = 0; launch <= 2; launch++)
        {
            if (launch > 0)
            {
                IndoorArBridge.EditorRequestJson += " ";
                Call(runner, "Update");
            }
            var session = Field<IndoorArSession>(runner, "_session");
            session.OnArSupport(true);
            localizer.Authenticate();
            Call(runner, "Update");
            Assert.AreEqual(IndoorArState.Pinned, session.State);
            Assert.AreEqual(Math.Max(0, launch - 1), starts.Count, "a pose alone does not show guidance");
            if (launch == 0) continue;

            pinnedFor.SetValue(runner, LiveDoorHud.LocationFoundHoldS);
            Call(runner, "Update");
            Assert.AreEqual(launch, starts.Count);
            StringAssert.IsMatch(@"^\[IndoorAr\] start kind=fresh firstPathMs=[0-9]+$", starts.Last());
            Call(runner, "Update");
            Assert.AreEqual(launch, starts.Count, "steady guidance does not repeat the line");
        }
    }

    [Test]
    public void BaselineHooksRecordStartupPoseArrowRetryAndTrackingLoss()
    {
        var state = typeof(UnityEngine.XR.ARFoundation.ARSession).GetProperty("state").GetSetMethod(true);
        var previous = UnityEngine.XR.ARFoundation.ARSession.state;
        state.Invoke(null, new object[] { UnityEngine.XR.ARFoundation.ARSessionState.SessionTracking });
        try
        {
            var runner = Runner();
            var camera = new GameObject("AR Camera").AddComponent<Camera>();
            camera.transform.SetParent(_host.transform, false);
            camera.transform.localPosition = new Vector3(-5.625f, -0.4f, 23.625f);
            runner.Configure(_host.GetComponent<RunnerFakeLocalizer>(), _pinPrefab, camera);
            Assert.IsTrue(((IEnumerator)Call(runner, "Start")).MoveNext());
            var baseline = Field<IndoorArBaseline>(runner, "_baseline");
            Assert.IsNull(baseline.ArStartupMs);
            Assert.AreEqual(0, baseline.Attempts);

            var session = Field<IndoorArSession>(runner, "_session");
            session.OnArSupport(true);
            Call(runner, "Update");
            Assert.IsNotNull(baseline.ArStartupMs);

            session.OnAuthenticated();
            Assert.AreEqual(1, baseline.Attempts);
            Assert.AreEqual(0, baseline.Retries);
            Assert.IsNotNull(baseline.RequestLatencyMs);
            Assert.IsNotNull(baseline.TimeToFirstLocalizationMs);
            Assert.IsNull(baseline.ArrowShownMs);
            Assert.IsFalse(baseline.ArrowAlignmentMeasured);
            StringAssert.Contains("arrowAlignment=unmeasured", baseline.LogLine());

            runner.GetType().GetField("_pinnedFor", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(runner, LiveDoorHud.LocationFoundHoldS);
            Call(runner, "Update");
            Assert.IsNotNull(baseline.ArrowShownMs);
            Assert.AreEqual(0, baseline.TrackingLosses);
            Assert.IsFalse(baseline.ArrowAlignmentMeasured);

            _host.GetComponent<RunnerFakeLocalizer>().Succeed = false;
            state.Invoke(null, new object[] { UnityEngine.XR.ARFoundation.ARSessionState.None });
            Call(runner, "Update");
            Assert.AreEqual(1, baseline.TrackingLosses);
            Assert.AreEqual(1, baseline.Attempts, "the retry waits for tracking to return");
            state.Invoke(null, new object[] { UnityEngine.XR.ARFoundation.ARSessionState.SessionTracking });
            Call(runner, "Update");
            Assert.AreEqual(2, baseline.Attempts);
            Assert.AreEqual(1, baseline.Retries);
            Assert.AreEqual(1, baseline.UnansweredAttempts);
            Assert.AreEqual(IndoorArState.Localizing, session.State);
        }
        finally { state.Invoke(null, new object[] { previous }); }
    }

    [Test]
    public void SignFirstRejectsUnknownGapThenAcceptsSupportedFloor()
    {
        var gridJson = Resources.Load<TextAsset>("IndoorWalkGrid").text;
        var floor1Y = IndoorWalkGrid.ForFloor(gridJson, 1).FloorY;
        var floor2Y = IndoorWalkGrid.ForFloor(gridJson, 2).FloorY;
        var sign = IndoorSignPoseTests.Sign(device: SystemInfo.deviceModel);
        var fake = _host.AddComponent<RunnerFakeLocalizer>();
        var runner = _host.AddComponent<IndoorArRunner>();
        runner.Configure(fake, _pinPrefab, _host.AddComponent<Camera>());
        runner.SetLocalizationMode(IndoorLocalizationMode.SignFirst);
        runner.SetSignCalibration(new IndoorSignCalibration { signs = new[] { sign } });
        ((IEnumerator)Call(runner, "Start")).MoveNext();
        var session = Field<IndoorArSession>(runner, "_session");
        session.OnArSupport(true);
        Field<IIndoorArLocalizer>(runner, "_localizer").Authenticate();
        session.OnSignConfirmed(new IndoorRoomLandmark("VEC120", "VEC", "floor_1"));
        session.OnLocalized();
        Call(runner, "UpdateHud");
        var localizer = Field<SignFirstLocalizer>(runner, "_signFirst");
        localizer.Localize();
        var root = localizer.MapSpace;
        var pin = Field<Transform>(runner, "_pin");
        var hud = Field<IndoorHud>(runner, "_hud").transform;
        var beforePosition = root.position;
        var beforeRotation = root.rotation;
        var beforePinPosition = pin.position;
        var beforePinRotation = pin.rotation;
        var beforeHudPosition = hud.position;
        var beforeHudRotation = hud.rotation;

        var gapY = (floor1Y + IndoorArSession.MaxEyeHeightM + floor2Y + IndoorArSession.MinEyeHeightM) / 2f;
        sign.centerInMap = new Vector3(2f, gapY, 8f);
        var rejected = IndoorSignPoseTests.Observe(sign, new Vector3(0f, gapY, 5f),
            Quaternion.Euler(0f, 100f, 0f), SystemInfo.deviceModel);
        Assert.AreEqual(IndoorSignPoseStatus.Implausible, localizer.ObservePose(rejected));
        Assert.AreEqual(beforePosition, root.position);
        Assert.AreEqual(beforeRotation, root.rotation);
        Assert.AreEqual(beforePinPosition, pin.position);
        Assert.AreEqual(beforePinRotation, pin.rotation);
        Assert.AreEqual(beforeHudPosition, hud.position);
        Assert.AreEqual(beforeHudRotation, hud.rotation);
        Assert.AreEqual(IndoorArState.Pinned, session.State);

        var supportedY = floor1Y + 1.5f;
        sign.centerInMap = new Vector3(2f, supportedY, 8f);
        var accepted = IndoorSignPoseTests.Observe(sign, new Vector3(0f, supportedY, 5f),
            Quaternion.Euler(0f, 100f, 0f), SystemInfo.deviceModel);
        Assert.AreEqual(IndoorSignPoseStatus.Ok, localizer.ObservePose(accepted));
        Assert.AreEqual(IndoorArState.Pinned, session.State);
        Assert.AreNotEqual(beforePosition, root.position);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void CancelledSessionCannotDispatchFallbackWhenAuthenticationArrivesLate(bool beforeDelivery)
    {
        var runner = Runner(IndoorLocalizationMode.SignFirst);
        var inner = _host.GetComponent<RunnerFakeLocalizer>();
        inner.DeferAuth = true;
        inner.DeferAnswer = true;
        ((IEnumerator)Call(runner, "Start")).MoveNext();
        var session = Field<IndoorArSession>(runner, "_session");
        var localizer = Field<SignFirstLocalizer>(runner, "_signFirst");
        session.OnArSupport(true);
        localizer.Authenticate();
        Assert.AreEqual(IndoorArState.Localizing, session.State);
        localizer.Tick(SignFirstLocalizer.HoldS); // fallback is queued behind VPS authentication
        Assert.AreEqual(0, inner.AttemptCount);
        Call(runner, "OnHudExit");
        Assert.IsFalse(localizer.FallbackAvailable);
        Assert.AreEqual("unavailable: session stopped fallback", localizer.FallbackStatus);
        Assert.Greater(inner.DropFallbackCalls, 0);
        if (beforeDelivery) inner.CompleteAuth();
        Assert.AreEqual(0, inner.AttemptCount);
        LogAssert.Expect(LogType.Log, new Regex("\\[IndoorAr\\] result .*\"status\":\"cancelled\""));
        Call(runner, "Update");
        Assert.IsTrue(Field<bool>(runner, "_delivered"));
        if (!beforeDelivery) inner.CompleteAuth();
        Assert.AreEqual(0, inner.AttemptCount);
    }

    [Test]
    public void SameSignRecoversAfterRejectedPoseAndTrackingLoss()
    {
        var runner = Runner(IndoorLocalizationMode.SignFirst);
        var sign = IndoorSignPoseTests.Sign(device: SystemInfo.deviceModel);
        var floorY = IndoorWalkGrid.ForFloor(Resources.Load<TextAsset>("IndoorWalkGrid").text, 1).FloorY;
        sign.centerInMap.y = floorY + 1.5f;
        runner.SetSignCalibration(new IndoorSignCalibration { signs = new[] { sign } });
        ((IEnumerator)Call(runner, "Start")).MoveNext();
        var session = Field<IndoorArSession>(runner, "_session");
        double clock = 0;
        session.PressureClock = () => clock;
        session.OnArSupport(true);
        Field<SignFirstLocalizer>(runner, "_signFirst").Authenticate();
        var match = IndoorRoomIdentityMatcher.MatchSign("VEC120",
            "{\"buildingId\":\"VEC\",\"objects\":[{\"id\":\"VEC120\",\"type\":\"door\",\"floorId\":\"floor_1\"}]}");
        var camera = sign.centerInMap + new Vector3(-1.2f, 0f, .2f);
        var observation = IndoorSignPoseTests.Observe(sign, camera, Quaternion.Euler(0f, 100f, 0f), SystemInfo.deviceModel);
        var started = Field<float>(runner, "_sessionStarted");
        Call(runner, "OnSignRead", "VEC120", match, started, null);
        Call(runner, "OnSignRead", "VEC120", match, started, new IndoorSignObservation { RoomId = "VEC120" });
        Assert.AreEqual(IndoorArState.Localizing, session.State);
        Call(runner, "OnSignRead", "VEC120", match, started, observation);
        Assert.AreEqual(IndoorArState.Pinned, session.State);
        Assert.Less(Vector3.Distance(observation.CameraWorldPosition, _host.transform.TransformPoint(camera)), .01f);

        session.OnTrackedPose(floorY + 1.5f, new[] { (1, floorY), (2, floorY + 4f) });
        session.OnTrackedPose(floorY + 5.5f, new[] { (1, floorY), (2, floorY + 4f) });
        Assert.IsNotNull(session.FloorSign, "the tracked pose cannot expire the sign");
        clock += IndoorFloorBarometer.MaxAnchorAgeS + 1;
        Assert.IsNull(session.FloorSign);
        session.OnTrackingLost();
        _host.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        Call(runner, "OnSignRead", "VEC120", match, started, observation);
        Assert.AreEqual(IndoorArState.Pinned, session.State);
        Assert.AreEqual("VEC120", session.FloorSign.Id);
        Assert.Less(Vector3.Distance(observation.CameraWorldPosition, _host.transform.TransformPoint(camera)), .01f);
        session.OnTrackingLost();
        Assert.IsTrue(session.PoseConflictsWithSign(floorY + 5.5f, new[] { (1, floorY), (2, floorY + 4f) }));
        Assert.AreEqual(0, _host.GetComponent<RunnerFakeLocalizer>().AttemptCount);
    }

    [TestCase(3, 199, 81, true, TestName = "PinnedRouteRecoveryUsesConfirmedRoomHint(pose on wrong floor)")]
    [TestCase(4, 80, 80, true, TestName = "PinnedRouteRecoveryUsesConfirmedRoomHint(pose 30 m from the plate)")]
    [TestCase(4, 199, 81, false, TestName = "PinnedRouteRecoveryUsesConfirmedRoomHint(pose at the plate, past the goal)")]
    public void PinnedRouteRecoveryUsesConfirmedRoomHint(int poseFloor, int poseX, int poseZ, bool recovers)
    {
        var ocr = _host.AddComponent<IndoorRoomMlKitOcr>();
        ocr.Configure(null, new TextAsset(VecDirectory));
        var runner = Runner();
        var localizer = _host.GetComponent<RunnerFakeLocalizer>();
        localizer.DeferAnswer = true;
        MultiSetHint? lastHint = null;
        localizer.AttemptStarted += _ => lastHint = localizer.HintProvider();
        localizer.MapSpace = new GameObject("Map origin").transform;
        localizer.MapSpace.SetParent(_host.transform, false);
        var grids = IndoorWalkGrid.LoadFloors(Resources.Load<TextAsset>("IndoorWalkGrid").text);
        var grid = grids[4];
        var camera = new GameObject("AR camera", typeof(Camera)).transform;
        camera.SetParent(_host.transform, false);
        runner.Configure(localizer, _pinPrefab, camera.GetComponent<Camera>());
        camera.position = grid.CenterOf(180, 81) + Vector3.up * 1.5f;
        var goal = IndoorRoomIdentityMatcher.MatchSign("VEC424", VecDirectory).Landmark.DoorPositionInMap;
        IndoorArBridge.EditorRequestJson = _request.Replace("119", "424").Replace("\"floor\":\"1\"", "\"floor\":\"4\"")
            .Replace("-5.7651", goal.x.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Replace("-1.8186", goal.y.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .Replace("22.6689", goal.z.ToString(System.Globalization.CultureInfo.InvariantCulture));
        ((IEnumerator)Call(runner, "Start")).MoveNext();
        var session = Field<IndoorArSession>(runner, "_session");
        session.OnArSupport(true);
        localizer.Authenticate();
        localizer.CompleteLocalized(.73f);
        Call(runner, "Update");
        Assert.AreEqual(IndoorArState.Pinned, session.State);
        var originalRoute = Plan(runner).Route;
        Assert.IsNotNull(originalRoute);
        var atPlate = grid.CenterOf(199, 81); // 1.4 m from the VEC 425 door, past the VEC 424 goal
        var pose = grid.CenterOf(poseX, poseZ);
        camera.position = new Vector3(pose.x, grids[poseFloor].FloorY + 1.5f, pose.z);

        var match = IndoorRoomIdentityMatcher.MatchSign("425", VecDirectory);
        var started = Field<float>(runner, "_sessionStarted");
        Call(runner, "OnSignRead", "425", match, started, null);
        Assert.AreEqual(1, localizer.AttemptCount, "one OCR frame is insufficient");
        Call(runner, "OnSignRead", "425", match, started, null);

        Assert.AreEqual(4, session.EvidenceFloor);
        if (!recovers)
        {
            Assert.AreEqual(1, localizer.AttemptCount, "a pose that agrees with the sign keeps its pin");
            Assert.AreEqual(IndoorArState.Pinned, session.State);
            return;
        }
        Assert.AreEqual(2, localizer.AttemptCount, "the confirmed sign requests pose recovery");
        Assert.That(lastHint?.MinY, Is.EqualTo(grid.FloorY - .3f));
        Assert.That(lastHint?.MaxY, Is.EqualTo(grid.FloorY + 3.3f));
        Assert.AreEqual(match.Landmark.DoorPositionInMap, lastHint?.Position);
        localizer.MapSpace.position = camera.position - (atPlate + Vector3.up * 1.5f);
        localizer.CompleteLocalized(.73f);
        Call(runner, "Update");
        Assert.IsNotNull(Plan(runner).Route, "accepted pose rebuilds the route");
        Assert.AreNotSame(originalRoute, Plan(runner).Route);
        camera.position += Vector3.right * 20f; // The same readable sign now disagrees with the pinned position.
        Call(runner, "OnSignRead", "425", match, started, null);
        Assert.AreEqual(2, localizer.AttemptCount, "consecutive OCR frames do not launch another attempt");
    }

    [Test]
    public void RoomSignShowsFloorThenMultiSetPoseShowsArrowInTheSameSession()
    {
        var directory = System.IO.File.ReadAllText(
            System.IO.Path.Combine(Application.dataPath, "IndoorNavigation/Data/vec_floors12345.json"));
        var ocr = _host.AddComponent<IndoorRoomMlKitOcr>();
        ocr.Configure(null, new TextAsset(directory));
        var localizer = _host.AddComponent<RunnerFakeLocalizer>();
        localizer.DeferAnswer = true;
        var camObject = new GameObject("AR Camera", typeof(Camera));
        camObject.transform.SetParent(_host.transform, false);
        camObject.transform.localPosition = new Vector3(-5.625f, -0.4f, 23.625f);
        var runner = _host.AddComponent<IndoorArRunner>();
        runner.Configure(localizer, _pinPrefab, camObject.GetComponent<Camera>());
        runner.SetLocalizationMode(IndoorLocalizationMode.SignFirst);
        runner.SetSignCalibration(new IndoorSignCalibration()); // the shipped file has no measured signs
        var arState = typeof(UnityEngine.XR.ARFoundation.ARSession).GetProperty("state").GetSetMethod(true);
        var previous = UnityEngine.XR.ARFoundation.ARSession.state;
        arState.Invoke(null, new object[] { UnityEngine.XR.ARFoundation.ARSessionState.SessionTracking });
        try
        {
            ((IEnumerator)Call(runner, "Start")).MoveNext();
            var session = Field<IndoorArSession>(runner, "_session");
            var signFirst = Field<SignFirstLocalizer>(runner, "_signFirst");
            Assert.IsFalse(signFirst.SignsCanPose);
            var restarted = ArSessionLifecycle.LoaderRestarted;
            session.OnArSupport(true);
            signFirst.Authenticate();
            Assert.AreEqual(IndoorArState.Localizing, session.State);

            var match = IndoorRoomIdentityMatcher.MatchSign("VEC 127", directory);
            var started = Field<float>(runner, "_sessionStarted");
            Call(runner, "OnSignRead", "VEC 127", match, started, null);
            Call(runner, "OnSignRead", "VEC 127", match, started, null);
            Assert.AreEqual("VEC127", session.SignRoom.Id);
            Call(runner, "Update");
            var hud = _host.GetComponentInChildren<IndoorHud>();
            var labels = hud.GetComponentsInChildren<UnityEngine.UI.Text>(true).Select(t => t.text).ToArray();
            Assert.IsFalse(labels.Any(t => t.Contains("detected") || t.Contains("room sign")), string.Join(" | ", labels));
            CollectionAssert.Contains(labels, "You're on the 1st floor");
            Assert.IsFalse(labels.Any(t => t.StartsWith("Walk ")));
            Assert.IsNull(hud.transform.Find("HUD Canvas/Safe area/Guide arrow"), "no arrow before a validated pose");
            Assert.AreEqual(0, localizer.AttemptCount, "MultiSet waits out the sign hold");

            signFirst.Tick(SignFirstLocalizer.HoldS);
            Assert.AreEqual(1, localizer.AttemptCount, "then MultiSet is the delayed fallback");
            Call(runner, "Update");
            Assert.IsNull(hud.transform.Find("HUD Canvas/Safe area/Guide arrow"), "an open attempt is not a pose");

            localizer.CompleteLocalized(.5f);
            Assert.AreEqual(IndoorArState.Pinned, session.State);
            runner.GetType().GetField("_pinnedFor", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(runner, LiveDoorHud.LocationFoundHoldS);
            Call(runner, "Update");
            Assert.AreSame(session, Field<IndoorArSession>(runner, "_session"), "same session, no relaunch");
            Assert.AreSame(hud, _host.GetComponentInChildren<IndoorHud>());
            Assert.AreSame(camObject.GetComponent<Camera>(), Field<Camera>(runner, "arCamera"));
            Assert.AreEqual(restarted, ArSessionLifecycle.LoaderRestarted, "the AR camera was not restarted");
            AssertGuiding(runner);
            CollectionAssert.Contains(Labels(runner), "You're on the 1st floor");
        }
        finally { arState.Invoke(null, new object[] { previous }); }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void SameSignRecoversAfterVpsDeadlineWithoutRestartingCamera(bool delayedAuth)
    {
        var directory = System.IO.File.ReadAllText(System.IO.Path.Combine(Application.dataPath,
            "IndoorNavigation/Data/vec_floors12345.json"));
        var ocr = _host.AddComponent<IndoorRoomMlKitOcr>();
        ocr.Configure(null, new TextAsset(directory));
        var androidOcr = _host.AddComponent<IndoorRoomOcrDemo>();
        androidOcr.Configure(null, directory);
        var inner = _host.AddComponent<RunnerFakeLocalizer>();
        inner.DeferAuth = delayedAuth;
        inner.DeferAnswer = true;
        var camera = new GameObject("AR Camera").AddComponent<Camera>();
        var cameraInMap = new Vector3(-5.625f, -0.4f, 23.625f);
        camera.transform.position = cameraInMap;
        camera.transform.rotation = Quaternion.Euler(0f, 100f, 0f);
        var runner = _host.AddComponent<IndoorArRunner>();
        runner.Configure(inner, _pinPrefab, camera);
        runner.SetLocalizationMode(IndoorLocalizationMode.SignFirst);
        var sign = IndoorSignPoseTests.Sign(device: SystemInfo.deviceModel);
        sign.doorKey = "VEC127";
        sign.centerInMap = cameraInMap + new Vector3(1.2f, 0f, -.2f);
        runner.SetSignCalibration(new IndoorSignCalibration { signs = new[] { sign } });
        var state = typeof(UnityEngine.XR.ARFoundation.ARSession).GetProperty("state").GetSetMethod(true);
        var previous = UnityEngine.XR.ARFoundation.ARSession.state;
        state.Invoke(null, new object[] { UnityEngine.XR.ARFoundation.ARSessionState.SessionTracking });
        try
        {
            ((IEnumerator)Call(runner, "Start")).MoveNext();
            var session = Field<IndoorArSession>(runner, "_session");
            var first = Field<SignFirstLocalizer>(runner, "_signFirst");
            var restarted = ArSessionLifecycle.LoaderRestarted;
            session.OnArSupport(true);
            first.Authenticate();
            var match = IndoorRoomIdentityMatcher.MatchSign("VEC 127", directory);
            var started = Field<float>(runner, "_sessionStarted");
            Call(runner, "OnSignRead", "VEC 127", match, started, null);
            Call(runner, "OnSignRead", "VEC 127", match, started, null);
            first.Tick(SignFirstLocalizer.HoldS);
            session.Tick(IndoorArSession.LocalizeTimeoutS);
            session.Tick(IndoorArSession.LocalizeTimeoutS);
            Assert.IsTrue(session.LocalizationFailed);
            Assert.IsTrue(first.FallbackAvailable);
            Assert.AreEqual(IndoorArState.Localizing, session.State);
            Assert.IsNull(session.ResultJson);
            var attempts = inner.AttemptCount;
            if (delayedAuth) inner.CompleteAuth();
            first.Tick(SignFirstLocalizer.HoldS);
            Assert.AreEqual(attempts + 1, inner.AttemptCount);
            Call(runner, "Update");
            Assert.IsTrue(ocr.enabled);
            Assert.IsTrue(androidOcr.enabled);
            var hud = Field<IndoorHud>(runner, "_hud");
            Assert.IsNull(hud.transform.Find("HUD Canvas/Safe area/Guide arrow"));
            CollectionAssert.Contains(Labels(runner), "You're on the 1st floor");
            StringAssert.Contains("\"state\":\"localizing\"", IndoorArBridge.LastStatusJson);
            StringAssert.Contains("\"fallbackAvailable\":true", IndoorArBridge.LastStatusJson);
            StringAssert.DoesNotContain("\"pose\"", IndoorArBridge.LastStatusJson);

            var observation = IndoorSignPoseTests.Observe(sign, cameraInMap, camera.transform.rotation, SystemInfo.deviceModel);
            observation.RoomId = sign.doorKey;
            observation.CameraWorldPosition = camera.transform.position;
            observation.CameraWorldRotation = camera.transform.rotation;
            Call(runner, "OnSignRead", "VEC 127", match, started, observation);
            Assert.AreEqual(IndoorArState.Pinned, session.State);
            runner.GetType().GetField("_pinnedFor", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(runner, LiveDoorHud.LocationFoundHoldS);
            Call(runner, "Update");
            Assert.AreSame(session, Field<IndoorArSession>(runner, "_session"));
            Assert.AreSame(hud, Field<IndoorHud>(runner, "_hud"));
            Assert.AreSame(camera, Field<Camera>(runner, "arCamera"));
            Assert.AreEqual(restarted, ArSessionLifecycle.LoaderRestarted);
            AssertGuiding(runner);
            StringAssert.Contains("\"source\":\"sign\"", IndoorArBridge.LastStatusJson);

            session.OnTrackingLost();
            first.Tick(SignFirstLocalizer.HoldS);
            Assert.AreEqual(attempts + 2, inner.AttemptCount, "tracking loss permits a new fallback");
            Call(runner, "OnSignRead", "VEC 127", match, started, observation);
            Assert.AreEqual(IndoorArState.Pinned, session.State);
            Call(runner, "OnHudExit");
            Call(runner, "UpdateSignOcr");
            Assert.IsFalse(ocr.enabled);
            Assert.IsFalse(androidOcr.enabled);
            Call(runner, "OnSignRead", "VEC 127", match, started, observation);
            Assert.AreEqual(IndoorArState.Done, session.State);
        }
        finally
        {
            state.Invoke(null, new object[] { previous });
            UnityEngine.Object.DestroyImmediate(camera.gameObject);
        }
    }

    [Test]
    public void CalibratedOcrOffKeepsAdaptersDisabledAndWaitsForMultiSetAuth()
    {
        var ocr = _host.AddComponent<IndoorRoomMlKitOcr>();
        var androidOcr = _host.AddComponent<IndoorRoomOcrDemo>();
        var runner = Runner(IndoorLocalizationMode.SignFirst);
        runner.GetType().GetField("signLocalization", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(runner, false);
        runner.SetSignCalibration(IndoorSignPoseTests.ValidatedHere(out var observation, out _));
        var inner = _host.GetComponent<RunnerFakeLocalizer>();
        inner.DeferAuth = true;
        ((IEnumerator)Call(runner, "Start")).MoveNext();
        var session = Field<IndoorArSession>(runner, "_session");
        session.OnArSupport(true);
        Field<SignFirstLocalizer>(runner, "_signFirst").Authenticate();
        Call(runner, "UpdateSignOcr");
        Assert.IsFalse(ocr.enabled);
        Assert.IsFalse(androidOcr.enabled);
        Assert.AreEqual(IndoorArState.Auth, session.State);
        var rootPosition = _host.transform.position;
        var match = IndoorRoomIdentityMatcher.MatchSign("VEC 120",
            "{\"buildingId\":\"VEC\",\"objects\":[{\"id\":\"VEC120\",\"type\":\"door\",\"floorId\":\"floor_1\"}]}");
        Call(runner, "OnSignRead", "VEC 120", match, Field<float>(runner, "_sessionStarted"), observation);
        Assert.IsNull(session.SignRoom);
        Assert.AreEqual(rootPosition, _host.transform.position);
        Assert.AreEqual(0, inner.AttemptCount);
        inner.CompleteAuth();
        Assert.AreEqual(1, inner.AttemptCount);
        Assert.AreEqual(IndoorArState.Pinned, session.State);
    }

    [Test]
    public void MultiSetModeKeepsTheOriginalLocalizer()
    {
        var runner = Runner(IndoorLocalizationMode.MultiSet);
        ((IEnumerator)Call(runner, "Start")).MoveNext();
        Assert.IsInstanceOf<RunnerFakeLocalizer>(Field<IIndoorArLocalizer>(runner, "_localizer"));
    }

    [TestCase(false, "2")]
    [TestCase(true, "none")]
    public void UnsupportedPoseHeightIsRejectedAndLeavesLocalizationRetryable(bool belowFloorOne, string signFloor)
    {
        var localizer = _host.AddComponent<RunnerFakeLocalizer>();
        localizer.DeferAnswer = true;
        var cameraObject = new GameObject("AR Camera", typeof(Camera));
        cameraObject.transform.SetParent(_host.transform, false);
        var gridJson = Resources.Load<TextAsset>("IndoorWalkGrid").text;
        var floor1 = IndoorWalkGrid.ForFloor(gridJson, 1);
        var floor5 = IndoorWalkGrid.ForFloor(gridJson, 5);
        cameraObject.transform.localPosition = Vector3.up * (belowFloorOne ? floor1.FloorY - 3f : floor5.FloorY + 4f);
        var runner = _host.AddComponent<IndoorArRunner>();
        runner.Configure(localizer, _pinPrefab, cameraObject.GetComponent<Camera>());
        runner.SetLocalizationMode(IndoorLocalizationMode.MultiSet);
        ((IEnumerator)Call(runner, "Start")).MoveNext();
        var session = Field<IndoorArSession>(runner, "_session");
        session.OnArSupport(true);
        session.OnAuthenticated();
        if (!belowFloorOne) session.OnSignConfirmed(new IndoorRoomLandmark("VEC215", "VEC", "floor_2"));

        LogAssert.Expect(LogType.Log, new Regex($"\\[IndoorAr\\] floor conflict sign={signFloor} pose=unsupported"));
        localizer.CompleteLocalized(.5f);
        Assert.AreEqual(IndoorArState.Localizing, session.State);
        Assert.IsFalse(session.WasPinned);
        session.Tick(IndoorArSession.LocalizeTimeoutS);
        Assert.AreEqual(2, localizer.AttemptCount, "the rejected pose follows the normal retry path");
        LogAssert.NoUnexpectedReceived();
    }

    [TestCase("signConflict")]
    [TestCase("below")]
    [TestCase("above")]
    [TestCase("gap")]
    public void MultiSetCandidateMustPassFloorEvidenceBeforeChangingNavigation(string candidateKind)
    {
        var sdkObject = new GameObject("MultiSet SDK");
        sdkObject.SetActive(false);
        var sdk = sdkObject.AddComponent<IndoorArSdkManager>();
        var managerObject = new GameObject("MultiSet Manager");
        managerObject.SetActive(false);
        var manager = managerObject.AddComponent<SingleFrameLocalizationManager>();
        var localizerObject = new GameObject("MultiSet Localizer");
        localizerObject.SetActive(false);
        var localizer = localizerObject.AddComponent<MultiSetLocalizer>();
        localizer.TrackingReady = () => true;
        var mapRoot = new GameObject("Navigation Map Space").transform;
        mapRoot.SetPositionAndRotation(new Vector3(7f, 2f, 9f), Quaternion.Euler(0f, 20f, 0f));
        localizer.Configure(sdk, manager, mapRoot);
        localizerObject.SetActive(true);
        Call(localizer, "Awake");
        var camera = new GameObject("AR Camera", typeof(Camera)).GetComponent<Camera>();
        var runner = _host.AddComponent<IndoorArRunner>();
        runner.Configure(localizer, _pinPrefab, camera);
        runner.SetLocalizationMode(IndoorLocalizationMode.SignFirst);
        var diagnostics = new System.Collections.Generic.List<string>();
        runner.DiagnosticSink = diagnostics.Add;
        var gridJson = Resources.Load<TextAsset>("IndoorWalkGrid").text;
        var floor1Y = IndoorWalkGrid.ForFloor(gridJson, 1).FloorY;
        var floor2Y = IndoorWalkGrid.ForFloor(gridJson, 2).FloorY;
        // A sign validated on this device, on floor 2 at eye height.
        var sign = IndoorSignPoseTests.Sign(device: SystemInfo.deviceModel);
        sign.doorKey = "VEC215";
        sign.centerInMap = new Vector3(2f, floor2Y + 1.5f, 8f);
        var signCamera = sign.centerInMap + new Vector3(-1.2f, 0f, 0.2f);
        var sighting = IndoorSignPoseTests.Observe(sign, signCamera, Quaternion.Euler(0f, 100f, 0f), SystemInfo.deviceModel);
        sighting.RoomId = sign.doorKey;
        runner.SetSignCalibration(new IndoorSignCalibration { signs = new[] { sign } });
        // Play-mode tests leave the scene's destroyed ToastManager in its static; SDK alerts would warn through it.
        typeof(ToastManager).GetProperty("Instance").GetSetMethod(true).Invoke(null, new object[] { null });
        var start = (IEnumerator)Call(runner, "Start");

        try
        {
            Assert.IsTrue(start.MoveNext());
            var session = Field<IndoorArSession>(runner, "_session");
            var signFirst = Field<SignFirstLocalizer>(runner, "_signFirst");
            double pressureTime = 0;
            session.PressureClock = () => pressureTime;
            session.OnSignFloor(1);
            session.OnArSupport(true);
            session.OnAuthenticated();
            // MultiSet's own authentication lands behind the sign hold.
            ((Action)typeof(MultiSetLocalizer).GetField("Authenticated", BindingFlags.Instance | BindingFlags.NonPublic)
                .GetValue(localizer)).Invoke();

            LogAssert.Expect(LogType.Log, new Regex("\\[IndoorAr\\] localization request attempt=\\d+ kind=Sign .*outcome=Timeout"));
            LogAssert.Expect(LogType.Log, "Localization not supported in Unity Editor. Using simulation data to test localization.");
            LogAssert.Expect(LogType.Error, "SimulationDataManager not found in scene!");
            TickSignFallbackWithoutEditorFailure(signFirst, localizer, manager);
            // The dispatched hint still corroborates the initial fix after live sign evidence expires.
            pressureTime = IndoorFloorBarometer.MaxAnchorAgeS + 1;
            Assert.AreEqual(0, session.EvidenceFloor);
            localizer.SdkMapSpace.SetPositionAndRotation(new Vector3(2f, 0f, 3f), Quaternion.identity);
            camera.transform.position = localizer.SdkMapSpace.TransformPoint(0f, floor1Y + 1.5f, 0f);
            LogAssert.Expect(LogType.Log, new Regex("\\[IndoorAr\\] localization request attempt=\\d+ kind=MultiSet .*outcome=Ok"));
            ReportLocalized(manager, true);
            Assert.AreEqual(1, diagnostics.FindAll(line => line.StartsWith("[IndoorAr] localization result ")).Count);
            Assert.AreEqual(IndoorArState.Pinned, session.State);
            Call(runner, "UpdateHud");

            if (candidateKind == "signConflict")
                session.OnSignConfirmed(new IndoorRoomLandmark("VEC215", "VEC", "floor_2"));
            session.OnTrackingLost();
            Call(runner, "UpdateHud");
            var pin = Field<Transform>(runner, "_pin");
            var hud = Field<IndoorHud>(runner, "_hud").transform;
            var beforeRootPosition = mapRoot.position;
            var beforeRootRotation = mapRoot.rotation;
            var beforePinPosition = pin.position;
            var beforePinRotation = pin.rotation;
            var beforeHudPosition = hud.position;
            var beforeHudRotation = hud.rotation;
            var rejectedPoseY = candidateKind == "signConflict" ? floor1Y + 1.5f
                : candidateKind == "below" ? floor1Y - 3f
                : candidateKind == "above" ? IndoorWalkGrid.ForFloor(gridJson, 5).FloorY + 3f
                : floor1Y + IndoorArSession.MaxEyeHeightM + .05f;
            LogAssert.Expect(LogType.Log, new Regex("\\[IndoorAr\\] localization request attempt=\\d+ kind=Sign .*outcome=Timeout"));
            LogAssert.Expect(LogType.Log, "Localization not supported in Unity Editor. Using simulation data to test localization.");
            LogAssert.Expect(LogType.Error, "SimulationDataManager not found in scene!");
            TickSignFallbackWithoutEditorFailure(signFirst, localizer, manager);
            Assert.IsFalse(localizer.SdkMapSpace.IsChildOf(mapRoot));
            Assert.IsFalse(mapRoot.IsChildOf(localizer.SdkMapSpace));
            localizer.SdkMapSpace.SetPositionAndRotation(new Vector3(-12f, 8f, 19f), Quaternion.Euler(0f, 80f, 0f));
            camera.transform.position = localizer.SdkMapSpace.TransformPoint(0f, rejectedPoseY, 0f);
            var expectedEvidence = candidateKind == "signConflict" ? "sign=2 pose=1"
                : candidateKind == "gap" ? "sign=none pose=unknown" : "sign=none pose=unsupported";
            LogAssert.Expect(LogType.Log, $"[IndoorAr] floor conflict {expectedEvidence}");
            LogAssert.Expect(LogType.Log, new Regex("\\[IndoorAr\\] localization request attempt=\\d+ kind=MultiSet .*outcome=Rejected"));
            ReportLocalized(manager, true);

            var results = diagnostics.FindAll(line => line.StartsWith("[IndoorAr] localization result "));
            Assert.AreEqual(2, results.Count);
            StringAssert.Contains(candidateKind == "signConflict" ? "floor=1" : candidateKind == "gap" ? "floor=unknown" : "floor=unsupported", results[1]);
            StringAssert.Contains("deltaM=", results[1]);
            Assert.AreEqual(IndoorArState.Localizing, session.State);
            Assert.IsTrue(session.WasPinned, "the earlier accepted pose remains recorded while this candidate is rejected");
            Assert.IsFalse(signFirst.FromSigns);
            Assert.IsFalse(Field<bool>(signFirst, "_innerPosed"));
            Assert.AreEqual(beforeRootPosition, mapRoot.position);
            Assert.AreEqual(beforeRootRotation, mapRoot.rotation);
            Assert.AreEqual(beforePinPosition, pin.position);
            Assert.AreEqual(beforePinRotation, pin.rotation);
            Assert.AreEqual(beforeHudPosition, hud.position);
            Assert.AreEqual(beforeHudRotation, hud.rotation);

            if (candidateKind == "signConflict")
            {
                LogAssert.Expect(LogType.Log, new Regex("\\[IndoorAr\\] localization request attempt=\\d+ kind=Sign .*outcome=Late"));
                Assert.AreEqual(IndoorSignPoseStatus.Ok, signFirst.ObservePose(sighting));
                Assert.AreEqual(IndoorArState.Pinned, session.State, "a validated sign can still localize after MultiSet rejection");
                Assert.IsTrue(signFirst.FromSigns);
                StringAssert.Contains("map=unavailable", diagnostics.FindLast(line => line.StartsWith("[IndoorAr] localization result ")));
                Assert.AreNotEqual(beforeRootPosition, mapRoot.position);
                var signAlignedPosition = mapRoot.position;
                var signAlignedRotation = mapRoot.rotation;
                localizer.SdkMapSpace.SetPositionAndRotation(new Vector3(50f, 60f, 70f), Quaternion.Euler(0f, 120f, 0f));
                LogAssert.Expect(LogType.Log, "[IndoorAr] stale localization response ignored");
                ReportLocalized(manager, true);
                Assert.AreEqual(signAlignedPosition, mapRoot.position);
                Assert.AreEqual(signAlignedRotation, mapRoot.rotation);
            }
            else
            {
                LogAssert.Expect(LogType.Log, "Localization not supported in Unity Editor. Using simulation data to test localization.");
                LogAssert.Expect(LogType.Error, "SimulationDataManager not found in scene!");
                WithoutEditorSimulationFailure(localizer, manager, () => session.Tick(IndoorArSession.LocalizeTimeoutS));
                localizer.SdkMapSpace.SetPositionAndRotation(new Vector3(4f, 5f, 6f), Quaternion.identity);
                camera.transform.position = localizer.SdkMapSpace.TransformPoint(0f, floor1Y + 1.5f, 0f);
                LogAssert.Expect(LogType.Log, new Regex("\\[IndoorAr\\] localization request attempt=\\d+ kind=MultiSet .*outcome=Ok"));
                ReportLocalized(manager, true);
                Assert.AreEqual(IndoorArState.Pinned, session.State, "a new accepted request commits after the rejected callback released the lock");
                Assert.AreEqual(new Vector3(4f, 5f, 6f), mapRoot.position);
            }
            LogAssert.NoUnexpectedReceived();
        }
        finally
        {
            Call(runner, "OnDestroy");
            Call(localizer, "OnDestroy");
            UnityEngine.Object.DestroyImmediate(camera.gameObject);
            UnityEngine.Object.DestroyImmediate(localizer.SdkMapSpace.gameObject);
            UnityEngine.Object.DestroyImmediate(localizerObject);
            UnityEngine.Object.DestroyImmediate(managerObject);
            UnityEngine.Object.DestroyImmediate(sdkObject);
            UnityEngine.Object.DestroyImmediate(mapRoot.gameObject);
        }
    }

    static void TickSignFallbackWithoutEditorFailure(SignFirstLocalizer signFirst,
        MultiSetLocalizer localizer, SingleFrameLocalizationManager manager)
    {
        WithoutEditorSimulationFailure(localizer, manager, () => signFirst.Tick(SignFirstLocalizer.HoldS));
    }

    static void WithoutEditorSimulationFailure(MultiSetLocalizer localizer,
        SingleFrameLocalizationManager manager, Action action)
    {
        // The adapter subscribes through its completion relay, not its own method.
        var listener = typeof(MultiSetLocalizer).GetField("_completionListener", BindingFlags.Instance | BindingFlags.NonPublic)
            .GetValue(localizer);
        var failure = (UnityAction)Delegate.CreateDelegate(typeof(UnityAction), listener,
            listener.GetType().GetMethod("OnNotLocalized"));
        manager.LocalizationFailure.RemoveListener(failure);
        try { action(); }
        finally { manager.LocalizationFailure.AddListener(failure); }
    }

    static void ReportLocalized(SingleFrameLocalizationManager manager, bool poseFound)
    {
        var callback = typeof(SingleFrameLocalizationManager).GetMethod("LocalizationSuccessCallback");
        callback.Invoke(manager, callback.GetParameters().Length == 0 ? null
            : new object[] { new LocalizationSuccessResponse { poseFound = poseFound, confidence = 0.73f } });
    }

    [Test]
    public void CachedRouteRechecksClearanceAfterSmallCameraMovement()
    {
        var floorY = IndoorWalkGrid.ForFloor(Resources.Load<TextAsset>("IndoorWalkGrid").text, 1).FloorY;
        var grid = IndoorWalkGridTests.GrazingDiagonalGrid(floorY);
        var directory = System.IO.File.ReadAllText(System.IO.Path.Combine(Application.dataPath,
            "IndoorNavigation/Data/vec_floors12345.json"));
        var door = IndoorRoomIdentityMatcher.MatchSign("VEC136", directory).Landmark.DoorPositionInMap;
        Assert.IsTrue(IndoorArContract.TryParseRequest(_request, out var request));
        request.room = "136";
        request.doorKey = "VEC136";
        request.position = new IndoorArVector3 { x = door.x, y = door.y, z = door.z };
        IndoorArBridge.EditorRequestJson = JsonUtility.ToJson(request);
        var localizer = _host.AddComponent<RunnerFakeLocalizer>();
        localizer.DeferAnswer = true;
        var camera = new GameObject("AR camera").AddComponent<Camera>();
        camera.transform.SetParent(_host.transform, false);
        var runner = _host.AddComponent<IndoorArRunner>();
        runner.Configure(localizer, _pinPrefab, camera);
        runner.SetLocalizationMode(IndoorLocalizationMode.MultiSet);
        Assert.IsTrue(((IEnumerator)Call(runner, "Start")).MoveNext());
        Field<Dictionary<int, IndoorWalkGrid>>(runner, "_grids")[1] = grid;
        var session = Field<IndoorArSession>(runner, "_session");
        session.OnArSupport(true);
        session.OnAuthenticated();
        session.OnLocalized();
        typeof(IndoorArRunner).GetField("_pinnedFor", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(runner, 10f);
        var position = new Vector3(11.375f, grid.FloorY + 1.5f, 21.5025f);
        camera.transform.localPosition = position + new Vector3(0f, 0f, -.1f);
        Call(runner, "UpdateHud");
        var planned = Plan(runner).Route;
        Assert.IsNotNull(planned);
        // Isolate the clearance regression with the diagonal that grazes a blocked cell.
        Assert.IsTrue(grid.TryApproach(door, out var snappedDoor));
        var cached = new[] { planned[0], snappedDoor };
        Plan(runner).Hallway = cached;
        Call(runner, "UpdateHud");
        var hud = Field<IndoorHud>(runner, "_hud");
        // The blocked cell snaps to the nearest walkable cell, so guidance continues instead of going blank.
        AssertGuiding(runner);
        Assert.IsNotNull(Field<IndoorArBaseline>(runner, "_baseline").ArrowShownMs);

        camera.transform.localPosition = position;
        Call(runner, "UpdateHud");
        Assert.AreSame(cached, Plan(runner).Route);
        Assert.IsFalse(grid.TryNextWaypoint(cached, position, 1f, out _));
        Assert.IsNull(Field<RectTransform>(hud, "_arrow"));
        CollectionAssert.Contains(Labels(runner), "Route unavailable");
        Assert.IsNotNull(Field<IndoorArBaseline>(runner, "_baseline").ArrowShownMs);

        camera.transform.localPosition = position + new Vector3(0f, 0f, -.1f);
        Call(runner, "UpdateHud");
        Assert.AreSame(cached, Plan(runner).Route);
        AssertGuiding(runner);
        CollectionAssert.DoesNotContain(Labels(runner), "Route unavailable");

        camera.transform.localPosition = position;
        Call(runner, "UpdateHud");
        Assert.AreSame(cached, Plan(runner).Route);
        Assert.IsNull(Field<RectTransform>(hud, "_arrow"));
        CollectionAssert.Contains(Labels(runner), "Route unavailable");
        Assert.AreEqual(IndoorArState.Pinned, session.State);

        camera.transform.localPosition = new Vector3(11.375f, position.y, 21.625f);
        camera.transform.rotation = Quaternion.LookRotation(new Vector3(-.5f, 0f, .25f));
        Call(runner, "UpdateHud");
        AssertPath(runner, false);
        AssertGuiding(runner);
        Assert.IsTrue(ArrowVisible(runner), "with no ribbon drawn, the arrow carries the route");

        session.OnTrackingLost();
        Call(runner, "UpdateHud");
        CollectionAssert.Contains(Labels(runner), "Continue to VEC 136");
        Assert.IsNull(Plan(runner).Route);
        AssertPath(runner, false);
        session.OnLocalized();
        Call(runner, "UpdateHud");
        Assert.AreSame(cached, Plan(runner).Route, "recovery reuses the same hallway plan");
        AssertGuiding(runner);

        var started = Field<float>(runner, "_sessionStarted");
        LogAssert.Expect(LogType.Log, "[IndoorAr] floor conflict sign=none pose=1");
        Call(runner, "OnSignRead", "VEC 215", null, started, null);
        Call(runner, "OnSignRead", "VEC 215", null, started, null);
        Assert.AreEqual(IndoorArState.Localizing, session.State);
        Assert.AreEqual(0, Plan(runner).StartFloor, "a sign correcting the starting floor invalidates the old plan");
    }

    [Test]
    public void StepFreeWrongFloorRequestReturnsUnavailableWithoutConnectorRoute()
    {
        IndoorArBridge.EditorRequestJson = _request.Replace("\"schemaVersion\":1", "\"schemaVersion\":1,\"stepFree\":true");
        var runner = Runner();
        ((IEnumerator)Call(runner, "Start")).MoveNext();
        var session = Field<IndoorArSession>(runner, "_session");
        session.OnArSupport(true);
        session.OnAuthenticated();
        session.OnSignConfirmed(new IndoorRoomLandmark("VEC215", "VEC", "floor_2"));
        Assert.IsNull(Call(runner, "Route", Vector3.zero));
        Assert.AreEqual(IndoorArState.Done, session.State);
        StringAssert.Contains("\"status\":\"unavailable\"", session.ResultJson);
        StringAssert.Contains("\"errorCode\":\"STEP_FREE_UNVERIFIED\"", session.ResultJson);
        Assert.IsNull(Plan(runner).FloorChange);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void StatusReachesTheHostOnEachChangeWithAPoseOnlyOnceLocalized(bool fallbackAvailable)
    {
        var state = typeof(UnityEngine.XR.ARFoundation.ARSession).GetProperty("state").GetSetMethod(true);
        var previous = UnityEngine.XR.ARFoundation.ARSession.state;
        state.Invoke(null, new object[] { UnityEngine.XR.ARFoundation.ARSessionState.SessionTracking });
        IndoorArBridge.LastStatusJson = null;
        try
        {
            var runner = Runner();
            var localizer = _host.GetComponent<RunnerFakeLocalizer>();
            localizer.FallbackAvailable = fallbackAvailable;
            Assert.IsTrue(((IEnumerator)Call(runner, "Start")).MoveNext());
            Call(runner, "Update");
            var first = IndoorArBridge.LastStatusJson;
            StringAssert.Contains("\"type\":\"status\"", first);
            StringAssert.Contains("\"seq\":1,", first);
            StringAssert.Contains("\"localized\":false", first);
            StringAssert.DoesNotContain("\"pose\"", first);
            var sessionId = Regex.Match(first, "\"sessionId\":\"([0-9a-f]{32})\"").Groups[1].Value;
            Assert.IsNotEmpty(sessionId);

            Call(runner, "Update");
            Assert.AreSame(first, IndoorArBridge.LastStatusJson, "nothing changed, so nothing is posted");

            var session = Field<IndoorArSession>(runner, "_session");
            session.OnArSupport(true);
            session.OnAuthenticated(); // the fake MultiSet pins at once
            Call(runner, "Update");
            var pinned = IndoorArBridge.LastStatusJson;
            StringAssert.Contains($"\"sessionId\":\"{sessionId}\",\"seq\":2,", pinned);
            StringAssert.Contains("\"state\":\"pinned\",\"tracking\":true,", pinned);
            var fallback = fallbackAvailable ? "true" : "false";
            StringAssert.Contains($"\"localized\":true,\"fallbackAvailable\":{fallback},\"pose\":{{\"source\":\"multiset\"", pinned);

            session.OnSignConfirmed(new IndoorRoomLandmark("VEC119", "VEC", "floor_1"));
            Assert.AreEqual(IndoorArState.Arrived, session.State);
            Assert.AreEqual(1, localizer.StopFallbackCalls, "arrival stops fallback through the interface");
            Call(runner, "Update");
            StringAssert.Contains("\"fallbackAvailable\":false", IndoorArBridge.LastStatusJson);
        }
        finally
        {
            state.Invoke(null, new object[] { previous });
            IndoorArBridge.LastStatusJson = null;
        }
    }

    [Test]
    public void ASignPoseMustLandOnTheConfirmedSignsFloorDuringASearch()
    {
        var runner = Runner(IndoorLocalizationMode.SignFirst);
        _host.GetComponent<RunnerFakeLocalizer>().DeferAnswer = true;
        Assert.IsTrue(((IEnumerator)Call(runner, "Start")).MoveNext());
        var grid = Resources.Load<TextAsset>("IndoorWalkGrid").text;
        var onFloor1 = new Vector3(0f, IndoorWalkGrid.ForFloor(grid, 1).FloorY + 1.5f, 0f);
        var onFloor2 = new Vector3(0f, IndoorWalkGrid.ForFloor(grid, 2).FloorY + 1.5f, 0f);
        Assert.IsFalse((bool)Call(runner, "IsCandidateSignPoseAllowed", onFloor1), "no search yet");
        var session = Field<IndoorArSession>(runner, "_session");
        session.OnArSupport(true);
        session.OnAuthenticated();
        Assert.AreEqual(IndoorArState.Localizing, session.State);
        session.OnSignConfirmed(new IndoorRoomLandmark("VEC215", "VEC", "floor_2"));
        Assert.IsFalse((bool)Call(runner, "IsCandidateSignPoseAllowed", onFloor1));
        Assert.IsTrue((bool)Call(runner, "IsCandidateSignPoseAllowed", onFloor2));
    }

    [Test]
    public void TrackedClimbNeedsSettledPressureOrANewSignToReleaseTheOldSign()
    {
        var state = typeof(UnityEngine.XR.ARFoundation.ARSession).GetProperty("state").GetSetMethod(true);
        var previous = UnityEngine.XR.ARFoundation.ARSession.state;
        state.Invoke(null, new object[] { UnityEngine.XR.ARFoundation.ARSessionState.SessionTracking });
        try
        {
            var localizer = _host.AddComponent<RunnerFakeLocalizer>();
            localizer.DeferAnswer = true;
            var camera = new GameObject("AR camera").AddComponent<Camera>();
            camera.transform.SetParent(_host.transform, false);
            var runner = _host.AddComponent<IndoorArRunner>();
            var diagnostics = new List<string>();
            runner.DiagnosticSink = diagnostics.Add;
            runner.Configure(localizer, _pinPrefab, camera);
            runner.SetLocalizationMode(IndoorLocalizationMode.MultiSet);
            Assert.IsTrue(((IEnumerator)Call(runner, "Start")).MoveNext());
            var grid = Resources.Load<TextAsset>("IndoorWalkGrid").text;
            var floor1 = new Vector3(-5.7651f, IndoorWalkGrid.ForFloor(grid, 1).FloorY + 1.5f, 20f);
            var floor2 = new Vector3(-5.7651f, IndoorWalkGrid.ForFloor(grid, 2).FloorY + 1.5f, 20f);
            var session = Field<IndoorArSession>(runner, "_session");
            var sign = new IndoorRoomLandmark("VEC120", "VEC", "floor_1");
            session.OnArSupport(true);
            session.OnAuthenticated();
            double clock = 0;
            session.PressureClock = () => clock;
            for (; clock < 15; clock++) session.OnPressure(1000f, clock);
            session.OnSignConfirmed(sign);
            camera.transform.localPosition = floor1;
            localizer.CompleteLocalized(0.73f);
            Assert.AreEqual(IndoorArState.Pinned, session.State);
            Call(runner, "Update");
            camera.transform.localPosition = floor2;
            Call(runner, "Update");
            Assert.AreSame(sign, session.FloorSign, "tracked height does not supersede a fresh sign");
            for (; clock < 30; clock++) session.OnPressure(999.53f, clock);
            Assert.IsNull(session.FloorSign, "the settled one-storey pressure change supersedes the sign");

            Call(runner, "Update");
            Assert.That(diagnostics, Does.Contain("[IndoorAr] floor change from=1 to=2 eyeM=1.5-2.0 source=barometer"));

            state.Invoke(null, new object[] { UnityEngine.XR.ARFoundation.ARSessionState.SessionInitializing });
            Call(runner, "Update");
            Assert.AreEqual(IndoorArState.Localizing, session.State);
            var candidate = new GameObject("VPS candidate").transform;
            candidate.SetParent(_host.transform, false);
            Assert.IsTrue((bool)Call(runner, "IsCandidateMultiSetPoseAllowed", candidate),
                "a floor-2 VPS pose after the climb is not a conflict");

            session.OnSignConfirmed(sign);
            LogAssert.Expect(LogType.Log, "[IndoorAr] floor conflict sign=1 pose=2");
            Assert.IsFalse((bool)Call(runner, "IsCandidateMultiSetPoseAllowed", candidate),
                "a sign read after the climb is fresh floor evidence");
            session.OnLocalized();
            Call(runner, "UpdateHud");
            Assert.IsTrue(diagnostics.Any(line => line.StartsWith("[IndoorAr] floor change from=2 to=1 ")
                && line.EndsWith(" source=sign")));
        }
        finally { state.Invoke(null, new object[] { previous }); }
    }

    [Test]
    public void LocalizationModeDefaultsToMultiSet()
    {
        var localizer = _host.AddComponent<RunnerFakeLocalizer>();
        var runner = _host.AddComponent<IndoorArRunner>();
        runner.Configure(localizer, _pinPrefab, _host.AddComponent<Camera>());
        runner.SetSignCalibration(IndoorSignPoseTests.ValidatedHere(out _, out _));
        localizer.DeferAnswer = true;
        ((IEnumerator)Call(runner, "Start")).MoveNext();
        var session = Field<IndoorArSession>(runner, "_session");
        session.OnArSupport(true);
        Field<IIndoorArLocalizer>(runner, "_localizer").Authenticate();
        Assert.AreEqual(IndoorArState.Localizing, session.State);
        Assert.AreEqual(1, localizer.AttemptCount);
    }

    [TestCase(2, "VECstairsF2B", 3, "VEC301", "stairs")]
    [TestCase(2, "VECelev2", 3, "VEC301", "elevator")]
    [TestCase(2, "VECelev2", 1, "VEC119", "elevator")]
    [TestCase(1, "VECelev1", 2, "VEC217", "elevator")]
    [TestCase(3, "VECelev3", 2, "VEC217", "elevator")]
    [TestCase(3, "VECstairsF3A", 2, "VEC217", "stairs")]
    [TestCase(3, "VECstairsF3A", 5, "VEC523", "stairs")]
    [TestCase(5, "VECstairsF5A", 3, "VEC331", "stairs")]
    [TestCase(3, "VECstairsF3B", 5, "VEC523", "elevator", true)]
    [TestCase(5, "VECelev5", 3, "VEC331", "elevator", true)]
    public void CrossFloorNavigationFollowsTheSelectedConnectorThroughItsLanding(
        int fromFloor, string startId, int toFloor, string room, string connectorType, bool stepFree = false)
    {
        var directory = System.IO.File.ReadAllText(
            System.IO.Path.Combine(Application.dataPath, "IndoorNavigation/Data/vec_floors12345.json"));
        var ocr = _host.AddComponent<IndoorRoomMlKitOcr>();
        ocr.Configure(null, new TextAsset(directory));
        var usePressure = stepFree && fromFloor == 5;
        var signFirst = stepFree && !usePressure;
        var runner = Runner(signFirst ? IndoorLocalizationMode.SignFirst : IndoorLocalizationMode.MultiSet);
        runner.FrameDeltaS = () => SimulatedFrameS;
        var diagnostics = new List<string>();
        runner.DiagnosticSink = diagnostics.Add;
        var request = JsonUtility.FromJson<IndoorArRequest>(_request);
        var door = IndoorRoomIdentityMatcher.MatchSign(room, directory).Landmark.DoorPositionInMap;
        request.floor = toFloor.ToString();
        request.room = room.Substring(3);
        request.stepFree = stepFree;
        request.doorKey = room;
        request.position = new IndoorArVector3 { x = door.x, y = door.y, z = door.z };
        IndoorArBridge.EditorRequestJson = JsonUtility.ToJson(request);
        var grids = IndoorWalkGrid.LoadFloors(Resources.Load<TextAsset>("IndoorWalkGrid").text);
        var camera = new GameObject("AR Camera", typeof(Camera)).GetComponent<Camera>();
        camera.transform.SetParent(_host.transform, false);
        runner.Configure(_host.GetComponent<RunnerFakeLocalizer>(), _pinPrefab, camera);

        var connectors = IndoorRoomIdentityMatcher.FloorConnectors(directory, fromFloor);
        var origin = connectors.Single(c => c.Id == startId).PositionInMap;
        var x = grids[fromFloor].ColumnOf(origin.x);
        var z = grids[fromFloor].RowOf(origin.z);
        // Start on a walkable cell next to the connector marker.
        Assert.IsTrue(grids[fromFloor].TryApproach(origin, out var startCell));
        var start = startCell + Vector3.up * 1.5f;
        camera.transform.position = start;
        ((IEnumerator)Call(runner, "Start")).MoveNext();
        var session = Field<IndoorArSession>(runner, "_session");
        session.OnArSupport(true);
        Field<IIndoorArLocalizer>(runner, "_localizer").Authenticate();
        if (signFirst) Field<SignFirstLocalizer>(runner, "_signFirst").Tick(SignFirstLocalizer.HoldS);
        double clock = 0;
        if (usePressure)
        {
            session.PressureClock = () => clock;
            for (; clock < 15; clock++) session.OnPressure(1000f, clock);
            Call(runner, "Update"); // anchor the departure floor from the accepted fix and settled pressure
        }
        Assert.AreEqual(IndoorArState.Pinned, session.State);
        runner.GetType().GetField("_pinnedFor", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(runner, LiveDoorHud.LocationFoundHoldS);

        Call(runner, "UpdateHud");
        var route = Plan(runner).Route;
        Assert.IsNotNull(route);
        var pin = Field<Transform>(runner, "_pin");
        var selected = connectors.Single(c => c.PositionInMap == pin.position);
        if (connectorType == "elevator" && !stepFree) // stairs may legitimately win beside both, so only an elevator case proves the landing check
            Assert.AreEqual(startId, selected.Id, "the elevator the user stands at is not skipped for the stairs");
        if (stepFree) Assert.AreEqual("elevator", selected.Type);
        if (connectorType == "stairs" && Math.Abs(fromFloor - toFloor) > 1)
            Assert.AreEqual("stairs", selected.Type);
        var connectorId = selected.Id.Replace(fromFloor.ToString(), toFloor.ToString());
        var hudArea = Field<IndoorHud>(runner, "_hud").transform.Find("HUD Canvas/Safe area");
        StringAssert.Contains(" · to Floor " + toFloor, hudArea.Find("Pin label")
            .GetComponentInChildren<UnityEngine.UI.Text>().text);
        AssertGuiding(runner);
        CollectionAssert.Contains(Labels(runner), IndoorHudText.CurrentFloorLine(fromFloor));
        CollectionAssert.Contains(Labels(runner), "Next: take the " + selected.Type + " to Floor " + toFloor);

        // Far off the scan the camera cannot snap to a walkable cell, so there is no route and no guidance.
        camera.transform.position = startCell + new Vector3(200f, 1.5f, 0f);
        Call(runner, "UpdateHud");
        Assert.IsNull(Plan(runner).Route);
        Assert.IsNull(hudArea.Find("Guide arrow"));
        AssertPath(runner, false);
        Assert.IsFalse(pin.gameObject.activeSelf);
        Assert.IsFalse(hudArea.Find("Docked pin").gameObject.activeSelf);
        Assert.IsFalse(hudArea.Find("Pin label").gameObject.activeSelf);
        camera.transform.position = start;
        Call(runner, "UpdateHud");
        AssertGuiding(runner);
        Assert.IsTrue(hudArea.Find("Pin label").gameObject.activeSelf);
        Assert.AreSame(route, Plan(runner).Route, "walking off and back does not rebuild the plan");

        var stairs = Plan(runner).StairsRoute;
        var scanOnStairs = selected.Type == "stairs" && fromFloor == 3 && toFloor == 5;
        if (selected.Type == "stairs")
        {
            camera.transform.position = (stairs.Points[1] + stairs.Points[2]) * .5f + Vector3.up * 1.6f;
            Call(runner, "UpdateHud");
            Assert.AreSame(stairs.Points, Plan(runner).Route, "the cached three-dimensional flight is active");
            CollectionAssert.Contains(Labels(runner), $"I'm on Floor {toFloor}");
            if (scanOnStairs)
            {
                var started = Field<float>(runner, "_sessionStarted");
                var sign = IndoorRoomIdentityMatcher.MatchSign("VEC 499", directory);
                Call(runner, "OnSignRead", "VEC 499", sign, started, null);
                Call(runner, "OnSignRead", "VEC 499", sign, started, null);
                Assert.AreEqual(4, session.EvidenceFloor);
                Assert.AreEqual(IndoorArState.Pinned, session.State, "an OCR floor change does not interrupt a tracked flight");
            }
            Assert.AreEqual(1, _host.GetComponent<RunnerFakeLocalizer>().AttemptCount);
        }

        var landing = IndoorRoomIdentityMatcher.FloorConnectors(directory, toFloor)
            .Single(c => c.Id == connectorId).PositionInMap;
        Assert.IsTrue(grids[toFloor].TryApproach(landing, out var landingCell));
        if (selected.Type == "stairs") landingCell = stairs.Points[^1];
        camera.transform.position = landingCell + Vector3.up * 1.5f;
        camera.transform.LookAt(door);
        Call(runner, "UpdateHud");
        if (selected.Type == "elevator")
        {
            var localizer = _host.GetComponent<RunnerFakeLocalizer>();
            Assert.IsNull(Plan(runner).Route, "the pending exit has no route");
            // Exercise the existing localization fallback beyond the lobby snap radius.
            var beyondLobby = landingCell + ElevatorLobbyDirection * 1.5f;
            camera.transform.position = beyondLobby + Vector3.up * 1.5f;
            AssertPath(runner, false);
            CollectionAssert.Contains(Labels(runner), "Take the elevator");
            Assert.AreEqual(1, localizer.AttemptCount);

            localizer.DeferAnswer = true;
            const string wrongFloorPrompt = "This is the 4th floor. Take the elevator to the 3rd floor.";
            if (usePressure)
            {
                void SettleAt(float pressure)
                {
                    var until = clock + 12;
                    for (; clock < until; clock++) session.OnPressure(pressure, clock);
                    Call(runner, "Update");
                }

                camera.transform.position = new Vector3(beyondLobby.x, grids[4].FloorY + 1.5f, beyondLobby.z);
                for (; clock < 20; clock++) session.OnPressure(1000f + .16f * (float)(clock - 14), clock);
                Call(runner, "Update");
                CollectionAssert.DoesNotContain(Labels(runner), wrongFloorPrompt);
                Assert.AreEqual(1, localizer.AttemptCount, "no request while the elevator is moving");
                AssertPath(runner, false);

                SettleAt(1000.47f);
                CollectionAssert.Contains(Labels(runner), wrongFloorPrompt);
                Assert.AreEqual(1, localizer.AttemptCount, "no request on the wrong floor");
                AssertPath(runner, false);

                camera.transform.position = beyondLobby + Vector3.up * 1.5f;
                SettleAt(1000.94f);
            }
            else session.OnSignFloor(toFloor, door);
            Call(runner, "Update");
            Assert.AreEqual(IndoorArState.Localizing, session.State);
            Assert.AreEqual(2, localizer.AttemptCount, "one relocalization after arrival evidence");
            CollectionAssert.DoesNotContain(Labels(runner), wrongFloorPrompt);
            if (!signFirst) Assert.AreEqual(1, localizer.ElevatorExitCalls);
            Assert.AreEqual(toFloor, session.HintFloor(out var position));
            Assert.AreEqual(usePressure ? (Vector3?)null : door, position);
            AssertPath(runner, false);

            localizer.CompleteLocalized(.73f);
            camera.transform.position = landingCell + Vector3.up * 1.5f;
            Call(runner, "Update");
            Assert.AreEqual(IndoorArState.Pinned, session.State);
            var exit = Plan(runner).Route;
            Assert.IsNotNull(exit);
            Assert.AreEqual(landingCell, exit[0]);
            camera.transform.position = exit[1] + Vector3.up * 1.5f;
            Call(runner, "Update");
            Assert.AreSame(exit, Plan(runner).Route, "walking keeps the cached exit leg");
            Assert.AreEqual(2, localizer.AttemptCount);
            camera.transform.position = landingCell + Vector3.up * 1.5f;
            Call(runner, "UpdateHud");
        }
        Assert.IsNotNull(Plan(runner).Route);
        if (selected.Type == "stairs")
        {
            Assert.AreSame(stairs.Exit, Plan(runner).Route, "the destination hallway was planned at launch");
            CollectionAssert.DoesNotContain(Labels(runner), $"I'm on Floor {toFloor}", "the landing was detected without a tap");
        }
        Assert.IsNull(Plan(runner).FloorChange);
        var mapSpace = _host.GetComponent<RunnerFakeLocalizer>().MapSpace;
        Assert.AreEqual(mapSpace.TransformPoint(door), pin.position);
        Assert.IsTrue(pin.gameObject.activeSelf);
        AssertGuiding(runner);
        if (scanOnStairs)
        {
            Assert.AreEqual(toFloor, session.EvidenceFloor, "the landing supersedes the earlier OCR floor");
        }
        Assert.AreEqual(1, Labels(runner).Count(t => t == IndoorHudText.CurrentFloorLine(toFloor)));
        Assert.IsNotNull(hudArea.Find("Floor banner"),
            "the banner follows the floor change");
        if (selected.Type == "stairs")
        {
            Call(runner, "UpdateHud");
            var landingLines = diagnostics.Where(line => line.StartsWith("[IndoorAr] stair landing ")).ToArray();
            Assert.AreEqual(1, landingLines.Length);
            StringAssert.StartsWith($"[IndoorAr] stair landing floor={toFloor} stairwell={stairs.Stairwell} missM=0.0-0.5 side=",
                landingLines[0]);
            Assert.IsTrue(diagnostics.Any(line => line.StartsWith("[IndoorAr] floor change ")
                && line.Contains($" to={toFloor} ") && line.EndsWith(" source=landing")));
        }
        if (stepFree)
        {
            Call(runner, "OnHudHere");
            Assert.AreEqual(IndoorArState.Arrived, session.State, "a step-free route can finish after the exit fix");
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void ReadingDestinationTwiceStopsTheRouteAndReportsArrivalWithoutAPose(bool stepFree)
    {
        if (stepFree)
            IndoorArBridge.EditorRequestJson = _request.Replace("\"schemaVersion\":1", "\"schemaVersion\":1,\"stepFree\":true");
        var runner = Runner();
        _host.GetComponent<RunnerFakeLocalizer>().DeferAnswer = true;
        ((IEnumerator)Call(runner, "Start")).MoveNext();
        var session = Field<IndoorArSession>(runner, "_session");
        session.OnArSupport(true);
        session.OnAuthenticated();
        var directory = System.IO.File.ReadAllText(
            System.IO.Path.Combine(Application.dataPath, "IndoorNavigation/Data/vec_floors12345.json"));
        var started = Field<float>(runner, "_sessionStarted");
        const string occupancy = "MAXIMUM OCCUPANCY FOR THIS\nROOM\n119\nPERSONS";
        foreach (var text in new[] { occupancy, occupancy })
        {
            Call(runner, "OnSignRead", text, IndoorRoomIdentityMatcher.MatchSign(text, directory), started, null);
            Assert.AreEqual(IndoorArState.Localizing, session.State);
            Assert.IsNull(session.FloorSign);
            Assert.AreEqual(0, session.EvidenceFloor);
        }
        var floors = Field<(int Floor, float Y)[]>(runner, "_floorHeights");
        var floorThreeEyeHeight = floors.Single(f => f.Floor == 3).Y + 1.5f;

        const string floorThreePlacard = "VEC 301\nMAXIMUM OCCUPANCY 119";
        var floorThreeMatch = IndoorRoomIdentityMatcher.MatchSign(floorThreePlacard, directory);
        Call(runner, "OnSignRead", floorThreePlacard, floorThreeMatch, started, null);
        Call(runner, "OnSignRead", floorThreePlacard, floorThreeMatch, started, null);
        Call(runner, "UpdateHud");
        Assert.AreEqual(IndoorArState.Localizing, session.State);
        Assert.AreEqual("VEC301", session.FloorSign?.Id);
        Assert.IsFalse(session.PoseConflictsWithSign(floorThreeEyeHeight, floors));
        Assert.IsTrue(session.PoseConflictsWithSign(floors.Single(f => f.Floor == 1).Y + 1.5f, floors));
        CollectionAssert.Contains(Labels(runner), "You're on the 3rd floor");
        CollectionAssert.Contains(Labels(runner), "VEC 119 is on Floor 1");

        const string firstRead = "VEC\n119";
        Call(runner, "OnSignRead", firstRead, IndoorRoomIdentityMatcher.MatchSign(firstRead, directory), started, null);
        Assert.AreEqual(IndoorArState.Localizing, session.State);
        Call(runner, "OnSignRead", "ROOM 119", IndoorRoomIdentityMatcher.MatchSign("ROOM 119", directory), started, null);
        Assert.AreEqual(IndoorArState.Arrived, session.State);
        Assert.IsNull(Plan(runner).Route);
        var hud = Field<IndoorHud>(runner, "_hud");
        Assert.IsNull(hud.transform.Find("HUD Canvas/Safe area/Guide arrow"));
        AssertPath(runner, false);
        CollectionAssert.Contains(Labels(runner), "You've arrived");
        Call(runner, "PostStatus");
        StringAssert.Contains("\"localized\":false", IndoorArBridge.LastStatusJson);
        StringAssert.DoesNotContain("\"pose\"", IndoorArBridge.LastStatusJson);
        hud.transform.Find("HUD Canvas/Safe area/Arrival card/Done").GetComponent<UnityEngine.UI.Button>().onClick.Invoke();
        StringAssert.Contains("\"status\":\"arrived\"", session.ResultJson);
    }

    static string[] Labels(IndoorArRunner runner) =>
        runner.GetComponentsInChildren<UnityEngine.UI.Text>().Select(t => t.text).ToArray();

    static readonly string VecDirectory = System.IO.File.ReadAllText(
        System.IO.Path.Combine(Application.dataPath, "IndoorNavigation/Data/vec_floors12345.json"));

    // A MultiSet session waiting on its first answer, and a way to feed it OCR frames.
    (IndoorArSession Session, Action<string> Read) LocalizingWithSigns()
    {
        var runner = Runner();
        _host.GetComponent<RunnerFakeLocalizer>().DeferAnswer = true;
        ((IEnumerator)Call(runner, "Start")).MoveNext();
        var session = Field<IndoorArSession>(runner, "_session");
        session.OnArSupport(true);
        session.OnAuthenticated();
        Assert.AreEqual(IndoorArState.Localizing, session.State);
        var started = Field<float>(runner, "_sessionStarted");
        return (session, text => Call(runner, "OnSignRead", text,
            IndoorRoomIdentityMatcher.MatchSign(text, VecDirectory), started, null));
    }

    static Vector3 DoorOf(string room) => IndoorRoomIdentityMatcher.MatchSign(room, VecDirectory).Landmark.DoorPositionInMap;

    [Test]
    public void ABareDoorPlateGivesTheMultiSetFloorAndPositionHint()
    {
        // IMG_5539: plate 425 over the room name, beside a flyer whose numbers are not rooms.
        const string plate = "425\nAssistive\nTechnology Lab\nCollege of Engineering\nCHLS 390\nWINTER 2027 (4 WEEKS)";
        var (session, read) = LocalizingWithSigns();
        read(plate);
        read(plate);
        Assert.AreEqual(4, session.HintFloor(out var position));
        Assert.AreEqual(DoorOf("VEC 425"), position);
        Assert.AreEqual("VEC425", session.SignRoom?.Id);
    }

    [TestCase("VEC 512")]
    [TestCase("VEC\n512")]
    public void ARoomMissingFromTheDirectoryStillGivesTheFloorHint(string text)
    {
        var (session, read) = LocalizingWithSigns();
        Assert.AreEqual(IndoorRoomMatchStatus.NoMatch, IndoorRoomIdentityMatcher.MatchSign(text, VecDirectory).Status);
        read(text);
        Assert.AreEqual(0, session.HintFloor(out _), "one read is not confirmed");
        read(text);
        Assert.AreEqual(5, session.HintFloor(out var position));
        Assert.IsNull(position, "only a directory room gives a position");
        Assert.IsNull(session.SignRoom);
    }

    [Test]
    public void ADirectoryRoomIsPreferredAndAddsItsDoorAsThePositionHint()
    {
        var (session, read) = LocalizingWithSigns();
        read("VEC 512");
        read("VEC 524");
        Assert.AreEqual(5, session.HintFloor(out var position), "a sweep across two signs on one floor confirms it");
        Assert.IsNull(position);
        read("VEC 523");
        Assert.AreEqual(5, session.HintFloor(out position), "the sweep keeps confirming");
        Assert.IsNull(position, "one read of a directory room is not that room yet");
        read("VEC 523");
        Assert.AreEqual(5, session.HintFloor(out position));
        Assert.AreEqual(DoorOf("VEC523"), position);
        Assert.AreEqual("VEC523", session.SignRoom.Id);
    }

    [Test]
    public void AFrameWithNumbersOnTwoFloorsIsIgnored()
    {
        var (session, read) = LocalizingWithSigns();
        read("VEC 312\nVEC 523");
        read("VEC 312\nVEC 523");
        Assert.AreEqual(0, session.HintFloor(out _));
        read("VEC 331");
        read("VEC 301\nVEC 119");
        read("VEC 331");
        Assert.AreEqual(3, session.HintFloor(out var position), "the ignored frame did not reset the count");
        Assert.AreEqual(DoorOf("VEC331"), position);
    }

    [Test]
    public void AConfirmedSignReanchorsTheBarometerAndChangesTheNextHint()
    {
        var (session, read) = LocalizingWithSigns();
        double clock = 0;
        session.PressureClock = () => clock;
        for (var i = 1; i <= 21; i++) session.OnPressure(1000f, clock = i);
        read("VEC 523");
        read("VEC 523");
        Assert.AreEqual(5, session.HintFloor(out var position));
        Assert.AreEqual(DoorOf("VEC523"), position);

        for (var i = 22; i <= 45; i++) session.OnPressure(999.4f, clock = i); // walked down two storeys, settled
        Assert.AreEqual(IndoorBarometerStatus.Moved, session.Fusion.Barometer.Status(clock));
        session.HintFloor(out position);
        Assert.IsNull(position, "the moved pressure expired the sign");

        read("VEC 312");
        read("VEC 312");
        Assert.AreEqual(IndoorBarometerStatus.Unchanged, session.Fusion.Barometer.Status(clock), "anchored at the new sign");
        Assert.AreEqual(3, session.HintFloor(out position));
        Assert.IsNull(position);
    }

    (IndoorArRunner Runner, Transform Camera, IndoorWalkGrid Grid) StartConnectorRoute(int floor = 3, bool stepFree = false,
        int destinationFloor = 0, string destinationRoom = null, string startConnector = null, Action<string> diagnostics = null)
    {
        var request = JsonUtility.FromJson<IndoorArRequest>(_request);
        request.stepFree = stepFree;
        if (destinationFloor > 0)
        {
            var door = DoorOf(destinationRoom);
            request.floor = destinationFloor.ToString();
            request.room = destinationRoom.Substring(3);
            request.doorKey = destinationRoom;
            request.position = new IndoorArVector3 { x = door.x, y = door.y, z = door.z };
        }
        IndoorArBridge.EditorRequestJson = JsonUtility.ToJson(request);
        _host.AddComponent<IndoorRoomMlKitOcr>().Configure(null, new TextAsset(VecDirectory));
        var runner = Runner();
        runner.DiagnosticSink = diagnostics;
        var localizer = _host.GetComponent<RunnerFakeLocalizer>();
        localizer.MapSpace = new GameObject("Map origin").transform;
        localizer.MapSpace.SetParent(_host.transform, false);
        var camera = new GameObject("AR camera", typeof(Camera)).transform;
        camera.SetParent(_host.transform, false);
        runner.Configure(localizer, _pinPrefab, camera.GetComponent<Camera>());
        var grid = IndoorWalkGrid.ForFloor(Resources.Load<TextAsset>("IndoorWalkGrid").text, floor);
        var lobby = IndoorRoomIdentityMatcher.FloorConnectors(VecDirectory, floor)
            .Single(c => c.Id == (startConnector ?? $"VECelev{floor}"));
        Assert.IsTrue(grid.TryApproach(lobby.PositionInMap, out var start));
        camera.position = start + Vector3.up * 1.5f;
        ((IEnumerator)Call(runner, "Start")).MoveNext();
        var session = Field<IndoorArSession>(runner, "_session");
        session.OnArSupport(true);
        localizer.Authenticate();
        Assert.AreEqual(IndoorArState.Pinned, session.State);
        Call(runner, "UpdateHud");
        return (runner, camera, grid);
    }

    static void TapConnector(IndoorArRunner runner, string label)
    {
        var button = runner.GetComponentsInChildren<UnityEngine.UI.Button>()
            .SingleOrDefault(b => b.GetComponentInChildren<UnityEngine.UI.Text>()?.text == label);
        Assert.IsNotNull(button, label);
        button.onClick.Invoke();
        Call(runner, "UpdateHud");
    }

    [Test]
    public void SwitchConnectorReplansBothWaysFromCurrentPoseToSameRoom()
    {
        var diagnostics = new List<string>();
        var (runner, camera, grid) = StartConnectorRoute(diagnostics: diagnostics.Add);
        Assert.AreEqual(1, Plan(runner).ElevatorLeg?.To);
        Assert.IsTrue(grid.TryApproach(DoorOf("VEC331"), out var current));
        Assert.Greater(Vector3.Distance(camera.position, current), 2f);
        camera.position = current + Vector3.up * 1.5f;

        TapConnector(runner, "Use stairs");

        var stairs = Plan(runner).StairsRoute;
        Assert.IsNotNull(stairs.Points);
        Assert.Less(Vector3.Distance(current, stairs.Approach[0]), .5f);
        TapConnector(runner, "Use elevator");

        Assert.AreEqual(1, Plan(runner).ElevatorLeg?.To);
        Assert.Less(Vector3.Distance(current, Plan(runner).ElevatorLeg.Approach[0]), .5f);
        CollectionAssert.Contains(Labels(runner), "Use stairs");
        Assert.AreEqual("119", Field<IndoorArSession>(runner, "_session").Request.room);

        Call(runner, "UpdateHud");
        CollectionAssert.AreEqual(new[]
        {
            "[IndoorAr] route planned from=3 destination=1 connector=elevator",
            "[IndoorAr] route planned from=3 destination=1 connector=stairs",
            "[IndoorAr] route planned from=3 destination=1 connector=elevator",
        }, diagnostics.Where(line => line.StartsWith("[IndoorAr] route planned ", StringComparison.Ordinal)));
    }

    [TestCase(3, 4, "VEC418", "A")]
    [TestCase(3, 4, "VEC418", "B")]
    [TestCase(4, 3, "VEC321", "A")]
    [TestCase(4, 3, "VEC321", "B")]
    public void DepartureElevatorLobbyGivesTheInstructionAndResolvesTheChoice(
        int floor, int destinationFloor, string room, string car)
    {
        var (runner, camera, grid) = StartConnectorRoute(floor, destinationFloor: destinationFloor, destinationRoom: room);
        Assert.AreEqual(floor, Plan(runner).ElevatorLeg?.From);
        var session = Field<IndoorArSession>(runner, "_session");
        double now = 0;
        session.PressureClock = () => now;
        for (; now < 15; now++) session.OnPressure(1000f, now);
        session.OnTrackedPose(camera.position.y, Field<(int Floor, float Y)[]>(runner, "_floorHeights"));
        Assert.AreEqual(floor, session.SettledBarometerFloor);
        Assert.AreEqual(IndoorFloorTrend.None, session.FloorTrend);
        typeof(IndoorArRunner).GetField("_pinnedFor", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(runner, LiveDoorHud.LocationFoundHoldS);
        IndoorHudView view = null;
        Field<IndoorHud>(runner, "_hud").Shown += (shown, _) => view = shown;
        var door = IndoorRoomIdentityMatcher.FloorConnectors(VecDirectory, floor)
            .Single(c => c.Id == $"VECelev{floor}{car}").PositionInMap;
        door.y = grid.FloorY + 1.5f;

        void AssertLobbyInstruction(Vector3 position)
        {
            camera.position = position;
            Call(runner, "UpdateHud");
            Assert.IsTrue(float.IsFinite(view.StairsApproachM));
            Assert.IsTrue(float.IsFinite(view.ElevatorApproachM));
            Assert.AreEqual("Take the elevator", view.Title);
            Assert.AreEqual(IndoorRoutePlan.Elevator, view.ConnectorUsed);
            Assert.IsFalse(view.ShowArrow);
            Assert.IsFalse(view.OffRoute);
        }

        var inCar = door - 1.4f * ElevatorLobbyDirection;
        Assert.IsFalse(grid.TryApproach(inCar, out _));
        AssertLobbyInstruction(inCar);
        Assert.IsFalse(view.FollowingRoute);
        AssertLobbyInstruction(door);

        camera.position = inCar + Vector3.up;
        Call(runner, "UpdateHud");
        Assert.AreEqual(floor, session.SettledBarometerFloor);
        Assert.AreNotEqual("Take the elevator", view.Title);
        Assert.IsNull(view.ConnectorUsed);
    }

    [TestCase(2, true)]
    [TestCase(1, false)]
    public void ConnectorSwitchHiddenForStepFreeAndSameFloorRoutes(int floor, bool stepFree)
    {
        var (runner, _, _) = StartConnectorRoute(floor, stepFree);
        Assert.IsNotNull(Plan(runner).Route);
        CollectionAssert.DoesNotContain(Labels(runner), "Use stairs");
        CollectionAssert.DoesNotContain(Labels(runner), "Use elevator");
    }

    [Test]
    public void SustainedDriftReplansOnceFromTheCurrentPoseAndKeepsTheTripStepFree()
    {
        var (runner, camera, grid) = StartConnectorRoute(stepFree: true);
        double clock = 0;
        runner.RouteClock = () => clock;
        var original = Plan(runner).Route;
        var onRoute = camera.position;
        Assert.IsTrue(grid.TryApproach(DoorOf("VEC331"), out var drift));
        Assert.Greater(Vector3.Distance(original[0], drift), 4f);

        void Frame(double elapsed)
        {
            clock += elapsed;
            Call(runner, "Update");
        }

        camera.position = drift + Vector3.up * 1.5f;
        Frame(0d);
        Frame(1.9d);
        Assert.AreSame(original, Plan(runner).Route);

        camera.position = onRoute;
        Frame(.05d);
        camera.position = drift + Vector3.up * 1.5f;
        Frame(.05d);
        Frame(1.9d);
        Assert.AreSame(original, Plan(runner).Route, "returning to the route resets the hold");
        Frame(.2d);

        var replacement = Plan(runner).Route;
        Assert.IsNotNull(replacement);
        Assert.AreNotSame(original, replacement);
        Assert.Less(Vector3.Distance(drift, replacement[0]), .5f);
        Assert.AreEqual(1, Plan(runner).ElevatorLeg?.To);
        Assert.IsNull(Plan(runner).StairsRoute.Points);
        Frame(2.1d);
        Assert.AreSame(replacement, Plan(runner).Route);
    }

    [Test]
    public void StairsRouteLogsTheStairwellOnPlanAndOnDriftReplan()
    {
        var diagnostics = new List<string>();
        var (runner, camera, grid) = StartConnectorRoute(floor: 3, destinationFloor: 5, destinationRoom: "VEC523",
            startConnector: "VECstairsF3A", diagnostics: diagnostics.Add);
        var stairs = Plan(runner).StairsRoute;
        Assert.IsNotNull(stairs.Points, "floor 3 to 5 goes by the stairs");
        var planLine = IndoorArDiagnostics.RouteStairwellLine(stairs.Stairwell, "plan");
        CollectionAssert.Contains(diagnostics, planLine);

        // Pin the stairs preference so the drift replan must pick them too.
        TapConnector(runner, "Use elevator");
        TapConnector(runner, "Use stairs");
        Assert.AreEqual(2, diagnostics.FindAll(line => line == planLine).Count, "each stairs plan names the stairwell");

        double clock = 0;
        runner.RouteClock = () => clock;
        Assert.IsTrue(grid.TryApproach(DoorOf("VEC330"), out var drift));
        Assert.Greater(Vector3.Distance(stairs.Approach[0], drift), 4f);
        camera.position = drift + Vector3.up * 1.5f;
        clock = 0;
        Call(runner, "Update");
        clock = 1.9;
        Call(runner, "Update");
        Assert.IsFalse(diagnostics.Contains(IndoorArDiagnostics.RouteStairwellLine(stairs.Stairwell, "drift-replan")),
            "the replan waits out the drift hold");
        clock = 2.1;
        Call(runner, "Update");

        var replanned = Plan(runner).StairsRoute;
        Assert.IsNotNull(replanned.Points, "the drift replan keeps the stairs");
        CollectionAssert.Contains(diagnostics, IndoorArDiagnostics.RouteStairwellLine(replanned.Stairwell, "drift-replan"));
    }

    [TestCase("stairs")]
    [TestCase("elevator")]
    public void UnavailableConnectorKeepsCurrentRouteAndExplainsWhy(string unavailable)
    {
        // Floor 2's scanned hallway does not connect to either stair landing.
        var diagnostics = new List<string>();
        var (runner, _, _) = StartConnectorRoute(unavailable == "stairs" ? 2 : 3, diagnostics: diagnostics.Add);
        if (unavailable == "elevator")
        {
            TapConnector(runner, "Use stairs");
            _host.GetComponent<IndoorRoomMlKitOcr>().Configure(null, new TextAsset("{\"objects\":[]}"));
        }
        var route = Plan(runner).Route;
        int PlanLogs() => diagnostics.Count(line => line.StartsWith("[IndoorAr] route planned ", StringComparison.Ordinal));
        var plansBeforeTap = PlanLogs();

        TapConnector(runner, "Use " + unavailable);

        Assert.IsNotNull(route);
        Assert.AreSame(route, Plan(runner).Route);
        CollectionAssert.Contains(Labels(runner), "No " + unavailable + " route from here");
        CollectionAssert.Contains(Labels(runner), "Use " + unavailable);
        Assert.AreEqual(plansBeforeTap, PlanLogs());
    }

    // Device run 2026-12-02 13:00: floor 1 to VEC 330 (floor 3) by elevator. Pinned on floor 1 with the
    // elevator leg planned; the camera is then moved to poseFloor beside the VEC 330 door.
    (IndoorArRunner Runner, IndoorArSession Session, RunnerFakeLocalizer Localizer, Transform Camera) RideToVec330(int poseFloor)
    {
        var request = JsonUtility.FromJson<IndoorArRequest>(_request);
        var door = DoorOf("VEC330");
        request.floor = "3";
        request.room = "330";
        request.doorKey = "VEC330";
        request.stepFree = true;
        request.position = new IndoorArVector3 { x = door.x, y = door.y, z = door.z };
        IndoorArBridge.EditorRequestJson = JsonUtility.ToJson(request);
        var ocr = _host.AddComponent<IndoorRoomMlKitOcr>();
        ocr.Configure(null, new TextAsset(VecDirectory));
        var runner = Runner();
        var localizer = _host.GetComponent<RunnerFakeLocalizer>();
        localizer.MapSpace = new GameObject("Map origin").transform;
        localizer.MapSpace.SetParent(_host.transform, false);
        var grids = IndoorWalkGrid.LoadFloors(Resources.Load<TextAsset>("IndoorWalkGrid").text);
        var lobby = IndoorRoomIdentityMatcher.FloorConnectors(VecDirectory, 1).Single(c => c.Id == "VECelev1").PositionInMap;
        Assert.IsTrue(grids[1].TryApproach(lobby + new Vector3(3f, 0f, 0f), out var start));
        var camera = new GameObject("AR camera", typeof(Camera)).transform;
        camera.SetParent(_host.transform, false);
        camera.position = start + Vector3.up * 1.5f;
        runner.Configure(localizer, _pinPrefab, camera.GetComponent<Camera>());
        ((IEnumerator)Call(runner, "Start")).MoveNext();
        var session = Field<IndoorArSession>(runner, "_session");
        session.OnArSupport(true);
        localizer.Authenticate();
        localizer.CompleteLocalized(.73f);
        Call(runner, "Update");
        Assert.AreEqual(IndoorArState.Pinned, session.State);
        Assert.AreEqual(1, Plan(runner).ElevatorLeg?.From, "route planned from=1 destination=3 connector=elevator");
        Assert.AreEqual(3, Plan(runner).ElevatorLeg?.To);
        camera.position = new Vector3(door.x + .8f, grids[poseFloor].FloorY + 1.5f, door.z);
        Call(runner, "Update");
        return (runner, session, localizer, camera);
    }

    void ReadTwice(IndoorArRunner runner, string text)
    {
        var match = IndoorRoomIdentityMatcher.MatchSign(text, VecDirectory);
        Assert.AreEqual(IndoorRoomMatchStatus.Matched, match.Status);
        var started = Field<float>(runner, "_sessionStarted");
        Call(runner, "OnSignRead", text, match, started, null);
        Call(runner, "OnSignRead", text, match, started, null);
    }

    // IMG_5547: the destination plate arrives while the elevator leg still awaits its exit fix,
    // but the HUD keeps the elevator card, so the arrival card (and its Done button) never shows.
    [TestCase(2, TestName = "SignArrivalAwaitingElevatorExitShowsArrival(pose on floor 2)")]
    [TestCase(3, TestName = "SignArrivalAwaitingElevatorExitShowsArrival(pose on floor 3)")]
    public void SignArrivalAwaitingElevatorExitShowsArrival(int poseFloor)
    {
        var (runner, session, _, _) = RideToVec330(poseFloor);
        Assert.IsTrue(Plan(runner).ElevatorLeg.AwaitingExit);
        ReadTwice(runner, "330");
        Call(runner, "Update");
        Assert.AreEqual(IndoorArState.Arrived, session.State, "log: state=Arrived");
        CollectionAssert.DoesNotContain(Labels(runner), "Go up to Floor 3", "IMG_5547: elevator card after arrival");
        CollectionAssert.Contains(Labels(runner), "Found the VEC 330 sign · Floor 3");
        var hud = Field<IndoorHud>(runner, "_hud");
        var done = hud.transform.Find("HUD Canvas/Safe area/Arrival card/Done");
        Assert.IsNotNull(done);
        Assert.IsTrue(done.gameObject.activeInHierarchy);
        done.GetComponent<UnityEngine.UI.Button>().onClick.Invoke();
        StringAssert.Contains("\"status\":\"arrived\"", session.ResultJson);
    }

    // IMG_5546: on floor 3 with the exit fixed, one plate read as VEC201 (floor 2) resets the route and hints
    // MultiSet to floor 2; MultiSet obeys the hint (look-alike floors) and the route is re-planned from floor 2.
    [Test]
    public void OneOffFloorPlateAfterElevatorExitDoesNotReplanFromThatFloor()
    {
        var (runner, session, localizer, camera) = RideToVec330(3);
        ReadTwice(runner, "VEC326");
        Call(runner, "Update");
        Assert.AreEqual(IndoorArState.Pinned, session.State, "log: exit fix floor=3");
        Assert.IsFalse(Plan(runner).ElevatorLeg?.AwaitingExit ?? false, "exit confirmed");
        var attempts = localizer.AttemptCount;
        var route = Plan(runner).Route;

        localizer.DeferAnswer = true;
        ReadTwice(runner, "VEC201");
        if (localizer.AttemptCount > attempts)
        {
            // MultiSet answers inside the floor-2 hint band (log: floor=2 confidence=0.64, re-pin 17.22 m).
            var floorStep = IndoorWalkGrid.ForFloor(Resources.Load<TextAsset>("IndoorWalkGrid").text, 3).FloorY
                - IndoorWalkGrid.ForFloor(Resources.Load<TextAsset>("IndoorWalkGrid").text, 2).FloorY;
            localizer.MapSpace.position += Vector3.up * floorStep;
            localizer.CompleteLocalized(.64f);
        }
        Call(runner, "Update");
        Assert.AreNotEqual(2, Plan(runner).ElevatorLeg?.From,
            "IMG_5546: route planned from=2 destination=3 connector=elevator");
        Assert.AreEqual(attempts, localizer.AttemptCount, "the off-floor read never hints MultiSet");
        Assert.AreSame(route, Plan(runner).Route);
        Assert.AreEqual(3, session.EvidenceFloor);
    }

    [TestCase(false, TestName = "SecondDistinctPlateAfterElevatorExitRecoversToItsFloor")]
    [TestCase(true, TestName = "PlateBackedByBarometerStoreyChangeAfterElevatorExitRecoversToItsFloor")]
    public void CorroboratedOffFloorPlateAfterElevatorExitRecoversToItsFloor(bool usePressure)
    {
        var (runner, session, localizer, _) = RideToVec330(3);
        double clock = 0;
        session.PressureClock = () => clock;
        for (var i = 0; i <= 10; i++) session.OnPressure(1000f, clock = i);
        ReadTwice(runner, "VEC326");
        Call(runner, "Update");
        Assert.AreEqual(IndoorArState.Pinned, session.State);
        Assert.IsFalse(Plan(runner).ElevatorLeg.AwaitingExit);
        var attempts = localizer.AttemptCount;
        var floors = Field<(int Floor, float Y)[]>(runner, "_floorHeights");
        var floorTwoY = floors.Single(f => f.Floor == 2).Y;
        MultiSetHint? hint = null;
        localizer.DeferAnswer = true;
        localizer.AttemptStarted += _ => hint = localizer.HintProvider();

        ReadTwice(runner, "VEC201");
        ReadTwice(runner, "201");
        Assert.AreEqual(attempts, localizer.AttemptCount);
        if (usePressure)
        {
            for (var i = 11; i <= 22; i++) session.OnPressure(1000.47f, clock = i);
            ReadTwice(runner, "VEC201");
        }
        else ReadTwice(runner, "202");

        Assert.AreEqual(attempts + 1, localizer.AttemptCount);
        Assert.That(hint?.MinY, Is.EqualTo(floorTwoY - .3f));
        Assert.AreEqual(DoorOf(usePressure ? "VEC201" : "VEC202"), hint?.Position);
        localizer.MapSpace.position += Vector3.up * (floors.Single(f => f.Floor == 3).Y - floorTwoY);
        localizer.CompleteLocalized(.64f);
        Call(runner, "Update");
        Assert.AreEqual(IndoorArState.Pinned, session.State);
        Assert.AreEqual(2, Plan(runner).ElevatorLeg?.From);
    }

    [TestCase(.50f, 48.83f, 177.7f, 1, false)]
    [TestCase(.50f, 1f, 0f, 4, false)]
    // A sign says the pin is wrong, so a confident fix may move it far: drift recovery fires beyond 8 m.
    [TestCase(.80f, 5.1f, 0f, 4, true)]
    [TestCase(.80f, 1f, 21f, 4, true)]
    [TestCase(.70f, 20f, 0f, 4, true)]
    [TestCase(.93f, 10.5f, 177.7f, 4, true)]
    [TestCase(.93f, 4.5f, 0f, 3, false)]
    [TestCase(.60f, 4.9f, 19f, 4, true)]
    public void SignRecoveryRejectsUnreliableRepinsAndKeepsTheRetry(float confidence, float shift, float turn, int floor, bool accepts)
    {
        var (runner, session, localizer, candidate) = StartWithDeferredMultiSet(knownFloor: true);
        var diagnostics = new List<string>();
        runner.DiagnosticSink = diagnostics.Add;
        localizer.CompleteCandidate(candidate, .75f);
        Assert.AreEqual(IndoorArState.Pinned, session.State);
        double clock = 0;
        session.PressureClock = () => clock;
        for (; clock <= 10; clock++) session.OnPressure(1000f, clock);
        session.OnSignFloor(4);
        ReadTwice(runner, "VEC425");
        Assert.AreEqual(IndoorArState.Localizing, session.State);
        Assert.AreEqual(2, localizer.AttemptCount);
        Assert.AreEqual(4, session.SettledBarometerFloor);

        var camera = Field<Camera>(runner, "arCamera").transform;
        var floors = Field<(int Floor, float Y)[]>(runner, "_floorHeights");
        var y = floors.Single(f => f.Floor == floor).Y + 1.5f;
        var deltaY = camera.position.y - y;
        var candidateCamera = new Vector3(Mathf.Sqrt(shift * shift - deltaY * deltaY), y, 0f);
        candidate.rotation = Quaternion.Euler(0f, turn, 0f);
        candidate.position = camera.position - candidate.rotation * candidateCamera;

        localizer.CompleteCandidate(candidate, confidence);

        if (accepts)
        {
            Assert.AreEqual(IndoorArState.Pinned, session.State);
            Assert.AreEqual(candidate.position, localizer.MapSpace.position);
            Assert.AreEqual(candidate.rotation, localizer.MapSpace.rotation);
        }
        else
        {
            Assert.AreEqual(IndoorArState.Localizing, session.State);
            Assert.AreEqual(Vector3.zero, localizer.MapSpace.position);
            Assert.AreEqual(Quaternion.identity, localizer.MapSpace.rotation);
            Assert.AreEqual(4, session.PoseFloor(localizer.MapSpace.InverseTransformPoint(camera.position).y, floors));
            CollectionAssert.Contains(diagnostics,
                FormattableString.Invariant($"[IndoorAr] re-pin rejected confidence={confidence:0.00} shiftM={shift:0.00} turnDeg={turn:0.0} floor={floor}"));
            session.Tick(IndoorArSession.NoPoseRetryS);
            Assert.AreEqual(3, localizer.AttemptCount);
        }
    }

    // Pinned on the departure floor with the elevator leg just planned: 1 to 3 going up, 3 to 1 going down.
    (IndoorArRunner Runner, IndoorArSession Session, RunnerFakeLocalizer Localizer, int To) ElevatorLegStart(bool up)
    {
        if (up)
        {
            var (runner, session, localizer, _) = RideToVec330(1);
            return (runner, session, localizer, 3);
        }
        var (down, _, _) = StartConnectorRoute(3);
        Assert.AreEqual(1, Plan(down).ElevatorLeg?.To);
        return (down, Field<IndoorArSession>(down, "_session"), _host.GetComponent<RunnerFakeLocalizer>(), 1);
    }

    [TestCase(3, 0, .3f, true, false, TestName = "ElevatorExitAutoSnapsWithoutPressure")]
    [TestCase(3, 3, .3f, true, false, TestName = "ElevatorExitAutoSnapsWithMatchingPressureAfterSteppingOut")]
    [TestCase(2, 0, .3f, false, false, TestName = "ElevatorExitDoesNotAutoSnapOnWrongPoseFloor")]
    [TestCase(3, 2, .3f, false, false, TestName = "ElevatorExitDoesNotAutoSnapWithWrongPressureFloor")]
    [TestCase(3, 0, 3f, false, false, TestName = "ElevatorExitDoesNotAutoSnapAwayFromTheExit")]
    [TestCase(3, 0, -1.05f, false, false, TestName = "ElevatorExitDoesNotAutoSnapInsideTheCar")]
    [TestCase(3, 3, .3f, true, true, TestName = "ElevatorExitAutoSnapsWhilePressureSettlesOnTargetFloor")]
    [TestCase(3, 2, .3f, false, true, TestName = "ElevatorExitDoesNotAutoSnapWithUnsettledWrongStoreyEstimate")]
    [TestCase(2, 2, .3f, false, true, TestName = "ElevatorExitDoesNotAutoSnapAtAnIntermediateStop")]
    public void ElevatorAutoSnapRequiresTheTargetFloorAndLobby(int poseFloor, int pressureFloor, float lobbyOffset,
        bool snaps, bool settling)
    {
        var (runner, session, localizer, camera) = RideToVec330(1);
        var diagnostics = new List<string>();
        runner.DiagnosticSink = diagnostics.Add;
        runner.NetworkReachable = () => true;
        localizer.DeferAnswer = true;

        if (pressureFloor > 0)
        {
            double clock = 0;
            session.PressureClock = () => clock;
            for (; clock < 12; clock++) session.OnPressure(1000f, clock);
            Call(runner, "Update");
            var pressure = 1000f - .47f * (pressureFloor - 1);
            var until = settling ? 14 : 24;
            for (; clock < until; clock++) session.OnPressure(pressure, clock);
            Assert.IsTrue(session.Fusion.Barometer.HasAnchor);
            Assert.AreEqual(settling ? 0 : pressureFloor, session.Fusion.SettledBarometerFloor(clock));
        }

        var plan = Plan(runner);
        var elevator = plan.ElevatorLeg;
        var floorY = IndoorWalkGrid.ForFloor(Resources.Load<TextAsset>("IndoorWalkGrid").text, poseFloor).FloorY;
        var atExit = new Vector3(elevator.ExitMarker.x, floorY + 1.5f, elevator.ExitMarker.z);
        var map = localizer.MapSpace;
        var originalPosition = map.position;
        if (pressureFloor == elevator.To && !settling)
        {
            camera.position = atExit - ElevatorLobbyDirection * 1.05f;
            Call(runner, "Update");
            Call(runner, "Update");
            Assert.AreEqual(IndoorArState.Localizing, session.State, "the existing exit fix can wait for a pose");
            Assert.IsTrue(elevator.AwaitingExit, "matching pressure cannot snap the map while still in the car");
            Assert.AreEqual(originalPosition, map.position);
        }
        var previousExitCalls = localizer.ElevatorExitCalls;
        camera.position = atExit + ElevatorLobbyDirection * lobbyOffset;
        Call(runner, "Update");
        Call(runner, "Update");

        Assert.AreEqual(!snaps, elevator.AwaitingExit);
        Assert.AreEqual(snaps ? 1 : 0, diagnostics.Count(line => line.StartsWith("[IndoorAr] floor auto-snap kind=elevator ")));
        if (!snaps)
        {
            Assert.AreEqual(originalPosition, map.position);
            CollectionAssert.Contains(Labels(runner), "I'm on Floor 3");
            return;
        }
        Assert.AreEqual(IndoorArState.Pinned, session.State);
        Assert.AreSame(elevator.PathForFloor(3), plan.Route);
        Assert.That(Vector3.Distance(atExit, map.InverseTransformPoint(camera.position)), Is.LessThan(.01f));
        Assert.AreEqual(elevator.ExitMarker, localizer.LastHint?.Position);
        Assert.AreEqual(previousExitCalls + 1, localizer.ElevatorExitCalls);
        CollectionAssert.DoesNotContain(Labels(runner), "I'm on Floor 3");
    }

    [TestCase(0, false, false, TestName = "StairExitAutoSnapsOnceAtTheTargetLanding")]
    [TestCase(4, false, false, TestName = "StairExitDoesNotAutoSnapWithWrongPressureFloor")]
    [TestCase(5, true, false, TestName = "StairExitAutoSnapsWhilePressureSettlesOnTargetFloor")]
    [TestCase(4, true, false, TestName = "StairExitDoesNotAutoSnapWithUnsettledWrongStoreyEstimate")]
    [TestCase(4, false, true, TestName = "StairExitPillAndTapRequireLandingReach")]
    public void StairExitChecksPressureBeforeLandingDetectionReanchorsIt(int pressureFloor, bool settling, bool walkAway)
    {
        var diagnostics = new List<string>();
        var (runner, camera, _) = StartConnectorRoute(floor: 3, destinationFloor: 5, destinationRoom: "VEC523",
            startConnector: "VECstairsF3A", diagnostics: diagnostics.Add);
        var stairs = Plan(runner).StairsRoute;
        var localizer = _host.GetComponent<RunnerFakeLocalizer>();
        runner.NetworkReachable = () => true;
        localizer.DeferAnswer = true;

        camera.position = (stairs.Points[1] + stairs.Points[2]) * .5f + Vector3.up * 1.6f;
        Call(runner, "Update");
        Assert.AreSame(stairs.Points, Plan(runner).Route);
        Assert.AreEqual(0, localizer.ElevatorExitCalls);
        CollectionAssert.Contains(Labels(runner), "I'm on Floor 5");

        if (pressureFloor > 0)
        {
            var session = Field<IndoorArSession>(runner, "_session");
            double clock = 0;
            session.PressureClock = () => clock;
            session.OnSignFloor(3);
            for (; clock < 12; clock++) session.OnPressure(1000f, clock);
            session.OnSignFloor(3);
            var pressure = 1000f - .47f * (pressureFloor - 3);
            var until = settling ? 14 : 24;
            for (; clock < until; clock++) session.OnPressure(pressure, clock);
            Assert.IsTrue(session.Fusion.Barometer.HasAnchor);
            Assert.AreEqual(settling ? 0 : pressureFloor, session.Fusion.SettledBarometerFloor(clock));
        }
        var landing = stairs.Points[^1];
        camera.position = landing + Vector3.up * 1.6f + Vector3.right * .2f;
        var originalPosition = localizer.MapSpace.position;
        Call(runner, "Update");
        Call(runner, "Update");

        if (pressureFloor > 0 && pressureFloor != 5)
        {
            Assert.AreEqual(originalPosition, localizer.MapSpace.position);
            Assert.AreEqual(0, localizer.ElevatorExitCalls);
            Assert.AreSame(stairs.Exit, Plan(runner).Route, "landing detection still shows the existing route");
            CollectionAssert.Contains(Labels(runner), "I'm on Floor 5");
            if (walkAway)
            {
                var atLanding = camera.position;
                camera.position = stairs.Exit[^1] + Vector3.up * 1.6f;
                Assert.IsFalse(IndoorStairsLeg.WithinLandingReach(camera.position, landing));
                // The click may arrive before the next HUD update removes the pill.
                TapConnector(runner, "I'm on Floor 5");
                Assert.AreEqual(originalPosition, localizer.MapSpace.position, "a stale click cannot move the map");
                CollectionAssert.DoesNotContain(Labels(runner), "I'm on Floor 5");

                camera.position = atLanding;
                Call(runner, "Update");
                CollectionAssert.Contains(Labels(runner), "I'm on Floor 5");
            }
            TapConnector(runner, "I'm on Floor 5");
            Assert.AreEqual(1, localizer.ElevatorExitCalls);
            Assert.AreEqual(1, diagnostics.Count(line => line.StartsWith("[IndoorAr] floor tap kind=stairs ")));
            return;
        }

        Assert.That(Vector3.Distance(landing + Vector3.up * 1.6f, localizer.MapSpace.InverseTransformPoint(camera.position)),
            Is.LessThan(.01f));
        Assert.AreSame(stairs.Exit, Plan(runner).Route);
        Assert.AreEqual(landing, localizer.LastHint?.Position);
        Assert.AreEqual(1, localizer.ElevatorExitCalls);
        Assert.AreEqual(1, diagnostics.Count(line => line.StartsWith("[IndoorAr] floor auto-snap kind=stairs ")));
        CollectionAssert.DoesNotContain(Labels(runner), "I'm on Floor 5");
    }

    [Test]
    public void StairsFloorTapShowsTheExitRouteAndRefinesAtTheChosenLanding()
    {
        const string floorButton = "I'm on Floor 5";
        var diagnostics = new List<string>();
        var (runner, camera, grid) = StartConnectorRoute(floor: 3, destinationFloor: 5, destinationRoom: "VEC523",
            startConnector: "VECstairsF3A", diagnostics: diagnostics.Add);
        var plan = Plan(runner);
        var stairs = plan.StairsRoute;
        var landing = stairs.Points[^1];
        var localizer = _host.GetComponent<RunnerFakeLocalizer>();
        var map = localizer.MapSpace;
        runner.NetworkReachable = () => true;
        localizer.DeferAnswer = true;

        Assert.IsTrue(grid.TryApproach(DoorOf("VEC330"), out var hallway));
        camera.position = hallway + Vector3.up * 1.5f;
        Call(runner, "UpdateHud");
        Assert.AreSame(stairs.Approach, plan.Route);
        CollectionAssert.DoesNotContain(Labels(runner), floorButton, "the hallway approach is too early to confirm");
        camera.position = (stairs.Points[1] + stairs.Points[2]) * .5f + Vector3.up * 1.5f;
        Call(runner, "UpdateHud");
        Assert.AreSame(stairs.Points, plan.Route);
        CollectionAssert.Contains(Labels(runner), floorButton, "the button stays available on the stairs");
        var heading = camera.forward;

        TapConnector(runner, floorButton);

        Assert.That(Vector3.Distance(map.InverseTransformPoint(camera.position), landing + Vector3.up * 1.6f),
            Is.LessThan(.01f), "the camera stands at the selected landing");
        Assert.AreEqual(heading, map.InverseTransformDirection(camera.forward));
        Assert.AreSame(stairs.Exit, plan.Route, "the exit route is ready before the double-check answers");
        CollectionAssert.DoesNotContain(Labels(runner), floorButton);
        Assert.That(diagnostics, Has.Some.Matches<string>(line =>
            line.StartsWith("[IndoorAr] floor tap kind=stairs shiftM=") && line.Contains(" turnDeg=")));

        Assert.AreEqual(1, localizer.ElevatorExitCalls);
        var hint = localizer.LastHint;
        Assert.AreEqual(landing, hint?.Position);
        Assert.AreEqual(5, hint?.PositionRadiusM);
        Assert.AreEqual(plan.DestinationGrid.FloorY - .3f, hint?.MinY);
        Assert.AreEqual(plan.DestinationGrid.FloorY + 3.3f, hint?.MaxY);
        Assert.AreEqual(IndoorArDiagnostics.LocalizationHint.StairLanding, hint?.PositionKind);

        var tapPosition = map.position;
        var candidate = new GameObject("VPS candidate").transform;
        candidate.SetParent(_host.transform, false);
        candidate.SetPositionAndRotation(tapPosition + Vector3.right * .1f, map.rotation);
        localizer.CompleteCandidate(candidate, .6f);
        Assert.AreEqual(candidate.position, map.position);
        Assert.AreSame(stairs.Exit, plan.Route);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void StairsFloorTapKeepsTheSavedExitAcrossAFailedRefinement(bool wrongFloorCandidate)
    {
        var diagnostics = new List<string>();
        var (runner, camera, _) = StartConnectorRoute(floor: 3, destinationFloor: 4, destinationRoom: "VEC402",
            startConnector: "VECstairsF3A", diagnostics: diagnostics.Add);
        var plan = Plan(runner);
        var stairs = plan.StairsRoute;
        Assert.AreEqual("A", stairs.Stairwell);
        var session = Field<IndoorArSession>(runner, "_session");
        var heights = Field<(int Floor, float Y)[]>(runner, "_floorHeights");
        var localizer = _host.GetComponent<RunnerFakeLocalizer>();
        var map = localizer.MapSpace;
        double now = 0;
        runner.RouteClock = () => now;
        runner.NetworkReachable = () => true;
        localizer.DeferAnswer = true;
        typeof(IndoorArRunner).GetField("_pinnedFor", BindingFlags.Instance | BindingFlags.NonPublic)
            .SetValue(runner, LiveDoorHud.LocationFoundHoldS);
        IndoorHudView view = null;
        Field<IndoorHud>(runner, "_hud").Shown += (shown, _) => view = shown;

        camera.position = (stairs.Points[1] + stairs.Points[2]) * .5f + Vector3.up * IndoorRouteProgress.EyeHeightM;
        Call(runner, "UpdateHud");
        Assert.AreSame(stairs.Points, view.RoutePoints);
        TapConnector(runner, "I'm on Floor 4");
        Assert.AreEqual(1, localizer.ElevatorExitCalls);
        var hint = localizer.LastHint;
        Assert.AreEqual(stairs.Points[^1], hint?.Position);
        Assert.AreEqual(IndoorArDiagnostics.LocalizationHint.StairLanding, hint?.PositionKind);

        void AssertSavedExit()
        {
            Assert.IsNull(plan.Route, "the live pose cannot show the exit");
            Assert.AreSame(stairs.Exit, view.RoutePoints);
            Assert.IsFalse(view.RouteBlocked);
            Assert.IsFalse(view.ShowArrow);
            Assert.IsFalse(view.OffRoute);
            Assert.That(view.DistanceM, Is.NaN);
            AssertPath(runner, true);
        }

        var exit = stairs.Exit[0];
        var floorY = plan.DestinationGrid.FloorY;
        void LookAtExitFrom(Vector3 position)
        {
            camera.position = map.TransformPoint(position);
            camera.LookAt(map.TransformPoint(Vector3.Lerp(stairs.Exit[1], stairs.Exit[2], .5f)));
        }

        if (wrongFloorCandidate)
        {
            var candidateCamera = new Vector3(exit.x, heights.Single(f => f.Floor == 5).Y + 1.54f, exit.z);
            LookAtExitFrom(candidateCamera - Vector3.up * 3.63f);
            var tapPosition = map.position;
            var tapRotation = map.rotation;
            var candidate = new GameObject("Off-floor VPS candidate").transform;
            candidate.SetParent(_host.transform, false);
            var rotation = Quaternion.AngleAxis(7.1f, Vector3.up) * tapRotation;
            candidate.SetPositionAndRotation(camera.position - rotation * candidateCamera, rotation);
            localizer.CompleteCandidate(candidate, .75f);

            Assert.AreEqual(tapPosition, map.position);
            Assert.AreEqual(tapRotation, map.rotation);
            CollectionAssert.Contains(diagnostics, "[IndoorAr] stairs landing refinement ignored target=4 pose=5");
        }
        else
        {
            var blocked = new Vector3(29.3125f, floorY + IndoorRouteProgress.EyeHeightM, 19.375f);
            Assert.IsFalse(plan.DestinationGrid.TryApproach(blocked, out _));
            LookAtExitFrom(blocked);
            Call(runner, "UpdateHud");
            AssertSavedExit();

            LookAtExitFrom(new Vector3(exit.x, floorY + 2.35f, exit.z));
            Assert.AreEqual(0, session.PoseFloor(map.InverseTransformPoint(camera.position).y, heights));
            Call(runner, "UpdateHud");
            AssertSavedExit();
            localizer.CompleteWithoutPose(localizer.LastAttemptId);
        }

        now = 2.99;
        Call(runner, "Update");
        Assert.AreEqual(1, localizer.ElevatorExitCalls);
        AssertSavedExit();
        now = 3;
        Call(runner, "Update");
        Assert.AreEqual(2, localizer.ElevatorExitCalls);
        Assert.AreEqual(hint, localizer.LastHint);
        AssertSavedExit();

        camera.position = map.TransformPoint(exit + Vector3.up * IndoorRouteProgress.EyeHeightM);
        Call(runner, "UpdateHud");
        Assert.AreSame(stairs.Exit, plan.Route);
        Assert.IsTrue(view.FollowingRoute);
        Assert.IsTrue(double.IsFinite(view.DistanceM), "live camera-relative progress resumes");
    }

    [TestCase(true)]
    [TestCase(false)]
    public void ElevatorCardShowsImOnTheDestinationFloorFromLegStart(bool up)
    {
        var (runner, _, _, to) = ElevatorLegStart(up);
        Call(runner, "UpdateHud");
        Assert.IsTrue(Plan(runner).ElevatorLeg.AwaitingExit);
        CollectionAssert.Contains(Labels(runner), $"I'm on Floor {to}");
    }

    [TestCase(true)]
    [TestCase(false)]
    public void ImOnFloorTapHintsTheTargetLobbyPinAndFloorBand(bool up)
    {
        var (runner, _, localizer, to) = ElevatorLegStart(up);
        var exitMarker = Plan(runner).ElevatorLeg.ExitMarker;
        var floorY = Plan(runner).DestinationGrid.FloorY;
        localizer.DeferAnswer = true;
        Call(runner, "UpdateHud");

        TapConnector(runner, $"I'm on Floor {to}");

        Assert.AreEqual(1, localizer.ElevatorExitCalls);
        var hint = localizer.LastHint;
        Assert.IsTrue(hint.HasValue, "the background request sends an exit hint");
        Assert.AreEqual(exitMarker, hint.Value.Position);
        Assert.AreEqual(5, hint.Value.PositionRadiusM);
        Assert.AreEqual(floorY - .3f, hint.Value.MinY);
        Assert.AreEqual(floorY + 3.3f, hint.Value.MaxY);
        Assert.AreEqual(IndoorArDiagnostics.LocalizationHint.ElevatorExit, hint.Value.PositionKind);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void ImOnFloorTapShowsTheExitRouteAtTheLobbyPinWhileLocalizingInBackground(bool up)
    {
        var (runner, session, localizer, to) = ElevatorLegStart(up);
        localizer.DeferAnswer = true; // no pose ever arrives
        Call(runner, "UpdateHud");

        TapConnector(runner, $"I'm on Floor {to}");
        Call(runner, "Update");

        var elevator = Plan(runner).ElevatorLeg;
        Assert.IsFalse(elevator.AwaitingExit, "the tap confirms the exit");
        Assert.AreEqual(IndoorArState.Pinned, session.State);
        Assert.AreEqual(1, localizer.ElevatorExitCalls, "the tap starts one exit localization");
        for (var i = 0; i < 3; i++) Call(runner, "Update");
        Assert.AreEqual(1, localizer.ElevatorExitCalls, "updates do not request another fix");
        Assert.AreEqual(to, session.Fusion.Floor(session.PressureClock()), "the tap is a fresh floor fix");
        Assert.IsTrue(session.Fusion.UserFloor, "source user");
        var cameraInMap = (Vector3)Call(runner, "CameraInMap");
        var floors = Field<(int Floor, float Y)[]>(runner, "_floorHeights");
        Assert.AreEqual(to, session.PoseFloor(cameraInMap.y, floors));
        Assert.Less(Vector2.Distance(new Vector2(cameraInMap.x, cameraInMap.z),
            new Vector2(elevator.ExitMarker.x, elevator.ExitMarker.z)), .01f, "placed at the lobby pin");
        Assert.AreSame(elevator.PathForFloor(to), Plan(runner).Route, "the exit route computed at plan time");
        var labels = Labels(runner);
        CollectionAssert.DoesNotContain(labels, $"I'm on Floor {to}");
        CollectionAssert.DoesNotContain(labels, "Take the elevator");
        CollectionAssert.DoesNotContain(labels, $"Go {(up ? "up" : "down")} to Floor {to}");
    }

    [Test]
    public void TrackingLossDuringFloorTapRefinementStartsNormalRelocalization()
    {
        var (runner, session, localizer, _) = RideToVec330(1);
        double now = 0;
        runner.RouteClock = () => now;
        runner.NetworkReachable = () => true;
        localizer.DeferAnswer = true;
        TapConnector(runner, "I'm on Floor 3");
        Assert.AreEqual(1, localizer.ElevatorExitCalls);
        var attempts = localizer.AttemptCount;
        var dropped = localizer.DropFallbackCalls;

        SetArState.Invoke(null, new object[] { UnityEngine.XR.ARFoundation.ARSessionState.SessionInitializing });
        Call(runner, "Update");
        Assert.AreEqual(IndoorArState.Localizing, session.State);
        Assert.AreEqual(dropped + 1, localizer.DropFallbackCalls, "the pending refinement is cancelled");
        Assert.AreEqual(attempts, localizer.AttemptCount, "a request waits for tracking");

        SetArState.Invoke(null, new object[] { UnityEngine.XR.ARFoundation.ARSessionState.SessionTracking });
        now = 3;
        Call(runner, "Update");
        Assert.AreEqual(attempts + 1, localizer.AttemptCount);
        Assert.AreNotEqual(IndoorArDiagnostics.LocalizationHint.ElevatorExit, localizer.LastHint?.PositionKind);
        localizer.CompleteCandidate(localizer.MapSpace, .8f);
        now = 30;
        Call(runner, "Update");
        Assert.AreEqual(IndoorArState.Pinned, session.State);
        Assert.AreEqual(1, localizer.ElevatorExitCalls, "recovery does not resume the tap retry");
    }

    [Test]
    public void NonExitFailureWhileRefiningRetiresOnlyTheNonExitAttempt()
    {
        var (runner, session, localizer, _) = RideToVec330(1);
        localizer.DeferAnswer = true;
        localizer.Localize();
        var normalAttempt = localizer.LastAttemptId;
        TapConnector(runner, "I'm on Floor 3");
        var exitAttempt = localizer.LastAttemptId;
        var attempts = Field<HashSet<int>>(runner, "_sessionAttempts");

        localizer.CompleteWithoutPose(normalAttempt);

        CollectionAssert.DoesNotContain(attempts, normalAttempt);
        CollectionAssert.Contains(attempts, exitAttempt);
        Assert.AreEqual(IndoorArState.Pinned, session.State);
    }

    [Test]
    public void SwitchingToTheElevatorCancelsStairLandingRefinement()
    {
        var (runner, camera, _) = StartConnectorRoute(floor: 3, destinationFloor: 5, destinationRoom: "VEC523",
            startConnector: "VECstairsF3A");
        var stairs = Plan(runner).StairsRoute;
        var localizer = _host.GetComponent<RunnerFakeLocalizer>();
        double now = 0;
        runner.RouteClock = () => now;
        runner.NetworkReachable = () => true;
        localizer.DeferAnswer = true;
        camera.position = (stairs.Points[1] + stairs.Points[2]) * .5f + Vector3.up * 1.6f;
        Call(runner, "UpdateHud");
        TapConnector(runner, "I'm on Floor 5");
        Assert.AreEqual(1, localizer.ElevatorExitCalls);
        var dropped = localizer.DropFallbackCalls;

        var stairwell = new IndoorStairsLeg(Resources.Load<TextAsset>("IndoorStairs").text);
        Assert.IsTrue(stairwell.TryGetPoints(stairs.Stairwell, 3, 4, out var flight));
        camera.position = localizer.MapSpace.TransformPoint(flight[^1] + Vector3.up * 1.6f);
        Call(runner, "UpdateHud");
        TapConnector(runner, "Use elevator");

        Assert.AreEqual(4, Plan(runner).ElevatorLeg?.From);
        Assert.AreEqual(dropped + 1, localizer.DropFallbackCalls);
        var candidate = new GameObject("Cancelled stairs candidate").transform;
        candidate.SetParent(_host.transform, false);
        var map = localizer.MapSpace;
        var tapPosition = map.position;
        candidate.SetPositionAndRotation(tapPosition + Vector3.right * .5f, map.rotation);
        localizer.CompleteCandidate(candidate, .8f);
        now = 30;
        Call(runner, "Update");
        Assert.AreEqual(tapPosition, map.position);
        Assert.AreEqual(1, localizer.ElevatorExitCalls, "the old landing request is not retried");
    }

    [Test]
    public void OneOffFloorPlateAfterImOnFloorTapKeepsTheExitRoute()
    {
        var (runner, session, localizer, _) = RideToVec330(1);
        localizer.DeferAnswer = true;
        Call(runner, "UpdateHud");
        TapConnector(runner, "I'm on Floor 3");
        var route = Plan(runner).Route;
        Assert.IsNotNull(route);
        var attempts = localizer.AttemptCount;

        ReadTwice(runner, "VEC201");
        Call(runner, "Update");

        Assert.AreEqual(3, session.EvidenceFloor);
        Assert.AreEqual(IndoorArState.Pinned, session.State);
        Assert.AreSame(route, Plan(runner).Route);
        Assert.AreEqual(attempts, localizer.AttemptCount);
    }

    [TestCase(3, TestName = "ImOnFloorTapRefinesTheAnchorWithATargetFloorPose")]
    [TestCase(2, TestName = "ImOnFloorTapIgnoresAWrongFloorPoseAndKeepsTheRoute")]
    public void ImOnFloorTapOnlyAppliesATargetFloorCandidate(int candidateFloor)
    {
        var (runner, session, localizer, camera) = RideToVec330(1);
        var diagnostics = new List<string>();
        runner.DiagnosticSink = diagnostics.Add;
        localizer.DeferAnswer = true;
        Call(runner, "UpdateHud");
        TapConnector(runner, "I'm on Floor 3");
        var plan = Plan(runner);
        var route = plan.Route;
        Assert.IsNotNull(route);
        var map = localizer.MapSpace;
        var lobbyAnchor = map.position;
        var grids = IndoorWalkGrid.LoadFloors(Resources.Load<TextAsset>("IndoorWalkGrid").text);
        var candidate = new GameObject("VPS candidate").transform;
        candidate.SetParent(_host.transform, false);
        candidate.SetPositionAndRotation(lobbyAnchor + Vector3.right * .5f
            + Vector3.up * (grids[3].FloorY - grids[candidateFloor].FloorY), localizer.MapSpace.rotation);
        localizer.CompleteCandidate(candidate, .8f);
        if (candidateFloor == 2)
            CollectionAssert.Contains(diagnostics, "[IndoorAr] elevator exit refinement ignored target=3 pose=2");
        else
            CollectionAssert.Contains(diagnostics, "[IndoorAr] refine accepted confidence=0.80 shiftM=0.50 turnDeg=0.0 attempt=1 reason=gate");
        var cameraInMap = map.InverseTransformPoint(camera.position);
        Assert.IsTrue(plan.DestinationGrid.TryNextWaypoint(route, cameraInMap, LiveDoorHud.RouteLookAheadM, out var target));
        camera.LookAt(map.TransformPoint(target));
        Call(runner, "Update");

        Assert.AreEqual(candidateFloor == 3 ? candidate.position : lobbyAnchor, map.position);
        Assert.AreEqual(IndoorArState.Pinned, session.State);
        Assert.AreSame(route, Plan(runner).Route, "the exit uses the saved route after the reply");
        var ribbon = Field<IndoorRoutePath>(runner, "_path").Root.GetComponent<MeshRenderer>();
        Assert.IsTrue(ribbon.enabled && ribbon.gameObject.activeInHierarchy, "the exit route is still drawn");
        Assert.AreEqual(1, localizer.ElevatorExitCalls);
    }

    [Test]
    public void FloorTapLogsHowFarItMovedAndTurnedTheMap()
    {
        var (runner, _, localizer, _) = RideToVec330(1);
        var diagnostics = new List<string>();
        runner.DiagnosticSink = diagnostics.Add;
        localizer.DeferAnswer = true;
        Call(runner, "UpdateHud");
        var map = localizer.MapSpace;
        var before = map.position;
        var beforeRotation = map.rotation;

        TapConnector(runner, "I'm on Floor 3");

        var line = diagnostics.Find(l => l.StartsWith("[IndoorAr] floor tap "));
        Assert.IsNotNull(line, "the tap logs its map shift");
        Assert.AreEqual(IndoorArDiagnostics.FloorTapLine("elevator",
            Vector3.Distance(before, map.position), Quaternion.Angle(beforeRotation, map.rotation)), line);
        StringAssert.StartsWith("[IndoorAr] floor tap kind=elevator shiftM=", line);
    }

    [Test]
    public void ImOnFloorTapKeepsTheRouteOfflineAndStartsOneFixOnReconnect()
    {
        var (runner, session, localizer, camera) = RideToVec330(1);
        var online = false;
        runner.NetworkReachable = () => online;
        localizer.DeferAnswer = true;
        Call(runner, "UpdateHud");
        TapConnector(runner, "I'm on Floor 3");

        var plan = Plan(runner);
        var route = plan.Route;
        Assert.IsNotNull(route);
        var map = localizer.MapSpace;
        var cameraInMap = map.InverseTransformPoint(camera.position);
        Assert.IsTrue(plan.DestinationGrid.TryNextWaypoint(route, cameraInMap, LiveDoorHud.RouteLookAheadM, out var target));
        camera.LookAt(map.TransformPoint(target));
        session.Tick(2f * IndoorArSession.LocalizeTimeoutS);
        Call(runner, "Update");
        AssertPath(runner, true);
        Assert.AreEqual(0, localizer.ElevatorExitCalls, "no request while offline");

        online = true;
        Call(runner, "Update");
        Assert.AreEqual(1, localizer.ElevatorExitCalls, "reconnection starts the deferred fix");
        for (var i = 0; i < 3; i++) Call(runner, "Update");
        Assert.AreEqual(1, localizer.ElevatorExitCalls);
        Assert.AreEqual(IndoorArState.Pinned, session.State);
        Assert.AreSame(route, Plan(runner).Route);
        AssertPath(runner, true);
    }

    [Test]
    public void ImOnFloorTapBeatsADisagreeingBarometerAndLogsTheMismatch()
    {
        var (runner, session, _, _) = ElevatorLegStart(up: true);
        double clock = 0;
        session.PressureClock = () => clock;
        void SettleAt(float pressure)
        {
            var until = clock + 12;
            for (; clock < until; clock++)
            {
                session.OnPressure(pressure, clock);
                Call(runner, "Update");
            }
        }
        SettleAt(1000f);
        SettleAt(999.53f);
        Assert.AreEqual(2, session.Fusion.SettledBarometerFloor(clock), "the barometer reads floor 2");

        LogAssert.Expect(LogType.Log, "[IndoorAr] elevator exit tap floor=3 barometer=2");
        TapConnector(runner, "I'm on Floor 3");
        Call(runner, "Update");

        Assert.IsFalse(Plan(runner).ElevatorLeg.AwaitingExit);
        Assert.AreEqual(3, session.Fusion.Floor(clock));
        Assert.IsNotNull(Plan(runner).Route);
        CollectionAssert.DoesNotContain(Labels(runner), IndoorHudText.WrongElevatorFloorLine(2, 3));
    }

    [Test]
    public void ImOnFloorTapDuringAPendingExitFixPinsWithoutWaitingForAPose()
    {
        var exit = AtElevatorExit(signsCanPose: false, online: true);
        CollectionAssert.Contains(Labels(exit.Runner), "I'm on Floor 5");
        Assert.AreEqual(15, exit.Inner.LastHint?.PositionRadiusM, "the automatic request uses the sign hint");
        var dropped = exit.Inner.DropFallbackCalls;

        TapConnector(exit.Runner, "I'm on Floor 5");

        AssertExitPathDrawn(exit);
        Assert.AreEqual(dropped + 1, exit.Inner.DropFallbackCalls, "the tap supersedes the automatic request");
        Assert.AreEqual(2, exit.Inner.ElevatorExitCalls, "the tap starts a new request with the lobby hint");
        Assert.AreEqual(Plan(exit.Runner).ElevatorLeg.ExitMarker, exit.Inner.LastHint?.Position);
        Assert.AreEqual(5, exit.Inner.LastHint?.PositionRadiusM);
    }

    static void BeginElevatorPressureTravel(IndoorArRunner runner, IndoorArSession session)
    {
        double clock = 0;
        session.PressureClock = () => clock;
        for (; clock <= 10; clock++)
        {
            session.OnPressure(1000f, clock);
            Call(runner, "Update");
        }
        session.OnPressure(999.7f, clock);
        Assert.AreEqual(IndoorFloorTrend.Up, session.FloorTrend);
        Call(runner, "Update");
    }

    static void BlipArTracking(IndoorArRunner runner)
    {
        SetArState.Invoke(null, new object[] { UnityEngine.XR.ARFoundation.ARSessionState.SessionInitializing });
        Call(runner, "Update");
        SetArState.Invoke(null, new object[] { UnityEngine.XR.ARFoundation.ARSessionState.SessionTracking });
        Call(runner, "Update");
    }

    [TestCase(false, true, TestName = "ImOnFloorTapAfterTrackingLossShowsFindingYourWayUntilAFloor3Pose")]
    [TestCase(false, false, TestName = "ImOnFloorTapWithTrackingHeldShowsTheRouteAtOnce")]
    [TestCase(true, false, TestName = "ImOnFloorTapAfterAnApproachTrackingBlipShowsTheRouteAtOnce")]
    public void ImOnFloorTapShowsFindingYourWayOnlyAfterInRideTrackingLoss(bool lostOnApproach, bool lostDuringRide)
    {
        var (runner, session, localizer, camera) = RideToVec330(1);
        localizer.DeferAnswer = true;
        if (lostOnApproach) BlipArTracking(runner);
        BeginElevatorPressureTravel(runner, session);
        if (lostDuringRide) BlipArTracking(runner);
        Call(runner, "UpdateHud");
        TapConnector(runner, "I'm on Floor 3");
        var plan = Plan(runner);
        var route = plan.Route;
        Assert.IsNotNull(route);
        var map = localizer.MapSpace;
        void LookAlongRoute()
        {
            var cameraInMap = map.InverseTransformPoint(camera.position);
            Assert.IsTrue(plan.DestinationGrid.TryNextWaypoint(route, cameraInMap, LiveDoorHud.RouteLookAheadM, out var target));
            camera.LookAt(map.TransformPoint(target));
        }
        LookAlongRoute();
        Call(runner, "Update");

        Assert.AreEqual(IndoorArState.Pinned, session.State);
        Assert.AreEqual(1, localizer.ElevatorExitCalls, "one background exit localization");
        Assert.AreEqual(lostDuringRide, Labels(runner).Contains("Step out of the elevator"), "finding-your-way card");
        Assert.AreEqual(lostDuringRide, Labels(runner).Contains("Finding your way…"));
        AssertPath(runner, !lostDuringRide);
        if (!lostDuringRide) return;

        var candidate = new GameObject("VPS candidate").transform;
        candidate.SetParent(_host.transform, false);
        candidate.SetPositionAndRotation(map.position + Vector3.right * .2f, map.rotation);
        localizer.CompleteCandidate(candidate, .8f);
        LookAlongRoute();
        Call(runner, "Update");

        Assert.AreEqual(candidate.position, map.position, "the floor-3 pose is applied");
        CollectionAssert.DoesNotContain(Labels(runner), "Step out of the elevator");
        AssertPath(runner, true);
        Assert.AreEqual(1, localizer.ElevatorExitCalls, "no second tap or request");
    }

    sealed class ElevatorExit
    {
        public IndoorArRunner Runner;
        public IndoorArSession Session;
        public RunnerFakeLocalizer Inner;
        public SignFirstLocalizer Signs;
        public IndoorSignCalibration Calibration = new IndoorSignCalibration
            { signs = new[] { IndoorSignPoseTests.Sign(device: SystemInfo.deviceModel) } };
        public Vector3 Landing;
        public bool Online = true;
        public double PressureTime;
        public Camera Camera;
    }

    // A step-free route from floor 3 to VEC523 has reached the floor-5 elevator exit.
    // The camera and map origin move independently, as they do in the shipped scene.
    ElevatorExit AtElevatorExit(bool signsCanPose, bool online, bool multiSet = false)
    {
        var request = JsonUtility.FromJson<IndoorArRequest>(_request);
        var door = DoorOf("VEC523");
        request.floor = "5";
        request.room = "523";
        request.doorKey = "VEC523";
        request.stepFree = true;
        request.position = new IndoorArVector3 { x = door.x, y = door.y, z = door.z };
        IndoorArBridge.EditorRequestJson = JsonUtility.ToJson(request);
        var exit = new ElevatorExit { Online = online };
        var ocr = _host.AddComponent<IndoorRoomMlKitOcr>();
        ocr.Configure(null, new TextAsset(VecDirectory));
        exit.Runner = Runner(signsCanPose && !multiSet ? IndoorLocalizationMode.SignFirst : IndoorLocalizationMode.MultiSet);
        exit.Inner = _host.GetComponent<RunnerFakeLocalizer>();
        exit.Inner.MapSpace = new GameObject("Map origin").transform;
        exit.Inner.MapSpace.SetParent(_host.transform, false);
        // Synthetic pressure samples advance their own clock without waiting for the pending VPS pose.
        exit.Runner.FrameDeltaS = () => SimulatedFrameS;
        exit.Runner.NetworkReachable = () => exit.Online;
        exit.Runner.SetSignCalibration(signsCanPose ? exit.Calibration : new IndoorSignCalibration());
        var grids = IndoorWalkGrid.LoadFloors(Resources.Load<TextAsset>("IndoorWalkGrid").text);
        var origin = IndoorRoomIdentityMatcher.FloorConnectors(VecDirectory, 3).Single(c => c.Id == "VECstairsF3B").PositionInMap;
        Assert.IsTrue(grids[3].TryApproach(origin, out var startCell));
        exit.Camera = new GameObject("AR Camera", typeof(Camera)).GetComponent<Camera>();
        exit.Camera.transform.SetParent(_host.transform, false);
        exit.Camera.transform.localPosition = startCell + Vector3.up * 1.5f;
        exit.Runner.Configure(exit.Inner, _pinPrefab, exit.Camera);
        ((IEnumerator)Call(exit.Runner, "Start")).MoveNext();
        exit.Session = Field<IndoorArSession>(exit.Runner, "_session");
        exit.Session.PressureClock = () => exit.PressureTime;
        exit.Session.OnArSupport(true);
        Field<IIndoorArLocalizer>(exit.Runner, "_localizer").Authenticate();
        exit.Signs = Field<SignFirstLocalizer>(exit.Runner, "_signFirst");
        exit.Signs?.Tick(SignFirstLocalizer.HoldS);
        Assert.AreEqual(IndoorArState.Pinned, exit.Session.State);
        Call(exit.Runner, "UpdateHud");
        var elevator = Plan(exit.Runner).ElevatorLeg;
        Assert.IsNotNull(elevator);
        Assert.AreEqual(5, elevator.To);
        Assert.IsTrue(grids[5].TryApproach(elevator.ExitMarker, out exit.Landing));
        // Keep the pose beyond the snap radius while testing sign and VPS recovery.
        exit.Camera.transform.localPosition = exit.Landing + ElevatorLobbyDirection * 1.5f + Vector3.up * 1.5f;
        Call(exit.Runner, "UpdateHud");
        CollectionAssert.Contains(Labels(exit.Runner), "Take the elevator");
        AssertPath(exit.Runner, false);
        exit.Inner.DeferAnswer = true;
        exit.Session.OnSignFloor(5, door);
        Call(exit.Runner, "Update");
        Assert.AreEqual(IndoorArState.Localizing, exit.Session.State, "the exit fix is pending");
        Assert.IsNull(Plan(exit.Runner).Route);
        AssertPath(exit.Runner, false);
        return exit;
    }

    // A calibrated sign on the given floor beside the landing, seen by a camera at eye height.
    static IndoorSignObservation SignAt(ElevatorExit exit, int floor)
    {
        var floorY = IndoorWalkGrid.ForFloor(Resources.Load<TextAsset>("IndoorWalkGrid").text, floor).FloorY;
        var sign = IndoorSignPoseTests.Sign(device: SystemInfo.deviceModel);
        sign.centerInMap = new Vector3(exit.Landing.x + 1.2f, floorY + 1.5f, exit.Landing.z - .2f);
        exit.Calibration.signs = new[] { sign };
        var observation = IndoorSignPoseTests.Observe(sign, sign.centerInMap + new Vector3(-1.2f, 0f, .2f),
            Quaternion.Euler(0f, 100f, 0f), SystemInfo.deviceModel);
        observation.CameraWorldPosition = exit.Camera.transform.position;
        observation.CameraWorldRotation = exit.Camera.transform.rotation;
        return observation;
    }

    static void AssertExitPathDrawn(ElevatorExit exit)
    {
        Assert.AreEqual(IndoorArState.Pinned, exit.Session.State);
        Call(exit.Runner, "Update");
        var plan = Plan(exit.Runner);
        var route = plan.Route;
        Assert.IsNotNull(route, "the saved exit path draws");
        Assert.AreEqual(exit.Landing, route[0]);
        var map = exit.Inner.MapSpace;
        var cameraInMap = map.InverseTransformPoint(exit.Camera.transform.position);
        Assert.IsTrue(plan.DestinationGrid.TryNextWaypoint(route, cameraInMap, LiveDoorHud.RouteLookAheadM, out var target));
        exit.Camera.transform.LookAt(map.TransformPoint(target));
        Call(exit.Runner, "Update");
        AssertPath(exit.Runner, true);
        CollectionAssert.DoesNotContain(Labels(exit.Runner), LiveDoorHud.PointAtSignDetail);
    }

    [Test]
    public void UncalibratedArrivalSignStillRecoversADriftedPose()
    {
        var exit = AtElevatorExit(signsCanPose: false, online: true);
        TapConnector(exit.Runner, "I'm on Floor 5");
        AssertExitPathDrawn(exit);
        exit.Camera.transform.position += Vector3.right * 25f;
        var attempts = exit.Inner.AttemptCount;

        ReadTwice(exit.Runner, "VEC519");

        Assert.AreEqual(IndoorArState.Localizing, exit.Session.State);
        Assert.AreEqual(attempts + 1, exit.Inner.AttemptCount);
    }

    [TestCase(.8f, 0f, true)]
    [TestCase(.3f, 0f, false)]
    [TestCase(.499f, 0f, false)]
    [TestCase(4f, 0f, false)]
    [TestCase(.8f, 10.5f, false)]
    public void FirstRoomSignAfterElevatorExitCorrectsTheMapWithinTheWalkWindow(
        float shift, float walked, bool redraw)
    {
        var exit = AtElevatorExit(signsCanPose: true, online: true, multiSet: true);
        TapConnector(exit.Runner, "I'm on Floor 5");
        var plan = Plan(exit.Runner);
        var route = plan.Route;
        Assert.IsNotNull(route);
        var map = exit.Inner.MapSpace;
        var start = exit.Camera.transform.position;
        var direction = (route[1] - route[0]).normalized;
        if (walked > 0f)
        {
            for (var distance = 0f; distance < walked; distance += .5f)
            {
                exit.Camera.transform.position += direction * (distance % 1f == 0f ? .5f : -.5f);
                Call(exit.Runner, "Update");
            }
            exit.Camera.transform.position = start;
            Call(exit.Runner, "Update");
            Assert.AreSame(route, plan.Route, "guidance continues without a sign");
        }

        var mapBefore = map.position;
        ReadPose(shift);
        Assert.That(Vector3.Distance(mapBefore, map.position), Is.EqualTo(redraw ? shift : 0f).Within(.01f));
        Assert.AreEqual(redraw, !ReferenceEquals(route, plan.Route), "route redraw threshold");
        Assert.IsNotNull(plan.Route);
        Assert.AreEqual(IndoorArState.Pinned, exit.Session.State);

        var mapAfter = map.position;
        ReadPose(.8f);
        var retryShift = shift > 3f && walked < 10f ? .8f : 0f;
        Assert.That(Vector3.Distance(mapAfter, map.position), Is.EqualTo(retryShift).Within(.01f),
            "an oversized shift leaves the floor eligible for a correction");

        void ReadPose(float offset)
        {
            const string room = "VEC519";
            var match = IndoorRoomIdentityMatcher.MatchSign(room, VecDirectory);
            Assert.AreEqual(IndoorRoomMatchStatus.Matched, match.Status);
            var solved = map.InverseTransformPoint(exit.Camera.transform.position) + direction * offset;
            var sign = IndoorSignPoseTests.Sign(device: SystemInfo.deviceModel);
            sign.doorKey = room;
            sign.centerInMap = solved + new Vector3(1.2f, 0f, -.2f);
            exit.Calibration.signs = new[] { sign };
            var heading = Quaternion.Euler(0f, 100f, 0f);
            var observation = IndoorSignPoseTests.Observe(sign, solved, heading, SystemInfo.deviceModel);
            observation.RoomId = room;
            observation.CameraWorldPosition = exit.Camera.transform.position;
            observation.CameraWorldRotation = map.rotation * heading;
            var started = Time.realtimeSinceStartup;
            Call(exit.Runner, "OnSignRead", room, match, started, observation);
            Call(exit.Runner, "OnSignRead", room, match, started, observation);
            Call(exit.Runner, "Update");
        }
    }

    [TestCase(false)]
    [TestCase(true)]
    public void PendingElevatorExitAcceptsTheTargetPoseWhilePressureIsUnsettled(bool fromSign)
    {
        var exit = AtElevatorExit(signsCanPose: fromSign, online: true);
        exit.PressureTime = IndoorFloorBarometer.MaxAnchorAgeS + 1;
        Assert.AreEqual(0, exit.Session.HintFloor(out _), "the arrival sign expired and there is no settled pressure");

        if (fromSign)
            Assert.AreEqual(IndoorSignPoseStatus.Ok, exit.Signs.ObservePose(SignAt(exit, 5)));
        else
        {
            Assert.IsTrue(exit.Inner.CandidatePoseValidator(exit.Inner.MapSpace));
            exit.Inner.CompleteLocalized(.73f);
        }
        AssertExitPathDrawn(exit);
    }

    [Test]
    public void TargetPoseConfirmsAnExitWhoseQueuedVpsRequestDispatchedWithoutAHint()
    {
        var exit = AtElevatorExit(signsCanPose: false, online: true);
        exit.PressureTime = IndoorFloorBarometer.MaxAnchorAgeS + 1;
        Assert.IsNull(exit.Inner.HintProvider(), "VPS dispatched after the arrival sign expired");

        exit.Session.OnSignFloor(5);
        Assert.IsTrue(exit.Inner.CandidatePoseValidator(exit.Inner.MapSpace));
        exit.Inner.CompleteLocalized(.73f);
        AssertExitPathDrawn(exit);
    }

    [Test]
    public void MultiSetStillRecoversFromACorroboratedFloorConflictAfterASignFixedTheExit()
    {
        var exit = AtElevatorExit(signsCanPose: true, online: true, multiSet: true);
        Assert.AreEqual(IndoorSignPoseStatus.Ok, exit.Signs.ObservePose(SignAt(exit, 5)));
        AssertExitPathDrawn(exit);

        const string room = "VEC499";
        var match = IndoorRoomIdentityMatcher.MatchSign(room, VecDirectory);
        var started = Field<float>(exit.Runner, "_sessionStarted");
        Call(exit.Runner, "OnSignRead", room, match, started, null);
        Call(exit.Runner, "OnSignRead", room, match, started, null);
        Assert.AreEqual(5, exit.Session.EvidenceFloor);
        Assert.AreEqual(IndoorArState.Pinned, exit.Session.State);

        ReadTwice(exit.Runner, "VEC425");
        Assert.AreEqual(4, exit.Session.EvidenceFloor);
        Assert.AreEqual(IndoorArState.Localizing, exit.Session.State);
        Assert.AreEqual(3, exit.Inner.AttemptCount, "corroborated floor conflict requests a new VPS pose");
    }

    [Test]
    public void ReconnectingWithoutTrackingKeepsTheOfflineSignWindowOpen()
    {
        var exit = AtElevatorExit(signsCanPose: true, online: false);
        SetArState.Invoke(null, new object[] { UnityEngine.XR.ARFoundation.ARSessionState.SessionInitializing });
        exit.Online = true;
        for (var i = 0; i < 3; i++)
        {
            Call(exit.Runner, "Update");
            exit.Session.Tick(IndoorArSession.LocalizeTimeoutS);
        }
        Assert.AreEqual(1, exit.Inner.AttemptCount);
        Assert.IsFalse(exit.Session.LocalizationFailed);
        LogAssert.Expect(LogType.Log, new Regex(@"localization request attempt=2 kind=Sign .*outcome=Ok"));
        Assert.AreEqual(IndoorSignPoseStatus.Ok, exit.Signs.ObservePose(SignAt(exit, 5)));
        Assert.AreEqual(IndoorArState.Pinned, exit.Session.State);
    }

    [Test]
    public void SlowPressureDriftWithoutTravelDoesNotShowAWrongFloorPrompt()
    {
        var exit = AtElevatorExit(signsCanPose: false, online: true);
        double clock = 0;
        exit.Session.PressureClock = () => clock;
        for (; clock <= 10; clock++) exit.Session.OnPressure(1000f, clock);
        exit.Session.OnSignFloor(5);
        for (; clock <= 140; clock++)
        {
            exit.Session.OnPressure(1000f + Math.Min(.47f, (float)(clock - 11) * .004f), clock);
            Assert.AreEqual(IndoorFloorTrend.None, exit.Session.FloorTrend);
            Call(exit.Runner, "Update");
        }
        Assert.AreEqual(4, exit.Session.Fusion.SettledBarometerFloor(clock), "drift mimics a storey of settled pressure");
        CollectionAssert.DoesNotContain(Labels(exit.Runner), "This is the 4th floor. Take the elevator to the 5th floor.");
        Assert.AreEqual(2, exit.Inner.AttemptCount);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void OnlineElevatorExitAcceptsWhicheverPoseComesFirst(bool signFirst)
    {
        var exit = AtElevatorExit(signsCanPose: true, online: true);
        Assert.AreEqual(2, exit.Inner.AttemptCount, "online the exit asks VPS at once");
        CollectionAssert.Contains(Labels(exit.Runner), LiveDoorHud.PointAtSignDetail);
        if (signFirst)
        {
            Assert.AreEqual(IndoorSignPoseStatus.Ok, exit.Signs.ObservePose(SignAt(exit, 5)));
            exit.Inner.CompleteLocalized(.73f);
            Assert.IsTrue(exit.Signs.FromSigns, "the late VPS callback does not replace the sign fix");
        }
        else
        {
            exit.Inner.CompleteLocalized(.73f);
            exit.Signs.ObservePose(SignAt(exit, 5));
            Assert.IsFalse(exit.Signs.FromSigns, "the late sign does not replace the VPS fix");
        }
        AssertExitPathDrawn(exit);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void OfflineElevatorExitWaitsForARoomSignWithoutVps(bool multiSet)
    {
        var exit = AtElevatorExit(signsCanPose: true, online: false, multiSet: multiSet);
        Assert.AreEqual(1, exit.Session.Queries, "only the initial VPS query is counted");
        var queries = exit.Session.Queries;
        for (var i = 0; i < 4; i++)
        {
            exit.Session.Tick(IndoorArSession.LocalizeTimeoutS);
            Call(exit.Runner, "Update");
        }
        Assert.AreEqual(1, exit.Inner.AttemptCount, "no MultiSet request is sent offline");
        Assert.AreEqual(queries, exit.Session.Queries, "and none is counted");
        Assert.IsFalse(exit.Session.LocalizationFailed, "no VPS timeout runs offline");
        Assert.AreEqual(IndoorArState.Localizing, exit.Session.State);
        CollectionAssert.Contains(Labels(exit.Runner), LiveDoorHud.PointAtSignDetail);
        var sighting = SignAt(exit, 5);
        sighting.RoomId = exit.Calibration.signs[0].doorKey = "VEC519";
        var match = IndoorRoomIdentityMatcher.MatchSign(sighting.RoomId, VecDirectory);
        var started = Field<float>(exit.Runner, "_sessionStarted");
        var origin = exit.Inner.MapSpace.rotation;
        Call(exit.Runner, "OnSignRead", sighting.RoomId, match, started, sighting);
        Call(exit.Runner, "OnSignRead", sighting.RoomId, match, started, sighting);
        Assert.That(Quaternion.Angle(origin, exit.Inner.MapSpace.rotation), Is.GreaterThan(1f));
        AssertExitPathDrawn(exit);
    }

    [TestCase(true)]
    [TestCase(false)]
    public void ElevatorExitAsksVpsOnTheFirstFrameTheNetworkIsBack(bool signsCanPose)
    {
        var exit = AtElevatorExit(signsCanPose, online: false);
        Call(exit.Runner, "Update");
        Assert.AreEqual(1, exit.Inner.AttemptCount);
        exit.Online = true;
        Call(exit.Runner, "Update");
        Assert.AreEqual(2, exit.Inner.AttemptCount, "VPS is requested once reachability reports online");
        exit.Inner.CompleteLocalized(.73f);
        AssertExitPathDrawn(exit);
    }

    [Test]
    public void SettledWrongFloorTakesPriorityOverThePendingElevatorExitPrompt()
    {
        var exit = AtElevatorExit(signsCanPose: true, online: true);
        CollectionAssert.Contains(Labels(exit.Runner), LiveDoorHud.PointAtSignDetail);
        double clock = 0;
        exit.Session.PressureClock = () => clock;
        void SettleAt(float pressure)
        {
            var until = clock + 12;
            for (; clock < until; clock++)
            {
                exit.Session.OnPressure(pressure, clock);
                Call(exit.Runner, "Update");
            }
        }

        SettleAt(1000f);
        exit.Session.OnSignFloor(5); // Anchor pressure at the target before leaving it.
        SettleAt(1000.47f);
        const string wrongFloorPrompt = "This is the 4th floor. Take the elevator to the 5th floor.";
        CollectionAssert.Contains(Labels(exit.Runner), wrongFloorPrompt);
        CollectionAssert.DoesNotContain(Labels(exit.Runner), LiveDoorHud.PointAtSignDetail);
        Assert.AreEqual(2, exit.Inner.AttemptCount);
        AssertPath(exit.Runner, false);

        SettleAt(1000.94f);
        CollectionAssert.DoesNotContain(Labels(exit.Runner), wrongFloorPrompt);
        CollectionAssert.Contains(Labels(exit.Runner), "Take the elevator");
        AssertPath(exit.Runner, false);

        SettleAt(1000f);
        CollectionAssert.Contains(Labels(exit.Runner), LiveDoorHud.PointAtSignDetail);
        CollectionAssert.DoesNotContain(Labels(exit.Runner), wrongFloorPrompt);
        Assert.AreEqual(2, exit.Inner.AttemptCount);
        exit.Inner.CompleteLocalized(.73f);
        AssertExitPathDrawn(exit);
    }

    [Test]
    public void ASignFixOnAnotherFloorDoesNotConfirmTheElevatorExit()
    {
        var exit = AtElevatorExit(signsCanPose: true, online: false);
        exit.Session.OnSignFloor(4);
        var floor4Y = IndoorWalkGrid.ForFloor(Resources.Load<TextAsset>("IndoorWalkGrid").text, 4).FloorY;
        exit.Camera.transform.localPosition = new Vector3(exit.Landing.x, floor4Y + 1.5f, exit.Landing.z);
        Assert.AreEqual(IndoorSignPoseStatus.Implausible, exit.Signs.ObservePose(SignAt(exit, 4)));
        Call(exit.Runner, "Update");
        Assert.AreEqual(IndoorArState.Localizing, exit.Session.State);
        Assert.IsNull(Plan(exit.Runner).Route);
        AssertPath(exit.Runner, false);
        CollectionAssert.Contains(Labels(exit.Runner), LiveDoorHud.PointAtSignDetail);
        CollectionAssert.DoesNotContain(Labels(exit.Runner), "This is the 4th floor. Take the elevator to the 5th floor.");
        exit.Session.OnSignFloor(5);
        Assert.AreEqual(IndoorSignPoseStatus.Ok, exit.Signs.ObservePose(SignAt(exit, 5)));
        AssertExitPathDrawn(exit);
    }

    [Test]
    public void StairsPinIsHiddenOutsideDebugBuilds()
    {
        Assert.IsFalse(IndoorArRunner.ConnectorPinVisible(IndoorRoutePlan.Stairs, false),
            "release users follow the path, not a stairs landmark");
        Assert.IsTrue(IndoorArRunner.ConnectorPinVisible(IndoorRoutePlan.Stairs, true));
        Assert.IsTrue(IndoorArRunner.ConnectorPinVisible(IndoorRoutePlan.Elevator, false));
        Assert.IsTrue(IndoorArRunner.ConnectorPinVisible(null, false), "the room pin is never gated");
    }

    [TestCase(false, LiveDoorHud.NoConnectionDetail)]
    [TestCase(true, "Move your phone slowly across the hallway")]
    public void ADeviceThatCannotPoseFromSignsShowsWhatUnblocksTheExit(bool online, string detail)
    {
        var exit = AtElevatorExit(signsCanPose: false, online);
        Call(exit.Runner, "Update");
        Assert.AreEqual(online ? 2 : 1, exit.Inner.AttemptCount);
        var labels = Labels(exit.Runner);
        CollectionAssert.Contains(labels, detail);
        CollectionAssert.DoesNotContain(labels, LiveDoorHud.PointAtSignDetail);
        AssertPath(exit.Runner, false);
    }
}
