using System.Globalization;
using IndoorAr;
using NUnit.Framework;

public class IndoorArContractTests
{
    const string Vec119 =
        "{\"schemaVersion\":1,\"room\":\"119\",\"doorKey\":\"VEC119\",\"floor\":\"1\"," +
        "\"position\":{\"x\":-5.7651,\"y\":-1.8186,\"z\":22.6689},\"headingDeg\":185.36," +
        "\"mapCode\":\"MSET_XTBY7AM7ZK77\",\"frame\":\"multiset-mapset\"}";

    [Test]
    public void LocalizeOnlyRequestNeedsNoDoorPose()
    {
        Assert.IsTrue(IndoorArContract.TryParseRequest("{\"schemaVersion\":1,\"mode\":\"localize\",\"mapCode\":\"MSET_XTBY7AM7ZK77\",\"frame\":\"multiset-mapset\"}", out var request));
        Assert.IsTrue(request.LocalizeOnly);
    }

    [Test]
    public void ParsesAValidRequest()
    {
        Assert.IsTrue(IndoorArContract.TryParseRequest(Vec119, out var request));
        Assert.AreEqual("119", request.room);
        Assert.AreEqual("VEC119", request.doorKey);
        Assert.AreEqual("1", request.floor);
        Assert.AreEqual(-5.7651f, request.position.x, 1e-4f);
        Assert.AreEqual(22.6689f, request.position.z, 1e-4f);
        Assert.AreEqual(185.36f, request.headingDeg, 1e-3f);
        Assert.AreEqual("MSET_XTBY7AM7ZK77", request.mapCode);
        Assert.AreEqual("multiset-mapset", request.frame);
    }

    [Test]
    public void StepFreeIsOptionalAndOffUnlessTheHostAsks()
    {
        Assert.IsTrue(IndoorArContract.TryParseRequest(Vec119, out var plain));
        Assert.IsFalse(plain.stepFree);
        Assert.IsTrue(IndoorArContract.TryParseRequest(Vec119.Replace("\"room\":", "\"stepFree\":true,\"room\":"), out var stepFree));
        Assert.IsTrue(stepFree.stepFree);
        Assert.AreEqual("VEC119", stepFree.doorKey);
    }

    [Test]
    public void ParsesAV2RequestWithArToken()
    {
        var json = Vec119.Replace("\"schemaVersion\":1", "\"schemaVersion\":2")
            .Replace("\"frame\"", "\"arToken\":{\"token\":\"tok\",\"expiresOn\":\"2030-01-01T00:00:00Z\"},\"frame\"");
        Assert.IsTrue(IndoorArContract.TryParseRequest(json, out var request));
        Assert.AreEqual(2, request.schemaVersion);
        var supplied = IndoorArContract.ReadArToken(json);
        Assert.AreEqual("tok", supplied.token);
        Assert.AreEqual("2030-01-01T00:00:00Z", supplied.expiresOn);
        Assert.AreEqual("VEC119", request.doorKey);
    }

    [Test]
    public void ParsesAV2RequestWithoutArToken()
    {
        var json = Vec119.Replace("\"schemaVersion\":1", "\"schemaVersion\":2");
        Assert.IsTrue(IndoorArContract.TryParseRequest(json, out var request));
        Assert.IsNull(request.arToken);
        Assert.IsNull(IndoorArContract.ReadArToken(json));
    }

    const string Outdoor =
        "{\"schemaVersion\":2,\"mode\":\"outdoor\"," +
        "\"destination\":{\"name\":\"VEC\",\"latitude\":33.7829,\"longitude\":-118.1108},\"dataUseAccepted\":true}";

    [Test]
    public void OutdoorRequestNeedsOnlyADestination()
    {
        Assert.IsTrue(IndoorArContract.TryParseRequest(Outdoor, out var request));
        Assert.IsTrue(request.OutdoorOnly);
        Assert.IsTrue(request.dataUseAccepted);
        Assert.AreEqual("VEC", request.destination.name);
        Assert.AreEqual(33.7829, request.destination.latitude, 1e-9);
        Assert.AreEqual(-118.1108, request.destination.longitude, 1e-9);
    }

    [Test]
    public void OutdoorRequestWithoutTheNoticeFlagStillNeedsConsent()
    {
        Assert.IsTrue(IndoorArContract.TryParseRequest(Outdoor.Replace(",\"dataUseAccepted\":true", ""), out var request));
        Assert.IsFalse(request.dataUseAccepted);
    }

    [Test]
    public void OutdoorRequestAcceptsZeroCoordinates()
    {
        Assert.IsTrue(IndoorArContract.TryParseRequest(
            "{\"schemaVersion\":2,\"mode\":\"outdoor\",\"destination\":{\"latitude\":0,\"longitude\":0}}",
            out var request));
        Assert.AreEqual(0, request.destination.latitude);
        Assert.AreEqual(0, request.destination.longitude);
    }

