using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;

namespace IndoorAr
{
    // Preview only: no position or destination here represents a live user.
    public sealed class IndoorHudMockPreview : MonoBehaviour
    {
        public Camera previewCamera;
        public Transform pin;
        public IndoorHudPreview state = IndoorHudPreview.Scanning;
        [Range(1, 2)] public int floor = 1;
        IndoorHud _hud;
        IndoorPinMotion _pinMotion;
        IndoorHudPreview _previousState;
        int _previousFloor;

        void Start()
        {
            _hud = gameObject.AddComponent<IndoorHud>();
            _hud.Initialize(previewCamera);
            _hud.ExitRequested += () => Destroy(gameObject);
            if (EventSystem.current == null)
                new GameObject("Preview EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
            _pinMotion = pin == null ? null : pin.GetComponent<IndoorPinMotion>();
            Refresh();
        }
        void Update()
        {
            if (pin != null && (_pinMotion == null || _pinMotion.transform != pin))
                _pinMotion = pin.GetComponent<IndoorPinMotion>();
            if (_pinMotion != null) _pinMotion.Apply(Time.unscaledTime);
            if (state != _previousState || floor != _previousFloor) Refresh();
        }
        void Refresh()
        {
            var view = MockIndoorRoute.Snapshot(state, floor, pin == null ? (Vector3?)null : IndoorArRunner.PinLabelAnchor(pin));
            view.WorldPin = pin;
            _hud.Show(view);
            _previousState = state; _previousFloor = floor;
        }
    }
}
