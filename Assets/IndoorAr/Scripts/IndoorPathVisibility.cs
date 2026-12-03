using UnityEngine;

namespace IndoorAr
{
    /// <summary>
    /// Settles the ribbon's on-screen visibility before the guide arrow follows it, so a ribbon that clips
    /// the screen edge for a frame does not make the arrow flicker.
    /// </summary>
    internal struct IndoorPathVisibility
    {
        /// <summary>Seconds a new visibility state must hold before the arrow follows it.</summary>
        public const float HoldS = .5f;

        bool _seeded;
        bool _visible;
        float _heldS;

        public bool Visible => _visible;

        /// <summary>Feeds one frame of raw visibility and returns the settled value. The first sample counts at once.</summary>
        public bool Update(bool visible, float deltaSeconds)
        {
            if (!_seeded)
            {
                _seeded = true;
                _visible = visible;
                return _visible;
            }
            if (visible == _visible)
            {
                _heldS = 0f;
                return _visible;
            }
            _heldS += Mathf.Max(0f, deltaSeconds);
            if (_heldS < HoldS) return _visible;
            _visible = visible;
            _heldS = 0f;
            return _visible;
        }

        /// <summary>Forgets the settled state, so the next sample seeds it without a hold.</summary>
        public void Reset()
        {
            _seeded = false;
            _visible = false;
            _heldS = 0f;
        }
    }
}
