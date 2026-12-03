using IndoorAr;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

namespace IndoorPet
{
    public sealed class IndoorPetBuddy : MonoBehaviour
    {
        const float WorldScale = .081f;
        const float DockScale = .037f;
        IndoorPetBrain _brain = new();
        IndoorHud _hud;
        IndoorHudView _view;
        IndoorRoutePath _path;
        Camera _camera;
        SharkModel _shark;
        PetBubble _bubble;
        PetOutput _output;
        float _dock;
        float _glanceAt;
        float _glanceUntil;
        bool _awaitingSwitch;
        bool _placed;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Register()
        {
            SceneManager.sceneLoaded -= AddBuddy;
            SceneManager.sceneLoaded += AddBuddy;
            for (var i = 0; i < SceneManager.sceneCount; i++)
                AddBuddy(SceneManager.GetSceneAt(i), LoadSceneMode.Additive);
        }

        static void AddBuddy(Scene scene, LoadSceneMode mode)
        {
            if (!scene.isLoaded) return;
            var hasRunner = false;
            foreach (var root in scene.GetRootGameObjects())
            {
                if (root.GetComponentInChildren<IndoorPetBuddy>(true) != null) return;
                hasRunner |= root.GetComponentInChildren<IndoorArRunner>(true) != null;
            }
            if (!hasRunner) return;
            var buddy = new GameObject("Indoor Pet");
            SceneManager.MoveGameObjectToScene(buddy, scene);
            buddy.AddComponent<IndoorPetBuddy>();
        }

        void AttachHud()
        {
            foreach (var hud in FindObjectsByType<IndoorHud>(FindObjectsSortMode.None))
            {
                if (hud.gameObject.scene != gameObject.scene || !hud.isActiveAndEnabled) continue;
                _hud = hud;
                _hud.Shown += OnShown;
                var canvas = _hud.GetComponentInChildren<Canvas>();
                _camera = canvas != null && canvas.worldCamera != null ? canvas.worldCamera : Camera.main;
                break;
            }
        }

        void DetachHud()
        {
            if (_hud != null)
            {
                _hud.Shown -= OnShown;
                _hud.ArrowHidden = false;
            }
            _hud = null;
            _view = null;
            _path = null;
            _camera = null;
            _brain = new IndoorPetBrain();
            _output = default;
            _awaitingSwitch = false;
            SetVisible(false);
        }

        void OnDisable() => DetachHud();

        void OnShown(IndoorHudView view, IndoorRoutePath path)
        {
            var connector = view.FloorChange;
            var changed = _view?.FloorChange != null && connector != _view.FloorChange;
            // This snapshot acknowledges a pick or reports a switch made through the HUD pill.
            if (connector != null && (changed || _awaitingSwitch) && connector != _output.ConnectorChoice)
            {
                if (_output.ConnectorChoice == null) _brain.Choose(connector);
                else _brain.SwitchConnector();
            }
            // Frames without a shown connector say nothing about the switch; wait for one that does.
            if (connector != null) _awaitingSwitch = false;
            _view = view;
            _path = path;
        }

