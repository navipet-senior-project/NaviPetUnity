using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UI;

namespace IndoorAr
{
    public enum IndoorHudState { Scanning, NotFound, Localized, Straight, Arrived }

    // The agreed visible states, for the editor preview and its screenshots.
    public enum IndoorHudPreview { Scanning, LocationFound, DirectionToRoom, OffScreenDirection, WrongFloor, LocalizationFailure, Arrival, FloorChanged, ChangingFloors, LookAtSigns }

    // LiveDoorHud or the mock supplies this view.
    public sealed class IndoorHudView
    {
        public IndoorHudState State;
        public string Destination;
        public int Floor;
        public int CurrentFloor;
        // Up or Down while pressure is moving.
        public IndoorFloorTrend FloorTrend;
        // The brief "You're on Floor N" banner after the floor changed.
        public bool FloorBanner;
        public float ArrowYaw;
        public bool ScanTooFast;
        public bool LocalizeOnly;
        public bool WrongFloor;
        public string TitleOverride;
        public string DetailOverride;
        // World position the room label floats over; null hides the label.
        public Vector3? LabelAnchor;
        public Transform WorldPin;
        public string PinLabel;
        public float PinScreenHeight;
        // Outdoor guidance reuses this HUD: no floor, and a distance because the walk is long.
        public bool Outdoor;
        public bool FollowingRoute;
        // The ribbon is the guide; the arrow only shows when the walker leaves it or turns away.
        public bool ShowArrow = true;
        public bool RouteBlocked;
        internal Vector3 RouteStart;
        // The waypoint the arrow aims at (-1 for none) and why the route is blocked.
        public int RouteWaypointIndex = -1;
        public IndoorRouteBlockedCause RouteBlockedCause;
        // "stairs" or "elevator": the route on a wrong floor ends there, not at the door.
        public string FloorChange;
        public bool OffRoute;
        public double DistanceM = double.NaN;
    }

    public static class MockIndoorRoute
    {
        public static IndoorHudView Snapshot(IndoorHudPreview preview, int floor, Vector3? labelAnchor = null)
        {
            var view = new IndoorHudView
            {
                Floor = floor,
                Destination = floor == 2 ? "VEC 220" : "VEC 119",
                LabelAnchor = labelAnchor
            };
            switch (preview)
            {
                case IndoorHudPreview.Scanning: view.State = IndoorHudState.Scanning; view.LabelAnchor = null; break;
                case IndoorHudPreview.LocationFound: view.State = IndoorHudState.Localized; view.CurrentFloor = floor; break;
                case IndoorHudPreview.DirectionToRoom: view.State = IndoorHudState.Straight; view.CurrentFloor = floor; break;
                case IndoorHudPreview.OffScreenDirection: view.State = IndoorHudState.Straight; view.ArrowYaw = 70f; view.LabelAnchor = null; view.CurrentFloor = floor; break;
                case IndoorHudPreview.WrongFloor: view.State = IndoorHudState.Straight; view.WrongFloor = true; view.CurrentFloor = floor == 1 ? 2 : 1; break;
                case IndoorHudPreview.LocalizationFailure: view.State = IndoorHudState.NotFound; view.LabelAnchor = null; break;
                case IndoorHudPreview.FloorChanged: view.State = IndoorHudState.Straight; view.CurrentFloor = floor; view.FloorBanner = true; break;
                case IndoorHudPreview.ChangingFloors: view.State = IndoorHudState.Straight; view.WrongFloor = true; view.FloorTrend = IndoorFloorTrend.Up; view.LabelAnchor = null; break;
                case IndoorHudPreview.LookAtSigns: view.State = IndoorHudState.Scanning; view.TitleOverride = LiveDoorHud.LookAtSignsTitle; view.LabelAnchor = null; break;
                default: view.State = IndoorHudState.Arrived; view.CurrentFloor = floor; break;
            }
            return view;
        }
    }

    /// <summary>Renders one supplied view. Does not perform localization or routing.</summary>
    public sealed class IndoorHud : MonoBehaviour
    {
        static readonly Color Navy = new Color32(0, 43, 91, 255);
        static readonly Color Amber = new Color32(245, 166, 35, 255);
        static readonly Color Muted = new Color32(94, 108, 128, 255);
        static readonly Color Soft = new Color32(238, 242, 247, 255);
        static readonly Color White = Color.white;
        static readonly Vector2 Center = new Vector2(.5f, .5f);
        readonly List<Sprite> _sprites = new List<Sprite>();
        Camera _camera;
        Canvas _canvas;
        RectTransform _root;
        Rect _safe;
        Sprite _pill;
        Sprite _card;
        Sprite _arrowSprite;
        Sprite _scrimSprite;
        Sprite _pinSprite;
        Font _font;
        Text _title;
        Text _detail;
        string _chrome;
        RectTransform _arrow;
        RectTransform _lookLeft;
        RectTransform _lookRight;
        RectTransform _pinLabel;
        RectTransform _screenPin;
        Text _pinText;
        IndoorHudView _view;
        IndoorRoutePath _path;
        bool _pathShown;
        IndoorPinMode? _pinMode;
        public Action<string> DiagnosticSink { get; set; }
        public event Action ExitRequested;
        public event Action HereRequested;
        public event Action RetryRequested;
        public event Action DoneRequested;

