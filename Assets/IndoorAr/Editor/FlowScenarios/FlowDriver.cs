using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine.XR.ARFoundation;
using Object = UnityEngine.Object;

namespace IndoorAr.Editor.FlowScenarios
{
    /// <summary>
    /// Drives a real <see cref="IndoorArRunner"/> without a player loop, the way IndoorArRunnerTests does:
    /// private Start/Update/UpdateHud by reflection, a scripted localizer, fed pressure and a moved AR camera.
    /// One driver per scenario run; <see cref="Begin"/> starts each launch inside it.
    /// </summary>
    public sealed partial class FlowDriver : IDisposable
    {
        const string BaseRequest = "{\"schemaVersion\":1,\"room\":\"119\",\"doorKey\":\"VEC119\",\"floor\":\"1\"," +
            "\"position\":{\"x\":-5.7651,\"y\":-1.8186,\"z\":22.6689},\"headingDeg\":185.36," +
            "\"mapCode\":\"MSET_XTBY7AM7ZK77\",\"frame\":\"multiset-mapset\"}";
        /// <summary>Pressure change per storey (VEC: ~4 m).</summary>
        public const float HpaPerFloor = .47f;
        /// <summary>Elevator ramp, about 1.2 m/s.</summary>
        const float RideHpaPerS = .15f;
        const float StepM = .5f;
        const float MarkerMatchM = .9f;

        static readonly MethodInfo SetArState = typeof(ARSession).GetProperty("state").GetSetMethod(true);

        public readonly FlowScenario Scenario;
        public readonly string Directory;
        public readonly Dictionary<int, IndoorWalkGrid> Grids;
        public readonly List<string> Logs = new();

        public GameObject Host { get; private set; }
        public IndoorArRunner Runner { get; private set; }
        public FlowFakeLocalizer Localizer { get; private set; }
        public Camera Camera { get; private set; }
        public FlowStart Launch { get; private set; }
        public Vector3 Door { get; private set; }
        public double Clock { get; private set; }
        public float Hpa { get; private set; } = 1000f;

        readonly ARSessionState _arState;
        readonly string _request;
        readonly List<(string Id, Vector3 Position)> _markers = new();
        HashSet<GameObject> _keptRoots;
        bool _online = true;

        public FlowDriver(FlowScenario scenario, string captureRoot = null)
        {
            Scenario = scenario;
            Directory = File.ReadAllText(Path.Combine(Application.dataPath, "IndoorNavigation/Data/vec_floors12345.json"));
            Grids = IndoorWalkGrid.LoadFloors(Resources.Load<TextAsset>("IndoorWalkGrid").text);
            for (var floor = IndoorFloorFusion.MinFloor; floor <= IndoorFloorFusion.MaxFloor; floor++)
                foreach (var marker in IndoorRoomIdentityMatcher.FloorConnectors(Directory, floor))
                    _markers.Add((marker.Id, marker.PositionInMap));
            _arState = ARSession.state;
            _request = IndoorArBridge.EditorRequestJson;
            Application.logMessageReceived += OnLog;
            if (captureRoot != null) SetUpCapture(captureRoot);
        }

        public IndoorArSession Session => Runner == null ? null : Field<IndoorArSession>(Runner, "_session");
        public IndoorRoutePlan Plan => Runner == null ? null : Field<IndoorRoutePlan>(Runner, "_plan");
        public IndoorHud Hud => Runner == null ? null : Field<IndoorHud>(Runner, "_hud");
        /// <summary>The HUD view last composed by the runner (title, detail, buttons...).</summary>
        public IndoorHudView View => Hud == null ? null : Field<IndoorHudView>(Hud, "_view");
        public Transform Map => Localizer.MapSpace;
        public Vector3 CameraInMap => Map.InverseTransformPoint(Camera.transform.position);
        public (int Floor, float Y)[] FloorHeights => Field<(int Floor, float Y)[]>(Runner, "_floorHeights");
        /// <summary>Floor of the tracked pose in the map; 0 when between floors.</summary>
        public int PoseFloor => Session.PoseFloor(CameraInMap.y, FloorHeights);

        // ---- Launch ----------------------------------------------------------------------------------