    static string WithRoute(string waypoints) =>
        Outdoor.Replace(",\"dataUseAccepted\":true", ",\"dataUseAccepted\":true,\"route\":{\"waypoints\":" + waypoints + "}");

    [Test]
    public void OutdoorRequestCarriesAnOrderedRoute()
    {
        Assert.IsTrue(IndoorArContract.TryParseRequest(
            WithRoute("[{\"latitude\":33.78,\"longitude\":-118.11},{\"latitude\":0,\"longitude\":0},{\"latitude\":33.7829,\"longitude\":-118.1108}]"),
            out var request));
        Assert.IsTrue(request.HasRoute);
        Assert.AreEqual(3, request.route.waypoints.Length);
        Assert.AreEqual(33.78, request.route.waypoints[0].latitude, 1e-9);
        Assert.AreEqual(0, request.route.waypoints[1].longitude);
    }

    [Test]
    public void OutdoorRequestWithoutARouteIsDirectionOnly()
    {
        Assert.IsTrue(IndoorArContract.TryParseRequest(Outdoor, out var request));
        Assert.IsFalse(request.HasRoute);
        Assert.IsTrue(IndoorArContract.TryParseRequest(WithRoute("[]"), out request));
        Assert.IsFalse(request.HasRoute);
    }

    [TestCase("[{\"latitude\":33.78,\"longitude\":-118.11}]")]
    [TestCase("[{\"latitude\":33.78,\"longitude\":-118.11},{\"latitude\":33.79}]")]
    [TestCase("[{\"latitude\":33.78,\"longitude\":-118.11},{\"longitude\":-118.12}]")]
    [TestCase("[{\"latitude\":33.78,\"longitude\":-118.11},{\"latitude\":91,\"longitude\":-118.12}]")]
    [TestCase("[{\"latitude\":33.78,\"longitude\":-118.11},{\"latitude\":33.79,\"longitude\":181}]")]
    public void RejectsABadOutdoorRoute(string waypoints)
    {
        Assert.IsFalse(IndoorArContract.TryParseRequest(WithRoute(waypoints), out var request));
        Assert.IsNull(request);
    }

    [Test]
    public void RejectsARouteWithTooManyWaypoints()
    {
        var points = string.Join(",", System.Linq.Enumerable.Repeat("{\"latitude\":33.78,\"longitude\":-118.11}", IndoorArContract.MaxRouteWaypoints + 1));
        Assert.IsFalse(IndoorArContract.TryParseRequest(WithRoute("[" + points + "]"), out _));
    }

    [TestCase("{\"schemaVersion\":2,\"mode\":\"outdoor\",\"dataUseAccepted\":true}")]
    [TestCase("{\"schemaVersion\":2,\"mode\":\"outdoor\",\"destination\":{\"name\":\"VEC\"}}")]
    [TestCase("{\"schemaVersion\":2,\"mode\":\"outdoor\",\"destination\":{\"longitude\":-118.1108}}")]
    [TestCase("{\"schemaVersion\":2,\"mode\":\"outdoor\",\"destination\":{\"latitude\":33.7829}}")]
    [TestCase("{\"schemaVersion\":2,\"mode\":\"outdoor\",\"destination\":{\"latitude\":90.1,\"longitude\":-118.1108}}")]
    [TestCase("{\"schemaVersion\":2,\"mode\":\"outdoor\",\"destination\":{\"latitude\":33.7829,\"longitude\":180.1}}")]
    [TestCase("{\"schemaVersion\":3,\"mode\":\"outdoor\",\"destination\":{\"latitude\":33.7829,\"longitude\":-118.1108}}")]
    [TestCase("{\"schemaVersion\":2,\"mode\":\"somewhere\",\"destination\":{\"latitude\":33.7829,\"longitude\":-118.1108}}")]
    public void RejectsABadOutdoorRequest(string json)
    {
        Assert.IsFalse(IndoorArContract.TryParseRequest(json, out var request));
        Assert.IsNull(request);
    }

    [Test]
    public void BuildsUnavailable()
    {
        Assert.AreEqual(
            "{\"status\":\"unavailable\",\"localizationQueries\":0,\"durationMs\":12}",
            IndoorArContract.Unavailable(0, 12));
    }