        void LateUpdate()
        {
            if (_hud == null || !_hud.isActiveAndEnabled)
            {
                if (_view != null || _hud != null) DetachHud();
                AttachHud();
            }
            if (_view == null || _view.Outdoor || _camera == null)
            {
                if (_hud != null) _hud.ArrowHidden = false;
                SetVisible(false);
                return;
            }

            EnsurePresentation();
            SetVisible(true);
            _hud.ArrowHidden = true;
            var input = MapView(_view);

            var now = Time.unscaledTime;
            var dt = Time.unscaledDeltaTime;
            if (now >= _glanceAt)
            {
                _glanceUntil = now + 1.3f;
                _glanceAt = now + Random.Range(6f, 9f);
            }

            var oldChoice = _output.ConnectorChoice;
            _output = _brain.Step(input, dt);
            PlaceShark(input, now, dt);
            if (PokeHit())
            {
                _brain.Poke();
                _output = _brain.Step(input, 0f);
            }

            if (_output.ConnectorChoice is { } choice && choice != oldChoice && _view.FloorChange != null
                && choice != _view.FloorChange && !_awaitingSwitch)
            {
                _awaitingSwitch = true;
                _hud.RequestSwitchConnector();
            }

            if (!_output.IsQuip && !_output.ShowPick && !string.IsNullOrEmpty(input.Distance))
                _output.BubbleLine = string.IsNullOrEmpty(_output.BubbleLine) ? input.Distance
                    : _output.BubbleLine + " · " + input.Distance;

            _shark.SetMood(_output.IsQuip ? Mood.Idle : _output.Mood);
            if (_output.Reaction != Reaction.None) _shark.React(_output.Reaction);
            _shark.Tick(dt);
            _bubble.Bind(_output);
            var head = _camera.WorldToScreenPoint(_shark.transform.position + Vector3.up * (_shark.transform.localScale.x * 1.65f));
            var docked = _dock > .5f || head.z <= 0f;
            _bubble.Place(head.z > 0f ? (Vector2)head : new Vector2(Screen.width * .5f, 0f),
                docked, BottomClearance(), dt);
        }

        void PlaceShark(PetInput input, float now, float dt)
        {
            var cameraPose = _camera.transform;
            var following = input.Phase == Phase.Guiding && _view.FollowingRoute
                && _view.RoutePoints is { Length: >= 2 } && _path?.Root != null;
            var atEnd = false;
            var heading = Vector3.zero;
            var world = _camera.ViewportToWorldPoint(new Vector3(.5f, .42f, 1.9f));
            if (following)
            {
                var feet = cameraPose.position - Vector3.up * 1.6f;
                world = PetRoute.SwimAhead(_view.RoutePoints, _path.Root.transform.parent, feet, out heading, out atEnd);
            }

            var walking = following && !atEnd && !_output.ShowPick;
            var glance = now < _glanceUntil || _output.IsQuip;
            var towardUser = cameraPose.position - world;
            var worldRotation = Yaw(walking && !glance && !input.TurnAround && heading.sqrMagnitude > .001f
                ? heading : towardUser);
            var screen = _camera.WorldToScreenPoint(world);
            var safe = Screen.safeArea;
            var routeYaw = Mathf.DeltaAngle(0f, _view.ArrowYaw);
            var leadYaw = GuidanceCue.ArrowYawDegrees(cameraPose.forward, cameraPose.position, world);
            var yaw = Mathf.Abs(routeYaw) > 40f ? routeYaw : leadYaw;
            var dock = screen.z < _camera.nearClipPlane || !safe.Contains(screen)
                || input.Phase == Phase.Guiding && Mathf.Abs(yaw) > 40f;
            var side = yaw < -4f ? -1 : 1;
            var lower = BottomClearance() + (_output.ShowPick ? 146f : 54f);
            var dockScreen = new Vector3(safe.center.x + side * safe.width * .23f,
                Mathf.Min(safe.center.y, safe.yMin + lower * _bubble.PixelsPerUnit), 1.45f);
            var dockWorld = _camera.ScreenToWorldPoint(dockScreen);
            var dockRotation = Yaw(cameraPose.position - dockWorld) * Quaternion.Euler(0, glance ? 12f : side * 52f, 0);

            _dock = _placed ? Mathf.Lerp(_dock, dock ? 1f : 0f, 1f - Mathf.Exp(-4f * dt)) : (dock ? 1f : 0f);
            var pose = _shark.transform;
            var rotation = Quaternion.Slerp(worldRotation, dockRotation, _dock);
            pose.SetPositionAndRotation(Vector3.Lerp(world, dockWorld, _dock),
                _placed ? Quaternion.Slerp(pose.rotation, rotation, 1f - Mathf.Exp(-6f * dt)) : rotation);
            pose.localScale = Vector3.one * Mathf.Lerp(WorldScale, DockScale, _dock);
            _placed = true;

            var point = _output.Point;
            if (point == 0 && walking)
            {
                var turn = GuidanceCue.ArrowYawDegrees(cameraPose.forward, world, world + heading);
                if (Mathf.Abs(turn) > 20f) point = turn > 0f ? 1 : -1;
            }
            _shark.SetPoint(Vector3.Dot(pose.right, cameraPose.right) >= 0f ? point : -point);
            _shark.SetSwim(walking && _output.Swimming ? 1f : 0f);
        }