        public void Begin(FlowStart start)
        {
            EndLaunch();
            _keptRoots = new HashSet<GameObject>(SceneManager.GetActiveScene().GetRootGameObjects());
            Launch = start;
            Door = DoorOf(start.Door);
            var request = JsonUtility.FromJson<IndoorArRequest>(BaseRequest);
            request.doorKey = start.Door;
            request.room = start.Door.Substring(3);
            request.floor = FloorOf(start.Door).ToString();
            request.stepFree = start.StepFree;
            request.position = new IndoorArVector3 { x = Door.x, y = Door.y, z = Door.z };
            IndoorArBridge.EditorRequestJson = JsonUtility.ToJson(request);
            SetArState.Invoke(null, new object[] { ARSessionState.SessionTracking });

            Host = new GameObject($"Flow {Scenario.Id}");
            Host.AddComponent<IndoorRoomMlKitOcr>().Configure(null, new TextAsset(Directory));
            Localizer = Host.AddComponent<FlowFakeLocalizer>();
            Runner = Host.AddComponent<IndoorArRunner>();
            Localizer.MapSpace = new GameObject("Map origin").transform;
            Localizer.MapSpace.SetParent(Host.transform, false);
            var floor = start.Floor > 0 ? start.Floor : FloorOf(start.Near);
            var near = IndoorRoomIdentityMatcher.FloorMarkers(Directory, floor).Find(m => m.Id == start.Near);
            if (near.Id == null) throw new InvalidOperationException($"no marker {start.Near} on floor {floor}");
            if (!Grids[floor].TryApproach(near.PositionInMap + start.Offset, out var foot))
                throw new InvalidOperationException($"{start.Near} is off the floor {floor} walk grid");
            Camera = new GameObject("AR camera", typeof(Camera)).GetComponent<Camera>();
            Camera.transform.SetParent(Host.transform, false);
            Camera.transform.position = foot + Vector3.up * IndoorRouteProgress.EyeHeightM;
            var pinPrefab = new GameObject("Pin prefab");
            pinPrefab.transform.SetParent(Host.transform, false);
            Runner.Configure(Localizer, pinPrefab, Camera);
            Runner.SetLocalizationMode(IndoorLocalizationMode.MultiSet);
            Runner.DiagnosticSink = Logs.Add;
            Runner.NetworkReachable = () => _online;
            _online = true;
            Clock = 0;
            Hpa = 1000f;
            if (_capture) PrepareArCamera();

            ((IEnumerator)Call("Start")).MoveNext();
            Session.PressureClock = () => Clock;
            Runner.RouteClock = () => Clock;
            Session.OnArSupport(true);
            Localizer.DeferAnswer = start.DeferFirstFix;
            Localizer.Authenticate();
            Session.Tick(IndoorFloorFusion.FirstFixWaitS);
            Update();
            if (start.DeferFirstFix) return;
            if (Session.State != IndoorArState.Pinned)
                throw new InvalidOperationException($"launch did not pin: state={Session.State}");
            Localizer.DeferAnswer = true; // later fixes answer only through LocalizeOn / LocalizeFails
            FaceRoute();
            Tick(LiveDoorHud.LocationFoundHoldS + .1f); // past the "Location found" card, guiding

        }

        void EndLaunch()
        {
            if (Host == null) return;
            foreach (var root in SceneManager.GetActiveScene().GetRootGameObjects())
                if (!_keptRoots.Contains(root)) Object.DestroyImmediate(root);
            Host = null;
            Runner = null;
            _scans.Clear();
        }

        public void Dispose()
        {
            EndLaunch();
            TearDownCapture();
            SetArState.Invoke(null, new object[] { _arState });
            IndoorArBridge.EditorRequestJson = _request;
            Application.logMessageReceived -= OnLog;
        }

        void OnLog(string message, string stack, LogType type) => Logs.Add(message);

        // ---- Steps -----------------------------------------------------------------------------------

        /// <summary>One runner frame.</summary>
        public void Update() => Call("Update");

        public void Walk(float metres, bool untilLegEnds)
        {
            var left = metres;
            for (var guard = 0; guard < 4000 && left > 0f; guard++)
            {
                var route = Plan?.Route ?? throw new InvalidOperationException("no route to walk");
                var along = Along(route, CameraInMap - Vector3.up * IndoorRouteProgress.EyeHeightM, out var length);
                if (length - along < .05f)
                {
                    if (untilLegEnds) return;
                    Update();
                    if (Plan.Route == null || ReferenceEquals(Plan.Route, route)) return; // the walk ended
                    continue;
                }
                var step = Mathf.Min(StepM, left, length - along);
                StandOn(route, along + step);
                Update();
                left -= step;
                if (untilLegEnds && !ReferenceEquals(Plan?.Route, route)) return;
            }
        }