        public void Initialize(Camera camera)
        {
            _camera = camera;
            _font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            _pill = RoundedSprite(63);
            _card = RoundedSprite(48);
            var canvasObject = new GameObject("HUD Canvas", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
            canvasObject.transform.SetParent(transform, false);
            _canvas = canvasObject.GetComponent<Canvas>();
            // Overlay hit-tests in screen space. A camera-space canvas misses the
            // exit tap once the AR camera stops tracking.
            _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            _canvas.worldCamera = camera;
            var scaler = canvasObject.GetComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1080, 1920);
            scaler.matchWidthOrHeight = 0.5f;
            var safeObject = new GameObject("Safe area", typeof(RectTransform));
            safeObject.transform.SetParent(canvasObject.transform, false);
            _root = Span(safeObject.GetComponent<RectTransform>(), Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            FitSafeArea();
        }

        public void Show(IndoorHudView view, IndoorRoutePath path = null)
        {
            if (_root == null) throw new InvalidOperationException("Initialize HUD first");
            FitSafeArea();
            var chrome = view.State + "|" + view.Destination + "|" + view.Floor + "|" + view.CurrentFloor + "|" + view.FloorTrend + "|" + view.FloorBanner + "|" + view.TitleOverride + "|" + view.DetailOverride + "|" + view.LocalizeOnly + "|" + view.Outdoor + "|" + view.RouteBlocked;
            if (_chrome != chrome)
            {
                Build(view);
                _chrome = chrome;
            }
            _view = view;
            _path = path;
            _pathShown = _path?.RefreshVisibility(_camera) == true;
            Refresh(view);
            if (!Application.isPlaying || !view.LabelAnchor.HasValue) PlacePin(view);
        }

        void OnEnable() => RenderPipelineManager.beginCameraRendering += RefreshForRender;

        void OnDisable() => RenderPipelineManager.beginCameraRendering -= RefreshForRender;

        void RefreshForRender(ScriptableRenderContext context, Camera camera)
        {
            if (camera != _camera || _view == null) return;
            var pathShown = _path?.RefreshVisibility(camera) == true;
            if (pathShown != _pathShown)
            {
                _pathShown = pathShown;
                Refresh(_view);
                Canvas.ForceUpdateCanvases();
            }
            if (_view.LabelAnchor.HasValue) PlacePin(_view);
        }

        // Keeps the room pill, close button and guidance clear of the notch and home indicator.
        void FitSafeArea()
        {
            var safe = Screen.safeArea;
            if (safe == _safe || safe.width <= 0f || safe.height <= 0f || Screen.width <= 0 || Screen.height <= 0) return;
            _safe = safe;
            _root.anchorMin = new Vector2(safe.xMin / Screen.width, safe.yMin / Screen.height);
            _root.anchorMax = new Vector2(safe.xMax / Screen.width, safe.yMax / Screen.height);
        }

        void Build(IndoorHudView view)
        {
            _title = _detail = null;
            _arrow = _lookLeft = _lookRight = _pinLabel = _screenPin = null;
            _pinText = null;
            while (_root.childCount > 0)
            {
                var child = _root.GetChild(0);
                child.SetParent(null);
                RemoveObject(child.gameObject);
            }
            var state = view.State;
            bool card = state == IndoorHudState.NotFound || state == IndoorHudState.Arrived;
            if (!card)
            {
                // Runs past the safe area so the text stays readable down to the screen edge.
                var scrim = Span(Box(_root, "Scrim", ScrimSprite(), Navy), Vector2.zero, new Vector2(1f, 0f), new Vector2(0f, -200f), new Vector2(0f, 560f));
                scrim.GetComponent<Image>().type = Image.Type.Simple;
            }

            // Built before any other button, so it is the first Button under the canvas.
            var exit = At(Box(_root, "Exit", _pill, White), Vector2.one, new Vector2(-40f, -23f), new Vector2(110f, 110f));
            Label(exit, "Exit label", "×", 60, Navy, TextAnchor.MiddleCenter);
            Lift(exit);
            OnTap(exit, () => ExitRequested?.Invoke());
            Pill("Room pill", view.LocalizeOnly ? "Location check" : RoomLine(view), 34,
                new Vector2(0f, 1f), new Vector2(40f, -36f), 84f);
            if (view.CurrentFloor > 0)
            {
                var floor = Pill("Current floor", "Floor " + view.CurrentFloor, 26, new Vector2(0f, 1f), new Vector2(40f, -130f), 54f);
                floor.GetComponent<Image>().color = Navy;
                floor.GetComponentInChildren<Text>().color = White;
            }
            if (view.FloorTrend != IndoorFloorTrend.None)
            {
                var trend = view.FloorTrend == IndoorFloorTrend.Up ? "↑" : "↓";
                Pill("Floor trend", trend + " Changing floors", 26, new Vector2(0f, 1f),
                    new Vector2(40f, view.CurrentFloor > 0 ? -192f : -130f), 54f);
            }
            if (view.FloorBanner && view.CurrentFloor > 0)
                Pill("Floor banner", "You're on Floor " + view.CurrentFloor, 40, new Vector2(.5f, 1f),
                    new Vector2(0f, view.FloorTrend == IndoorFloorTrend.None ? -208f : -258f), 96f);
            if (!view.LocalizeOnly)
            {
                _pinSprite ??= PinSprite();
                _screenPin = At(Box(_root, view.Outdoor ? "Building pin" : "Docked pin", _pinSprite, White),
                    Center, Vector2.zero, Vector2.zero);
                _screenPin.GetComponent<Image>().type = Image.Type.Simple;
                _screenPin.pivot = new Vector2(.5f, 0f);
                _pinLabel = Pill("Pin label", view.Destination, 30, Center, Vector2.zero, 64f);
                _pinText = _pinLabel.GetComponentInChildren<Text>();
                _pinText.resizeTextForBestFit = true;
                _pinText.resizeTextMinSize = 16;
                _pinText.resizeTextMaxSize = 30;
                _pinLabel.pivot = new Vector2(.5f, 0f);
                _pinLabel.gameObject.SetActive(false);
            }
            if (state == IndoorHudState.NotFound) FailureCard(view);
            else if (state == IndoorHudState.Arrived) ArrivalCard(view);
            else Guidance(view);
        }

        void Guidance(IndoorHudView view)
        {
            float right = 56f;
            if (view.State == IndoorHudState.Straight)
            {
                if (!view.RouteBlocked)
                {
                    _arrow = At(Box(_root, "Guide arrow", ArrowSprite(), White), Center, new Vector2(0f, -60f), new Vector2(240f, 240f));
                    _arrow.GetComponent<Image>().type = Image.Type.Simple;
                    _lookLeft = Pill("Look left", "‹  Look this way", 34, new Vector2(0f, .5f), new Vector2(24f, 190f), 84f);
                    _lookRight = Pill("Look right", "Look this way  ›", 34, new Vector2(1f, .5f), new Vector2(-24f, 190f), 84f);
                }
                var here = Pill("Here", "I'm here", 36, new Vector2(1f, 0f), new Vector2(-48f, 72f), 100f);
                OnTap(here, () => HereRequested?.Invoke());
                right = 48f + here.sizeDelta.x + 28f;
            }
            _title = Line("Title", 118f, 64f, 46, White, FontStyle.Bold, right);
            _detail = Line("Detail", 64f, 46f, 30, new Color(1f, 1f, 1f, .9f), FontStyle.Normal, right);
        }

        void FailureCard(IndoorHudView view)
        {
            // Indoors the session retries by itself and × is the only way out; outdoors the user retries the coverage check.
            bool retry = view.Outdoor && string.IsNullOrEmpty(view.TitleOverride);
            var card = Card("Failure card", retry ? 380f : 246f);
            CardLine(card, "Title", TitleText(view), 44f, 60f, 44, Navy, TextAnchor.MiddleLeft, FontStyle.Bold);
            CardLine(card, "Detail", DetailText(view), 112f, 90f, 30, Muted, TextAnchor.UpperLeft, FontStyle.Normal);
            if (!retry) return;
            CardButton(card, "Back", "Back to map", 0f, .5f, Soft, Navy, () => ExitRequested?.Invoke());
            CardButton(card, "Retry", "Try again", .5f, 1f, Navy, White, () => RetryRequested?.Invoke());
        }

        void ArrivalCard(IndoorHudView view)
        {
            var card = Card("Arrival card", 460f);
            var pin = At(Box(card, "Arrival pin", _pill, Amber), new Vector2(.5f, 1f), new Vector2(0f, -44f), new Vector2(84f, 84f));
            At(Box(pin, "Arrival pin core", _pill, White), Center, Vector2.zero, new Vector2(34f, 34f));
            CardLine(card, "Title", TitleText(view), 148f, 64f, 48, Navy, TextAnchor.MiddleCenter, FontStyle.Bold);
            CardLine(card, "Detail", DetailText(view), 218f, 46f, 32, Muted, TextAnchor.MiddleCenter, FontStyle.Normal);
            CardButton(card, "Done", "Done", 0f, 1f, Navy, White, () => DoneRequested?.Invoke());
        }

        static string RoomLine(IndoorHudView view) => view.Outdoor ? view.Destination : view.Destination + " · Floor " + view.Floor;

        /// <summary>Feet under 1000, then miles, like the app's route steps.</summary>
        public static string DistanceLabel(double meters)
        {
            var feet = meters * 3.28084;
            return feet < 1000 ? Mathf.RoundToInt((float)feet) + " ft" : (meters / 1609.344).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " mi";
        }

        string TitleText(IndoorHudView view)
        {
            if (!string.IsNullOrEmpty(view.TitleOverride)) return view.TitleOverride;
            switch (view.State)
            {
                case IndoorHudState.Scanning: return view.Outdoor ? "Finding your position" : view.ScanTooFast ? "Slow down" : "Scanning the hallway";
                case IndoorHudState.NotFound: return view.Outdoor ? "Couldn't check outdoor coverage" : "Couldn't find your position";
                case IndoorHudState.Localized: return "Location found";
                case IndoorHudState.Straight:
                    if (view.FollowingRoute) return RouteTitle(view);
                    if (view.WrongFloor) return view.Destination + " is on Floor " + view.Floor;
                    if (GuidanceCue.FacingWaypoint(view.ArrowYaw)) return view.Destination + " is ahead";
                    float yaw = Mathf.DeltaAngle(0f, view.ArrowYaw);
                    if (Mathf.Abs(yaw) > 135f) return view.Destination + " is behind you";
                    return view.Destination + (yaw > 0f ? " is to your right" : " is to your left");
                default: return "You've arrived";
            }
        }

        // The purple ribbon leads; the arrow is only a reminder when it is out of sight.
        string RouteTitle(IndoorHudView view)
        {
            if (view.OffRoute) return "You're off the route";
            if (!view.ShowArrow) return "Follow the path";
            if (GuidanceCue.FacingWaypoint(view.ArrowYaw)) return "Follow the path";
            float yaw = Mathf.DeltaAngle(0f, view.ArrowYaw);
            if (Mathf.Abs(yaw) > 135f) return "Turn around";
            return yaw > 0f ? "Turn right" : "Turn left";
        }

        static string DetailText(IndoorHudView view)
        {
            if (!string.IsNullOrEmpty(view.DetailOverride)) return view.DetailOverride;
            switch (view.State)
            {
                case IndoorHudState.Scanning: return view.Outdoor ? "Point the camera at the buildings around you" : view.ScanTooFast ? "Move your phone more slowly" : "Move your phone slowly across the hallway";
                case IndoorHudState.NotFound: return view.Outdoor ? "Check your connection and try again." : "Point at a room sign";
                case IndoorHudState.Localized: return view.LocalizeOnly ? "Your location was found" : (view.FollowingRoute ? "Route to " : "Direction to ") + view.Destination + " is ready";
                case IndoorHudState.Straight:
                    if (view.Outdoor)
                    {
                        var distance = double.IsNaN(view.DistanceM) ? "" : DistanceLabel(view.DistanceM) + " · ";
                        if (view.OffRoute) return distance + "Walk back to the route";
                        return distance + (view.FollowingRoute ? view.Destination : "Direction only, not a route");
                    }
                    if (view.WrongFloor)
                        return view.FloorChange == null ? "You are on a different floor"
                            : "Next: take the " + view.FloorChange + " to Floor " + view.Floor;
                    if (view.FollowingRoute)
                    {
                        if (view.OffRoute) return "Walk back to the path";
                        if (view.ShowArrow && !GuidanceCue.FacingWaypoint(view.ArrowYaw))
                            return "Look this way to pick up the path";
                        return "Next: follow the path to " + view.Destination;
                    }
                    return "Arrow points to the room";
                default: return RoomLine(view);
            }
        }

        void Refresh(IndoorHudView view)
        {
            if (_title != null)
            {
                _title.text = TitleText(view);
                _detail.text = DetailText(view);
            }
            var routeMode = view.FollowingRoute && !view.Outdoor;
            var arrowShown = routeMode ? view.ShowArrow : !_pathShown;
            if (_arrow != null)
            {
                _arrow.gameObject.SetActive(arrowShown);
                _arrow.localEulerAngles = new Vector3(0f, 0f, GuidanceCue.ArrowScreenRotation(view.ArrowYaw));
            }
            if (_lookLeft != null)
            {
                bool facing = GuidanceCue.FacingWaypoint(view.ArrowYaw);
                bool right = Mathf.DeltaAngle(0f, view.ArrowYaw) > 0f;
                bool hint = !routeMode || arrowShown;
                _lookLeft.gameObject.SetActive(hint && !facing && !right);
                _lookRight.gameObject.SetActive(hint && !facing && right);
            }
        }

        void PlacePin(IndoorHudView view)
        {
            if (_pinLabel == null) return;
            var hasAnchor = view.LabelAnchor.HasValue && _camera != null;
            _pinLabel.gameObject.SetActive(hasAnchor);
            if (!hasAnchor)
            {
                _pinMode = null;
                _screenPin.gameObject.SetActive(false);
                if (view.WorldPin != null) view.WorldPin.gameObject.SetActive(false);
                return;
            }

            var rect = _root.rect;
            _pinText.text = view.PinLabel ?? view.Destination;
            var labelHeight = _pinLabel.sizeDelta.y;
            var labelWidth = Mathf.Min(rect.width, _pinText.preferredWidth + labelHeight * .8f);
            const float labelGap = 12f;
            var pinHeight = view.Outdoor ? view.PinScreenHeight * Screen.height / _canvas.scaleFactor : labelHeight;
            var pinWidth = pinHeight * .72f;
            var at = rect.center + Vector2.up * 72f;
            var labelAt = view.Outdoor ? at + Vector2.up * pinHeight : at;
            var pinAngle = 0f;
            var showScreenPin = view.Outdoor;
            if (hasAnchor)
            {
                var anchor = view.WorldPin != null ? view.WorldPin.position : view.LabelAnchor.Value;
                var screen = _camera.WorldToScreenPoint(anchor);
                var viewport = _camera.pixelRect;
                var dock = screen.z <= 0f || !viewport.Contains(screen);
                var clippedDepth = screen.z < _camera.nearClipPlane || screen.z > _camera.farClipPlane;
                showScreenPin |= dock || clippedDepth;
                if (!view.Outdoor)
                {
                    var mode = dock ? IndoorPinMode.Docked : clippedDepth ? IndoorPinMode.Clipped : IndoorPinMode.World;
                    if (_pinMode != mode)
                    {
                        _pinMode = mode;
                        var viewClass = screen.z <= 0f ? IndoorPinViewClass.Behind
                            : dock ? IndoorPinViewClass.OffScreen : IndoorPinViewClass.InView;
                        DiagnosticSink?.Invoke(IndoorArDiagnostics.PinModeLine(mode, Vector3.Distance(anchor, _camera.transform.position), viewClass));
                    }
                }
                if (view.WorldPin != null)
                {
                    view.WorldPin.gameObject.SetActive(!showScreenPin);
                    var facing = anchor - _camera.transform.position;
                    facing.y = 0f;
                    if (!showScreenPin && facing.sqrMagnitude > .0001f)
                        view.WorldPin.rotation = Quaternion.LookRotation(facing);
                }
                var uiCamera = _canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : _canvas.worldCamera;
                Vector2 ToHud(Vector2 point)
                {
                    RectTransformUtility.ScreenPointToLocalPointInRectangle(_root, point, uiCamera, out var local);
                    return local;
                }

                at = ToHud(screen);
                labelAt = view.Outdoor || clippedDepth ? at + Vector2.up * pinHeight
                    : ToHud(_camera.WorldToScreenPoint(view.LabelAnchor.Value));
                if (dock)
                {
                    var behind = screen.z <= 0f;
                    if (screen.z == 0f)
                        screen = _camera.WorldToScreenPoint(anchor + _camera.transform.forward);
                    else if (screen.z < 0f && !_camera.orthographic)
                    {
                        screen.x = 2f * viewport.center.x - screen.x;
                        screen.y = 2f * viewport.center.y - screen.y;
                    }
                    var edge = DockPin(screen, viewport);
                    var edgeAt = ToHud(edge);
                    var dockAngle = Vector2.SignedAngle(Vector2.up, ToHud(viewport.center) - edgeAt);
                    pinAngle = dockAngle;
                    var insetX = Mathf.Min(rect.width * .5f, Mathf.Max(labelWidth, pinWidth) * .5f + 24f);
                    var bottom = Mathf.Min(rect.center.y, rect.yMin + 230f);
                    var top = Mathf.Max(rect.center.y, rect.yMax - 206f - pinHeight - labelHeight - labelGap);
                    var dockedAt = new Vector2(Mathf.Lerp(rect.xMin + insetX, rect.xMax - insetX, Mathf.InverseLerp(viewport.xMin, viewport.xMax, edge.x)),
                        Mathf.Lerp(bottom, top, Mathf.InverseLerp(viewport.yMin, viewport.yMax, edge.y)));
                    var dockedLabel = dockedAt + Vector2.up * pinHeight;
                    if (behind)
                    {
                        at = dockedAt;
                        labelAt = dockedLabel;
                    }
                    else
                    {
                        var overshoot = Mathf.Max(Mathf.Abs(screen.x - edge.x) / Mathf.Max(1f, viewport.width),
                            Mathf.Abs(screen.y - edge.y) / Mathf.Max(1f, viewport.height));
                        var blend = Mathf.SmoothStep(0f, 1f, overshoot / .12f);
                        labelAt = Vector2.Lerp(labelAt + (edgeAt - at), dockedLabel, blend);
                        at = Vector2.Lerp(edgeAt, dockedAt, blend);
                        // Upright at the edge, turning with the blend, unless that upright body would sit above the screen: then flip it inward.
                        var uprightCoreVisible = edgeAt.y + .65f * pinHeight <= rect.yMax;
                        pinAngle = uprightCoreVisible ? dockAngle * blend : dockAngle;
                        // Keep the visible core a few pixels inside the screen at the handoff; the tip moves by the same few pixels.
                        var core = at + (Vector2)(Quaternion.Euler(0f, 0f, pinAngle) * Vector3.up) * (.65f * pinHeight);
                        const float coreMargin = 6f;
                        at += new Vector2(Mathf.Clamp(core.x, rect.xMin + coreMargin, rect.xMax - coreMargin) - core.x,
                            Mathf.Clamp(core.y, rect.yMin + coreMargin, rect.yMax - coreMargin) - core.y);
                    }
                }
            }

            labelAt.y += labelGap;
            var preferredLabel = labelAt;
            var maxLabelY = Mathf.Max(rect.yMin, rect.yMax - labelHeight);
            if (labelAt.y > maxLabelY)
            {
                var belowPin = Mathf.Clamp(at.y - pinHeight - labelHeight - labelGap, rect.yMin, maxLabelY);
                var blend = Mathf.SmoothStep(0f, 1f, (labelAt.y - maxLabelY) / (pinHeight + labelHeight));
                labelAt.y = Mathf.Lerp(maxLabelY, belowPin, blend);
            }
            labelAt.y = Mathf.Max(rect.yMin, labelAt.y);
            labelAt.x = Mathf.Clamp(labelAt.x, rect.xMin + labelWidth * .5f, rect.xMax - labelWidth * .5f);
            var clippedBody = showScreenPin && (at.x - pinWidth * .5f < rect.xMin || at.x + pinWidth * .5f > rect.xMax);
            _pinLabel.GetComponent<Image>().color = clippedBody || labelAt != preferredLabel ? Amber : White;
            _pinLabel.sizeDelta = new Vector2(labelWidth, labelHeight);
            _pinLabel.anchoredPosition = labelAt;
            _screenPin.gameObject.SetActive(showScreenPin);
            _screenPin.sizeDelta = new Vector2(pinWidth, pinHeight);
            _screenPin.anchoredPosition = at;
            _screenPin.localEulerAngles = new Vector3(0f, 0f, pinAngle);
        }

        public static Vector2 DockPin(Vector2 projected, Rect limits)
        {
            var direction = projected - limits.center;
            if (direction.sqrMagnitude < .001f) direction = Vector2.right;
            var x = direction.x == 0f ? float.PositiveInfinity : limits.width * .5f / Mathf.Abs(direction.x);
            var y = direction.y == 0f ? float.PositiveInfinity : limits.height * .5f / Mathf.Abs(direction.y);
            return limits.center + direction * Mathf.Min(x, y);
        }

        // Smooth map or anchor corrections in world space. Camera motion still changes the projection immediately.
        public static Vector3 EasePin(Vector3 position, Vector3 fix, ref Vector3 target, ref Vector3 velocity, float dt)
        {
            if ((fix - target).sqrMagnitude > .02f * .02f) target = fix;
            return dt > 0f ? Vector3.SmoothDamp(position, target, ref velocity, .35f, Mathf.Infinity, dt) : position;
        }

        RectTransform Pill(string name, string text, int fontSize, Vector2 anchor, Vector2 position, float height)
        {
            var pill = Box(_root, name, _pill, White);
            var label = Label(pill, name + " label", text, fontSize, Navy, TextAnchor.MiddleCenter, FontStyle.Bold);
            Lift(pill);
            return At(pill, anchor, position, new Vector2(label.preferredWidth + height * .8f, height));
        }

        Text Line(string name, float bottom, float height, int fontSize, Color color, FontStyle style, float right)
        {
            var line = Label(_root, name, "", fontSize, color, TextAnchor.MiddleLeft, style);
            Span(line.rectTransform, Vector2.zero, new Vector2(1f, 0f), new Vector2(56f, bottom), new Vector2(-right, bottom + height));
            line.resizeTextForBestFit = true;
            line.resizeTextMinSize = fontSize * 2 / 3;
            line.resizeTextMaxSize = fontSize;
            var shadow = line.gameObject.AddComponent<Shadow>();
            shadow.effectColor = new Color(0f, .1f, .22f, .7f);
            shadow.effectDistance = new Vector2(0f, -2f);
            return line;
        }

        RectTransform Card(string name, float height)
        {
            var card = Span(Box(_root, name, _card, White), Vector2.zero, new Vector2(1f, 0f), new Vector2(40f, 48f), new Vector2(-40f, 48f + height));
            Lift(card);
            return card;
        }

        void CardLine(RectTransform card, string name, string text, float top, float height, int fontSize, Color color, TextAnchor alignment, FontStyle style)
        {
            var line = Label(card, name, text, fontSize, color, alignment, style);
            Span(line.rectTransform, new Vector2(0f, 1f), Vector2.one, new Vector2(48f, -top - height), new Vector2(-48f, -top));
        }

        void CardButton(RectTransform card, string name, string text, float from, float to, Color color, Color ink, Action action)
        {
            var button = Span(Box(card, name, _pill, color), new Vector2(from, 0f), new Vector2(to, 0f),
                new Vector2(from > 0f ? 10f : 44f, 40f), new Vector2(to < 1f ? -10f : -44f, 144f));
            Label(button, name + " label", text, 36, ink, TextAnchor.MiddleCenter, FontStyle.Bold);
            OnTap(button, action);
        }

        static void OnTap(RectTransform target, Action action)
        {
            target.GetComponent<Image>().raycastTarget = true;
            target.gameObject.AddComponent<Button>().onClick.AddListener(() => action());
        }

        // White controls sit on a live camera image, often a white wall.
        static void Lift(RectTransform target)
        {
            var shadow = target.gameObject.AddComponent<Shadow>();
            shadow.effectColor = new Color(0f, .17f, .36f, .3f);
            shadow.effectDistance = new Vector2(0f, -5f);
        }

        static RectTransform At(RectTransform rect, Vector2 anchor, Vector2 position, Vector2 size)
        {
            rect.anchorMin = rect.anchorMax = rect.pivot = anchor;
            rect.anchoredPosition = position;
            rect.sizeDelta = size;
            return rect;
        }

        static RectTransform Span(RectTransform rect, Vector2 anchorMin, Vector2 anchorMax, Vector2 offsetMin, Vector2 offsetMax)
        {
            rect.anchorMin = anchorMin;
            rect.anchorMax = anchorMax;
            rect.offsetMin = offsetMin;
            rect.offsetMax = offsetMax;
            return rect;
        }

        RectTransform Box(Transform parent, string name, Sprite sprite, Color color)
        {
            var obj = new GameObject(name, typeof(RectTransform), typeof(Image));
            obj.transform.SetParent(parent, false);
            var image = obj.GetComponent<Image>(); image.sprite = sprite; image.type = Image.Type.Sliced; image.color = color; image.raycastTarget = false;
            return obj.GetComponent<RectTransform>();
        }

        Text Label(Transform parent, string name, string text, int fontSize, Color color, TextAnchor alignment, FontStyle style = FontStyle.Normal)
        {
            _font.RequestCharactersInTexture(text, fontSize, style);
            var obj = new GameObject(name, typeof(RectTransform), typeof(Text)); obj.transform.SetParent(parent, false);
            Span(obj.GetComponent<RectTransform>(), Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero);
            var label = obj.GetComponent<Text>(); label.font = _font; label.text = text; label.fontSize = fontSize; label.color = color; label.alignment = alignment; label.fontStyle = style; label.resizeTextForBestFit = false; label.raycastTarget = false;
            return label;
        }

        Sprite Keep(Sprite sprite)
        {
            _sprites.Add(sprite);
            return sprite;
        }

        // A sliced circle: corners shrink to fit, so one sprite serves pills and round buttons.
        Sprite RoundedSprite(int radius)
        {
            const int size = 128; var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
                {
                    float dx = Mathf.Max(radius - x, 0, x - (size - 1 - radius));
                    float dy = Mathf.Max(radius - y, 0, y - (size - 1 - radius));
                    texture.SetPixel(x, y, new Color(1, 1, 1, Mathf.Clamp01(radius + .5f - Mathf.Sqrt(dx * dx + dy * dy))));
                }
            texture.Apply(); return Keep(Sprite.Create(texture, new Rect(0, 0, size, size), Center, 100, 0, SpriteMeshType.FullRect, new Vector4(radius, radius, radius, radius)));
        }

        Sprite PinSprite()
        {
            const int width = 184;
            const int height = 256;
            const float radius = .33f;
            const float center = .65f;
            const float tip = .02f;
            var tangentY = center - radius * radius / (center - tip);
            var tangentX = Mathf.Sqrt(radius * radius - (tangentY - center) * (tangentY - center));
            var slope = tangentX / (tangentY - tip);
            var sideNormal = Mathf.Sqrt(1f + slope * slope);
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    var px = (x + .5f - width * .5f) / height;
                    var py = (y + .5f) / height;
                    var fromCenter = new Vector2(px, py - center).magnitude;
                    var edge = py >= tangentY ? radius - fromCenter
                        : (slope * (py - tip) - Mathf.Abs(px)) / sideNormal;
                    var fill = Color.Lerp(Navy, Amber, Mathf.Clamp01((edge - .017f) * height));
                    fill = Color.Lerp(fill, White, Mathf.Clamp01((.12f - fromCenter) * height));
                    fill.a = Mathf.Clamp01(edge * height + .5f);
                    texture.SetPixel(x, y, fill);
                }
            texture.Apply();
            return Keep(Sprite.Create(texture, new Rect(0, 0, width, height), Center));
        }

