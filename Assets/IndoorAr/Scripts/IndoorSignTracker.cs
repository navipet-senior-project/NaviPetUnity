namespace IndoorAr
{
    /// <summary>
    /// Confidence gate for room-sign OCR. A room is confirmed only after ConfirmReads
    /// frames name it within ReadWindowS of each other; a frame naming two rooms resets the
    /// count. Confirmation is room identity only: it never implies a pose.
    /// </summary>
    public sealed class IndoorSignTracker
    {
        public const int ConfirmReads = 2;
        public const float ReadWindowS = 4f;

        IndoorRoomLandmark _candidate;
        int _hits;
        float _lastHitAt;
        int _floorCandidate;
        int _floorHits;
        float _floorLastHitAt;
        string _lastFloorPlate;

        public IndoorRoomLandmark Confirmed { get; private set; }
        /// <summary>Last floor confirmed by ObserveFloor; 0 before any.</summary>
        public int Floor { get; private set; }

        /// <returns>true when this read confirmed a room different from the previous one.</returns>
        public bool Observe(IndoorRoomMatch match, float nowS)
        {
            if (match == null) return false;
            if (match.Status == IndoorRoomMatchStatus.Ambiguous)
            {
                _candidate = null;
                _hits = 0;
                return false;
            }
            if (match.Status != IndoorRoomMatchStatus.Matched) return false;
            var room = match.Landmark;
            if (_candidate != null && _candidate.Id == room.Id && nowS - _lastHitAt <= ReadWindowS) _hits++;
            else
            {
                _candidate = room;
                _hits = 1;
            }
            _lastHitAt = nowS;
            if (_hits < ConfirmReads || (Confirmed != null && Confirmed.Id == room.Id)) return false;
            Confirmed = room;
            return true;
        }

        /// <summary>
        /// Same gate for the floor alone (see IndoorSignFloor), so a sweep across signs on one floor (512, then 524)
        /// keeps confirming. Floor 0 is a frame without one floor and changes nothing.
        /// </summary>
        /// <returns>true for every read that confirms its floor, so each re-read refreshes the floor evidence.</returns>
        public bool ObserveFloor(int floor, float nowS) => ObserveFloor(floor, nowS, null, out _);

        internal bool ObserveFloor(int floor, float nowS, string plate, out string confirmedPlate)
        {
            confirmedPlate = null;
            if (floor <= 0) return false;
            if (floor == _floorCandidate && nowS - _floorLastHitAt <= ReadWindowS)
            {
                _floorHits++;
                if (_floorHits >= ConfirmReads && plate == _lastFloorPlate) confirmedPlate = plate;
            }
            else
            {
                _floorCandidate = floor;
                _floorHits = 1;
            }
            _floorLastHitAt = nowS;
            _lastFloorPlate = plate;
            if (_floorHits < ConfirmReads) return false;
            Floor = floor;
            return true;
        }

        /// <summary>The confirmed room's sign was read again within the window.</summary>
        public bool InView(float nowS) =>
            Confirmed != null && _candidate != null && _candidate.Id == Confirmed.Id
            && _hits >= ConfirmReads && nowS - _lastHitAt <= ReadWindowS;
    }
}