    [Test]
    public void BuildsStepFreeUnavailableWithTypedErrorCode()
    {
        Assert.AreEqual("STEP_FREE_UNVERIFIED", IndoorArContract.StepFreeUnverified);
        Assert.AreEqual(
            "{\"status\":\"unavailable\",\"errorCode\":\"STEP_FREE_UNVERIFIED\",\"localizationQueries\":1,\"durationMs\":12}",
            IndoorArContract.Unavailable(1, 12, IndoorArContract.StepFreeUnverified));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("not json")]
    [TestCase("{\"schemaVersion\":0,\"doorKey\":\"VEC119\",\"floor\":\"1\",\"mapCode\":\"M\",\"frame\":\"multiset-mapset\"}")]
    [TestCase("{\"schemaVersion\":3,\"doorKey\":\"VEC119\",\"floor\":\"1\",\"mapCode\":\"M\",\"frame\":\"multiset-mapset\"}")]
    [TestCase("{\"schemaVersion\":1,\"floor\":\"1\",\"mapCode\":\"M\",\"frame\":\"multiset-mapset\"}")]
    [TestCase("{\"schemaVersion\":1,\"doorKey\":\"\",\"floor\":\"1\",\"mapCode\":\"M\",\"frame\":\"multiset-mapset\"}")]
    [TestCase("{\"schemaVersion\":1,\"doorKey\":\"VEC119\",\"mapCode\":\"M\",\"frame\":\"multiset-mapset\"}")]
    [TestCase("{\"schemaVersion\":1,\"doorKey\":\"VEC119\",\"floor\":\"1\",\"frame\":\"multiset-mapset\"}")]
    public void RejectsABadRequest(string json)
    {
        Assert.IsFalse(IndoorArContract.TryParseRequest(json, out var request));
        Assert.IsNull(request);
    }

    [Test]
    public void ParsesAForeignFrameSoTheSessionCanReportMapMismatch()
    {
        var json = Vec119.Replace("multiset-mapset", "unity-world");
        Assert.IsTrue(IndoorArContract.TryParseRequest(json, out var request));
        Assert.AreEqual("unity-world", request.frame);
    }

    [TestCase("multiset-mapset", "MSET_XTBY7AM7ZK77", true)]
    [TestCase("unity-world", "MSET_XTBY7AM7ZK77", false)]
    [TestCase("multiset-mapset", "MSET_OTHER", false)]
    public void ChecksFrameAndMapCode(string frame, string mapCode, bool expected)
    {
        var request = new IndoorArRequest { frame = frame, mapCode = mapCode };
        Assert.AreEqual(expected, IndoorArContract.CheckMap(request, "MSET_XTBY7AM7ZK77"));
    }

    [Test]
    public void BuildsLocalizationFailed()
    {
        Assert.AreEqual(
            "{\"status\":\"localizationFailed\",\"localizationQueries\":4,\"durationMs\":60000}",
            IndoorArContract.LocalizationFailed(4, 60000));
    }

    [Test]
    public void ErrorCodesMatchTheDartContract()
    {
        Assert.AreEqual("MAP_MISMATCH", IndoorArContract.MapMismatch);
        Assert.AreEqual("ARCORE_UNSUPPORTED", IndoorArContract.ArcoreUnsupported);
        Assert.AreEqual("MULTISET_AUTH", IndoorArContract.MultisetAuth);
        Assert.AreEqual("NETWORK", IndoorArContract.Network);
        Assert.AreEqual("STEP_FREE_UNVERIFIED", IndoorArContract.StepFreeUnverified);
    }

    [Test]
    public void BuildsArrived()
    {
        Assert.AreEqual(
            "{\"status\":\"arrived\",\"checkDistanceM\":0.42,\"localizationQueries\":0,\"durationMs\":1234}",
            IndoorArContract.Arrived(0.42f, 0, 1234));
    }

    [Test]
    public void BuildsSignArrivalWithoutADistance()
    {
        Assert.AreEqual(
            "{\"status\":\"arrived\",\"localizationQueries\":1,\"durationMs\":9}",
            IndoorArContract.ArrivedBySign(1, 9));
    }

    [Test]
    public void ParsesTheSignArrivalCapabilityAndIgnoresItsAbsence()
    {
        Assert.IsTrue(IndoorArContract.TryParseRequest(Vec119.Replace("\"room\":", "\"capabilities\":[\"signArrival\"],\"room\":"), out var capable));
        Assert.IsTrue(capable.SupportsSignArrival);
        Assert.IsTrue(IndoorArContract.TryParseRequest(Vec119, out var legacy));
        Assert.IsFalse(legacy.SupportsSignArrival);
    }

    [TestCase(float.NaN)]
    [TestCase(float.PositiveInfinity)]
    [TestCase(float.NegativeInfinity)]
    [TestCase(-0.1f)]
    public void ArrivedWithAnInvalidDistanceBecomesAnError(float distance)
    {
        Assert.AreEqual(
            "{\"status\":\"error\",\"errorCode\":\"BAD_REQUEST\",\"localizationQueries\":2,\"durationMs\":7}",
            IndoorArContract.Arrived(distance, 2, 7));
    }