        /// <summary>Doors close (11 s held), then the barometer ramps; the tracked pose stays where it boarded.</summary>
        public void Ride(int toFloor)
        {
            var from = Plan?.ElevatorLeg?.From ?? PoseFloor;
            for (var i = 0; i < 11; i++) Tick(1f);
            var target = Hpa - (toFloor - from) * HpaPerFloor;
            while (Mathf.Abs(Hpa - target) > 1e-4f)
            {
                Hpa = Mathf.MoveTowards(Hpa, target, RideHpaPerS);
                Tick(1f);
            }
        }

        public void Advance(float seconds)
        {
            var steps = Mathf.Max(1, Mathf.CeilToInt(seconds));
            for (var i = 0; i < steps; i++) Tick(seconds / steps);
        }

        /// <summary>One sample of the held pressure and <paramref name="dt"/> of session and HUD time.</summary>
        void Tick(float dt)
        {
            Clock += dt;
            Session.OnPressure(Hpa, Clock);
            Session.Tick(dt);
            if (Session.State == IndoorArState.Pinned) SetField(Runner, "_pinnedFor", Field<float>(Runner, "_pinnedFor") + dt);
            SetField(Runner, "_connectorFailureUntil", Field<float>(Runner, "_connectorFailureUntil") - dt);
            Update();
        }

        public void SetTracking(bool tracking)
        {
            SetArState.Invoke(null, new object[] { tracking ? ARSessionState.SessionTracking : ARSessionState.SessionInitializing });
            Update();
        }

        public void SetOnline(bool online)
        {
            _online = online;
            Update();
        }

        /// <summary>The pending attempt answers with a pose that moves the camera onto <paramref name="floor"/>.</summary>
        public void LocalizeOn(int floor)
        {
            var here = PoseFloor > 0 ? PoseFloor : Plan?.Floor ?? floor;
            var lift = Grids[here].FloorY - Grids[floor].FloorY;
            var candidate = new GameObject("VPS candidate").transform;
            candidate.SetParent(Host.transform, false);
            candidate.SetPositionAndRotation(Map.position + Map.rotation * new Vector3(.3f, lift, 0f), Map.rotation);
            Localizer.CompleteCandidate(candidate, .8f);
            Object.DestroyImmediate(candidate.gameObject);
            FaceRoute();
            Update();
        }

        public void LocalizeFails()
        {
            Localizer.CompleteWithoutPose();
            Update();
        }

        /// <summary>A sign plate confirmed by two OCR reads.</summary>
        public void Plate(string text)
        {
            var match = IndoorRoomIdentityMatcher.MatchSign(text, Directory);
            if (match.Status != IndoorRoomMatchStatus.Matched) throw new InvalidOperationException($"plate {text}: {match.Status}");
            var started = Field<float>(Runner, "_sessionStarted");
            Call("OnSignRead", text, match, started, null);
            Call("OnSignRead", text, match, started, null);
            Update();
        }

        public void Tap(string label)
        {
            var button = Runner.GetComponentsInChildren<Button>()
                .FirstOrDefault(b => b.GetComponentInChildren<Text>()?.text == label);
            if (button == null)
                throw new InvalidOperationException($"no visible \"{label}\" button; visible [{string.Join(", ", VisibleButtons())}]");
            button.onClick.Invoke();
            Call("UpdateHud");
            Update();
        }

        // ---- Observations ----------------------------------------------------------------------------

        public List<string> VisibleButtons() => Runner == null ? new List<string>() : Runner.GetComponentsInChildren<Button>()
            .Select(b => b.GetComponentInChildren<Text>()?.text).Where(t => !string.IsNullOrEmpty(t)).ToList();

        /// <summary>The floor ribbon is active and drawn.</summary>
        public bool RouteLineVisible()
        {
            var path = Runner == null ? null : Field<IndoorRoutePath>(Runner, "_path");
            if (path == null) return false;
            path.RefreshVisibility(Camera);
            return path.Drawn; // any ribbon strip (hallway, stairs, side-step) in the AR frustum
        }

        public string ConnectorName() => Plan?.ElevatorLeg != null ? IndoorRoutePlan.Elevator
            : Plan?.StairsRoute.Points != null ? IndoorRoutePlan.Stairs : "none";