        Sprite ScrimSprite()
        {
            if (_scrimSprite != null) return _scrimSprite;
            const int size = 64; var texture = new Texture2D(1, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
            for (int y = 0; y < size; y++)
                texture.SetPixel(0, y, new Color(1, 1, 1, .78f * Mathf.Pow(1f - y / (size - 1f), 1.5f)));
            texture.Apply(); return _scrimSprite = Keep(Sprite.Create(texture, new Rect(0, 0, 1, size), Center, 100));
        }

        // White arrow, navy outline, pointing up at yaw 0.
        Sprite ArrowSprite()
        {
            if (_arrowSprite != null) return _arrowSprite;
            const int size = 192;
            const float round = .05f, outline = .045f, soft = 1f / size;
            var shape = new[]
            {
                new Vector2(.5f, .9f), new Vector2(.84f, .52f), new Vector2(.62f, .52f), new Vector2(.62f, .12f),
                new Vector2(.38f, .12f), new Vector2(.38f, .52f), new Vector2(.16f, .52f)
            };
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float distance = SignedDistance(shape, new Vector2((x + .5f) / size, (y + .5f) / size)) - round;
                    var color = Color.Lerp(Navy, White, Mathf.Clamp01(.5f - (distance + outline) / soft));
                    color.a = Mathf.Clamp01(.5f - distance / soft);
                    pixels[y * size + x] = color;
                }
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            texture.SetPixels32(pixels);
            texture.Apply();
            return _arrowSprite = Keep(Sprite.Create(texture, new Rect(0, 0, size, size), Center, 100));
        }

        // Negative inside the polygon.
        static float SignedDistance(Vector2[] shape, Vector2 point)
        {
            float nearest = float.MaxValue;
            bool inside = false;
            for (int i = 0, j = shape.Length - 1; i < shape.Length; j = i++)
            {
                Vector2 a = shape[i], edge = shape[j] - a, offset = point - a;
                nearest = Mathf.Min(nearest, (offset - edge * Mathf.Clamp01(Vector2.Dot(offset, edge) / edge.sqrMagnitude)).sqrMagnitude);
                if ((a.y > point.y) != (shape[j].y > point.y) && point.x < a.x + edge.x * offset.y / edge.y) inside = !inside;
            }
            return inside ? -Mathf.Sqrt(nearest) : Mathf.Sqrt(nearest);
        }

        void OnDestroy()
        {
            foreach (var sprite in _sprites) { RemoveObject(sprite.texture); RemoveObject(sprite); }
        }
        static void RemoveObject(UnityEngine.Object obj) { if (Application.isPlaying) Destroy(obj); else DestroyImmediate(obj); }
    }
}