    [Test]
    public void BuildsArrivedWithConfidence()
    {
        Assert.AreEqual(
            "{\"status\":\"arrived\",\"checkDistanceM\":0.42,\"confidence\":0.73,\"localizationQueries\":1,\"durationMs\":1234}",
            IndoorArContract.Arrived(0.42f, 1, 1234, 0.73f));
    }

    [TestCase(float.NaN)]
    [TestCase(float.PositiveInfinity)]
    [TestCase(float.NegativeInfinity)]
    public void InvalidConfidenceBecomesAnError(float confidence)
    {
        StringAssert.Contains("\"errorCode\":\"BAD_REQUEST\"",
            IndoorArContract.Arrived(1f, 1, 3, confidence));
    }

    [Test]
    public void BuildsCancelledAndError()
    {
        Assert.AreEqual(
            "{\"status\":\"cancelled\",\"localizationQueries\":1,\"durationMs\":5}",
            IndoorArContract.Cancelled(1, 5));
        Assert.AreEqual(
            "{\"status\":\"error\",\"errorCode\":\"BAD_REQUEST\",\"localizationQueries\":0,\"durationMs\":5}",
            IndoorArContract.Error(IndoorArContract.BadRequest, 0, 5));
    }

    [Test]
    public void WritesDecimalPointsInAnyCulture()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            StringAssert.Contains("\"checkDistanceM\":1.5,", IndoorArContract.Arrived(1.5f, 0, 1));
            StringAssert.Contains("\"confidence\":0.1234567,", IndoorArContract.Arrived(1.5f, 0, 1, 0.1234567f));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Test]
    public void StatusCarriesAPoseOnlyOnceLocalized()
    {
        const string head = "{\"type\":\"status\",\"schemaVersion\":2,\"sessionId\":\"abc\",\"seq\":3," +
            "\"mapCode\":\"MSET_XTBY7AM7ZK77\",\"frame\":\"multiset-mapset\",";
        Assert.AreEqual(head + "\"state\":\"localizing\",\"tracking\":true,\"roomRecognized\":\"VEC120\"," +
            "\"roomFloor\":1,\"localized\":false,\"fallbackAvailable\":true}",
            IndoorArContract.Status("abc", 3, "MSET_XTBY7AM7ZK77", IndoorArState.Localizing, true, "VEC120", 1,
                false, true, null, new UnityEngine.Vector3(1f, 2f, 3f), UnityEngine.Quaternion.identity));
        Assert.AreEqual(head + "\"state\":\"pinned\",\"tracking\":false,\"localized\":true," +
            "\"fallbackAvailable\":false,\"pose\":{\"source\":\"sign\",\"position\":{\"x\":1.5,\"y\":-2,\"z\":0.25}," +
            "\"rotation\":{\"x\":0,\"y\":0,\"z\":0,\"w\":1}}}",
            IndoorArContract.Status("abc", 3, "MSET_XTBY7AM7ZK77", IndoorArState.Pinned, false, null, 0,
                true, false, "sign", new UnityEngine.Vector3(1.5f, -2f, .25f), UnityEngine.Quaternion.identity));
    }

    [Test]
    public void OldStartFloorFieldsParseAndChangeNothing()
    {
        const string current = "{\"schemaVersion\":2,\"room\":\"215\",\"doorKey\":\"VEC215\",\"floor\":\"2\"," +
            "\"position\":{\"x\":1,\"y\":2,\"z\":3},\"headingDeg\":0,\"mapCode\":\"MSET_X\",\"frame\":\"multiset-mapset\"}";
        var old = current.TrimEnd('}') + ",\"floorEvidenceVersion\":1,\"startFloor\":\"1\",\"startFloorAgeS\":0," +
            "\"pressureSinceStart\":{\"settled\":true,\"moved\":false,\"sampleAgeS\":0,\"deltaHpa\":0.05},\"requestSentAtBootS\":1}";
        (int Floor, float Y)[] floors = { (1, -2f), (2, 2.2f) };
        const float floor2CameraY = 3.7f;
        foreach (var json in new[] { current, old })
        {
            Assert.IsTrue(IndoorArContract.TryParseRequest(json, out var request), json);
            var session = new IndoorArSession(request, "MSET_X");
            session.OnArSupport(true);
            session.OnAuthenticated();
            Assert.AreEqual((0, false), (session.HintFloor(out _), session.PoseConflictsWithSign(floor2CameraY, floors)),
                "the first request is unhinted and the floor 2 pose is accepted");
            session.OnLocalized();
            session.OnTrackedPose(floor2CameraY, floors);
            Assert.AreEqual(2, session.CurrentFloor(floor2CameraY, floors));
        }
    }
}