        static Quaternion Yaw(Vector3 direction)
        {
            direction.y = 0f;
            return direction.sqrMagnitude > .0001f ? Quaternion.LookRotation(direction) : Quaternion.identity;
        }

        bool PokeHit()
        {
            var pointer = Pointer.current;
            if (pointer == null || !pointer.press.wasPressedThisFrame) return false;
            if (EventSystem.current != null && EventSystem.current.IsPointerOverGameObject()) return false;
            // The shark just moved. A press must hit the visible pose before the next physics step.
            Physics.SyncTransforms();
            var ray = _camera.ScreenPointToRay(pointer.position.ReadValue());
            return _shark.HitCollider.Raycast(ray, out _, _camera.farClipPlane);
        }

        float BottomClearance()
        {
            if (_view.State == IndoorHudState.Arrived) return 532f;
            if (_view.State == IndoorHudState.NotFound) return _view.ShowRetry ? 448f : 314f;
            if (_output.ShowPick || _view.SwitchConnectorLabel != null || _view.ElevatorExitLabel != null) return 316f;
            return 196f;
        }

        void EnsurePresentation()
        {
            if (_shark != null) return;
            var sharkObject = new GameObject("Swim Buddy");
            sharkObject.transform.SetParent(transform, false);
            _shark = sharkObject.AddComponent<SharkModel>();
            _shark.Build();
            var bubbleObject = new GameObject("Pet bubble");
            bubbleObject.transform.SetParent(transform, false);
            _bubble = bubbleObject.AddComponent<PetBubble>();
            _bubble.Build(connector =>
            {
                if (_output.ShowPick && _view?.FloorChange != null && !_view.StepFree) _brain.Choose(connector);
            });
        }

        void SetVisible(bool visible)
        {
            if (_shark != null) _shark.gameObject.SetActive(visible);
            if (_bubble != null) _bubble.gameObject.SetActive(visible);
            if (!visible) _placed = false;
        }

        public static PetInput MapView(IndoorHudView view)
        {
            var phase = view.Outdoor ? Phase.Hidden : view.State switch
            {
                IndoorHudState.Straight => Phase.Guiding,
                IndoorHudState.Arrived => Phase.Arrived,
                _ => Phase.Scanning,
            };
            var yaw = Mathf.DeltaAngle(0f, view.ArrowYaw);
            // Not-following frames drop FloorChange; the floors still tell whether a pick matters.
            var floorChange = view.FloorChange != null || view.WrongFloor
                || view.Floor > 0 && view.CurrentFloor > 0 && view.Floor != view.CurrentFloor;
            return new PetInput
            {
                Phase = phase,
                Title = view.Title,
                Detail = view.Detail,
                Distance = phase == Phase.Guiding && double.IsFinite(view.DistanceM)
                    ? IndoorHudText.DistanceLabel(view.DistanceM) : null,
                TurnSide = Mathf.Abs(yaw) > 20f ? (yaw > 0f ? 1 : -1) : 0,
                TurnAround = Mathf.Abs(yaw) > 120f,
                OffRoute = view.OffRoute,
                NearDestination = view.DistanceM <= (floorChange ? .3 : 5),
                FloorChangeNeeded = floorChange,
                DestinationRoom = view.Destination,
                DestinationAbove = view.Floor > view.CurrentFloor,
                StairsM = view.StairsApproachM,
                ElevatorM = view.ElevatorApproachM,
                StepFree = view.StepFree,
            };
        }
    }
}