        /// <summary>"door", the nearest stairs/elevator marker id, or "(x, z)" for a map point.</summary>
        public string NamePoint(Vector3? point, bool exists)
        {
            if (!exists || point is not { } p) return "none";
            static float Flat(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;
            if (Flat(p, Door) < MarkerMatchM && Mathf.Abs(p.y - Door.y) < 2.5f) return "door";
            var best = _markers.Where(m => Mathf.Abs(m.Position.y - p.y) < 2.5f)
                .OrderBy(m => Flat(m.Position, p)).FirstOrDefault();
            return best.Id != null && Flat(best.Position, p) < MarkerMatchM ? best.Id : $"({p.x:0.0}, {p.z:0.0})";
        }

        // ---- Helpers ---------------------------------------------------------------------------------

        public Vector3 DoorOf(string key) => IndoorRoomIdentityMatcher.MatchSign(key, Directory).Landmark.DoorPositionInMap;

        /// <summary>First digit after "VEC" (VEC330 -> 3, VECelev1 -> 1, VECstairsF2A -> 2).</summary>
        static int FloorOf(string id) => int.Parse(Regex.Match(id, @"\d").Value);

        /// <summary>Turn the camera along the shown route without moving it.</summary>
        public void FaceRoute()
        {
            if (Plan?.Route is not { } route) return;
            var foot = CameraInMap - Vector3.up * IndoorRouteProgress.EyeHeightM;
            Aim(route, Along(route, foot, out _), CameraInMap);
        }

        void StandOn(Vector3[] route, float distance)
        {
            var eye = Sample(route, distance, out _) + Vector3.up * IndoorRouteProgress.EyeHeightM;
            Camera.transform.position = Map.TransformPoint(eye);
            Aim(route, distance, eye);
        }

        // Look 2.5 m ahead, tipped toward the floor so the ribbon fills the lower half (as IndoorRouteGallery).
        void Aim(Vector3[] route, float distance, Vector3 eye)
        {
            var ahead = Sample(route, distance + 2.5f, out var forward);
            var look = ahead + Vector3.up * .55f - eye;
            if (new Vector2(look.x, look.z).sqrMagnitude < .25f) look = forward * 2.5f + Vector3.down * .9f;
            // Face the leg the HUD measures against (ArrowOrigin -> NextTarget), or a corner ahead reads as "Turn left".
            if (Plan is { Route: { } shown, StairProgress: { HasTarget: false } } && Grids.TryGetValue(Plan.Floor, out var grid))
            {
                var progress = IndoorRouteProgress.Hallway(shown, eye, grid);
                var leg = progress.HasTarget ? progress.NextTarget - progress.ArrowOrigin : Vector3.zero;
                if (new Vector2(leg.x, leg.z).sqrMagnitude > .01f)
                    look = new Vector3(leg.x, 0f, leg.z).normalized * 2.5f + Vector3.down * 1.05f;
            }
            Camera.transform.rotation = Quaternion.LookRotation(Map.TransformDirection(look), Map.up);
        }

        /// <summary>Distance along the polyline to the point nearest <paramref name="point"/>.</summary>
        static float Along(Vector3[] route, Vector3 point, out float length)
        {
            length = 0f;
            var best = float.MaxValue;
            var along = 0f;
            for (var i = 0; i + 1 < route.Length; i++)
            {
                var segment = route[i + 1] - route[i];
                var span = segment.magnitude;
                var t = span < 1e-4f ? 0f : Mathf.Clamp01(Vector3.Dot(point - route[i], segment) / (span * span));
                var gap = (route[i] + segment * t - point).sqrMagnitude;
                if (gap < best)
                {
                    best = gap;
                    along = length + span * t;
                }
                length += span;
            }
            return along;
        }

        static Vector3 Sample(Vector3[] route, float distance, out Vector3 forward)
        {
            forward = Vector3.forward;
            for (var i = 0; i + 1 < route.Length; i++)
            {
                var segment = route[i + 1] - route[i];
                var span = segment.magnitude;
                if (span > 1e-4f) forward = new Vector3(segment.x, 0f, segment.z).normalized;
                if (distance <= span || i + 2 == route.Length)
                    return route[i] + segment * (span < 1e-4f ? 0f : Mathf.Clamp01(distance / span));
                distance -= span;
            }
            return route[0];
        }

        object Call(string name, params object[] args) =>
            typeof(IndoorArRunner).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(Runner, args);

        public static T Field<T>(object target, string name) => (T)target.GetType()
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(target);

        static void SetField(object target, string name, object value) => target.GetType()
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(target, value);
    }
}
