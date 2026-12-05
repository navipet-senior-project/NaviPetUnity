using UnityEngine;

namespace IndoorAr
{
    /// <summary>
    /// On-device floor estimate. Trust order, highest first: a confirmed sign (until a settled pressure change of
    /// MoveHpa or MaxAnchorAgeS), then the barometer storey offset from the last anchor (a sign or a provisional pose
    /// fix), then the caller's own pose height. A lower source never overrides a higher one.
    /// Pure C# so EditMode tests can drive it; times are seconds on the pressure clock.
    /// </summary>
    public sealed class IndoorFloorFusion
    {
        /// <summary>Hint radius around a directory sign: a sign is readable from a few metres, plus map error.</summary>
        public const int SignHintRadiusM = 15;
        /// <summary>Floors the building has; hints outside this range are never sent.</summary>
        public const int MinFloor = 1;
        public const int MaxFloor = 5;

        // Floor the barometer anchor belongs to: the last sign, or a provisional pose fix; 0 when none.
        int _anchorFloor;
        int _signFloor;
        Vector3? _signPosition;
        double _signAtS;
        bool _signExpired;
        bool _landingNeedsAnchor;

        public IndoorFloorBarometer Barometer { get; } = new IndoorFloorBarometer();
        /// <summary>Floor of the last confirmed sign, valid or not.</summary>
        public int SignFloor => _signFloor;
        /// <summary>True while the floor comes from an unhinted pose fix that no sign has confirmed yet.</summary>
        public bool Provisional { get; private set; }
        /// <summary>True while the sign-ranked floor comes from an "I'm on Floor X" tap, not a read sign.</summary>
        public bool UserFloor { get; private set; }
        internal bool LandingFix { get; private set; }

        /// <summary>
        /// A confirmed sign. Confirms or corrects a provisional floor and anchors the barometer here (keeping a good
        /// baseline when the same floor is re-read while unsettled).
        /// </summary>
        public void OnSign(int floor, Vector3? positionInMap, double nowS)
        {
            if (floor is < MinFloor or > MaxFloor) return;
            Barometer.Anchor(nowS, keepIfUnsettled: SignValid(nowS) && _signFloor == floor);
            _signFloor = floor;
            _signPosition = positionInMap;
            _signAtS = nowS;
            _signExpired = false;
            _landingNeedsAnchor = false;
            _anchorFloor = floor;
            Provisional = false;
            UserFloor = false;
            LandingFix = false;
        }

        /// <summary>An "I'm on Floor X" tap: a fresh fix ranked like a sign, with no position.</summary>
        public void OnUserFloor(int floor, double nowS)
        {
            OnSign(floor, null, nowS);
            UserFloor = floor is >= MinFloor and <= MaxFloor;
        }

        internal void OnConnectorLanding(int floor, Vector3 positionInMap, double nowS)
        {
            OnSign(floor, positionInMap, nowS);
            LandingFix = true;
            _landingNeedsAnchor = !Barometer.HasAnchor;
        }

        public void OnPressure(float hpa, double capturedAtS, double nowS)
        {
            Barometer.Sample(hpa, capturedAtS);
            var valid = SignValid(nowS); // latch expiry now, so a later return to the old level cannot revive the sign
            if (!_landingNeedsAnchor || !valid) return;
            Barometer.Anchor(nowS);
            _landingNeedsAnchor = !Barometer.HasAnchor;
        }

        /// <summary>
        /// Floor of an accepted pose. Becomes the provisional anchor only when nothing better is held; retried each
        /// call until pressure is settled enough to anchor.
        /// </summary>
        public void OnPoseFix(int floor, double nowS)
        {
            if (floor is < MinFloor or > MaxFloor || SignValid(nowS) || Barometer.HasFreshAnchor(nowS)) return;
            _anchorFloor = floor;
            Provisional = true;
            Barometer.Anchor(nowS);
        }

        public bool SignValid(double nowS)
        {
            if (_signFloor <= 0 || _signExpired) return false;
            if (nowS - _signAtS > IndoorFloorBarometer.MaxAnchorAgeS
                || Barometer.Status(nowS) == IndoorBarometerStatus.Moved) _signExpired = true;
            return !_signExpired;
        }

        public IndoorFloorTrend Trend(double nowS) => Barometer.Trend(nowS);

        /// <summary>Best floor from sign or barometer, 0 when neither knows (mid-travel, no anchor, or too old).</summary>
        public int Floor(double nowS) => SignValid(nowS) ? _signFloor : SettledBarometerFloor(nowS);

        /// <summary>Floor from settled pressure relative to the anchor, or 0 without a usable reading.</summary>
        internal int SettledBarometerFloor(double nowS) =>
            Barometer.TryChange(nowS, out var delta) ? FloorFromPressureChange(delta, settled: true) : 0;

        internal int ConnectorBarometerFloor(double nowS)
        {
            if (Barometer.TryChange(nowS, out var delta)) return FloorFromPressureChange(delta, settled: true);
            return Barometer.TryRecentChange(nowS, out delta) ? FloorFromPressureChange(delta, settled: false) : 0;
        }

        int FloorFromPressureChange(double delta, bool settled)
        {
            if (_anchorFloor <= 0) return 0;
            if (settled && Mathf.Abs((float)delta) < IndoorFloorBarometer.MoveHpa) return _anchorFloor;
            if (!IndoorFloorBarometer.TryStoreyOffset(delta, out var offset)) return 0;
            var floor = _anchorFloor + offset;
            return floor is >= MinFloor and <= MaxFloor ? floor : 0;
        }

        /// <summary>A pose on another floor than the fused one is rejected.</summary>
        public bool Contradicts(int poseFloor, double nowS)
        {
            var floor = Floor(nowS);
            return floor > 0 && poseFloor != floor;
        }

        /// <summary>Hint for the next MultiSet request: a floor in 1-5, plus the sign position while the sign is valid.</summary>
        public bool TryHint(double nowS, out int floor, out Vector3? positionInMap)
        {
            floor = Floor(nowS);
            positionInMap = floor > 0 && SignValid(nowS) ? _signPosition : null;
            return floor is >= MinFloor and <= MaxFloor;
        }
    }
}
