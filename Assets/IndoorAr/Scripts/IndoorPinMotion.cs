using UnityEngine;

namespace IndoorAr
{
    // The destination pin's bob and sway. Both are pure functions of time so the
    // animation is deterministic and can be tested without a scene.
    public sealed class IndoorPinMotion : MonoBehaviour
    {
        public const float BobMeters = .1f;
        public const float SwayDegrees = 15f;
        public const float PeriodSeconds = 1f;

        const float Tau = Mathf.PI * 2f;

        Transform[] _parts;
        Vector3[] _basePositions;
        Quaternion[] _baseRotations;

        // 0 at the lowest point, BobMeters at the top, one full cycle per period.
        public static float BobOffset(float seconds) =>
            BobMeters * .5f * (1f - Mathf.Cos(Tau * seconds / PeriodSeconds));

        public static float SwayYaw(float seconds) =>
            SwayDegrees * Mathf.Sin(Tau * seconds / PeriodSeconds);

        // Records where each part sits at rest. Call once after the pin is built.
        public void Bind()
        {
            var count = transform.childCount;
            _parts = new Transform[count];
            _basePositions = new Vector3[count];
            _baseRotations = new Quaternion[count];
            for (var i = 0; i < count; i++)
            {
                var part = transform.GetChild(i);
                _parts[i] = part;
                _basePositions[i] = part.localPosition;
                _baseRotations[i] = part.localRotation;
            }
        }

        // Layered on top of the pin root's eased position, which stays untouched.
        public void Apply(float seconds)
        {
            if (_parts == null || _parts.Length != transform.childCount) Bind();
            var bob = Vector3.up * BobOffset(seconds);
            var sway = Quaternion.Euler(0f, SwayYaw(seconds), 0f);
            for (var i = 0; i < _parts.Length; i++)
            {
                _parts[i].localPosition = sway * _basePositions[i] + bob;
                _parts[i].localRotation = sway * _baseRotations[i];
            }
        }
    }
}
