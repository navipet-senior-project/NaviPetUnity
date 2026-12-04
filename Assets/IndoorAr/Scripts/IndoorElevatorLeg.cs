using UnityEngine;

namespace IndoorAr
{
    /// <summary>Two walk-grid legs connected by an elevator ride, with the exit gated on a hinted fix.</summary>
    public sealed class IndoorElevatorLeg
    {
        readonly Vector3[] _exit;
        bool _exitConfirmed;

        IndoorElevatorLeg(int from, int to, Vector3 entryMarker, Vector3 exitMarker, Vector3[] approach, Vector3[] exit)
        {
            From = from;
            To = to;
            EntryMarker = entryMarker;
            ExitMarker = exitMarker;
            Approach = approach;
            _exit = exit;
        }

        public int From { get; }
        public int To { get; }
        public Vector3 EntryMarker { get; }
        public Vector3 ExitMarker { get; }
        public Vector3[] Approach { get; }
        public bool AwaitingExit => !_exitConfirmed;

        public static bool TryPlan(string directory, int from, int to, Vector3 start, Vector3 destination,
            IndoorWalkGrid entryGrid, IndoorWalkGrid exitGrid, out IndoorElevatorLeg leg)
        {
            leg = null;
            if (from == to || entryGrid == null || exitGrid == null) return false;
            var entryId = "VECelev" + from;
            var exitId = "VECelev" + to;
            var entry = IndoorRoomIdentityMatcher.FloorConnectors(directory, from)
                .Find(c => c.Type == "elevator" && c.Id == entryId);
            var landing = IndoorRoomIdentityMatcher.FloorConnectors(directory, to)
                .Find(c => c.Type == "elevator" && c.Id == exitId);
            if (entry.Id == null || landing.Id == null
                || !entryGrid.TryCentredRoute(start, entry.PositionInMap, out var approach)
                || !exitGrid.TryApproach(landing.PositionInMap, out var exitStart)
                || !exitGrid.TryCentredRoute(exitStart, destination, out var exit)
                || !exitGrid.TryNextWaypoint(exit, exitStart, LiveDoorHud.RouteLookAheadM, out _)) return false;

            leg = new IndoorElevatorLeg(from, to, entry.PositionInMap, landing.PositionInMap, approach, exit);
            return true;
        }

        public bool ConfirmExit(int hintedFloor, int poseFloor)
        {
            if (!AwaitingExit || hintedFloor != To || poseFloor != To) return false;
            _exitConfirmed = true;
            return true;
        }

        /// <summary>The user said they are on the destination floor: no pose floor needed.</summary>
        public void ConfirmExit() => _exitConfirmed = true;

        public Vector3[] PathForFloor(int floor) =>
            AwaitingExit ? (floor == From ? Approach : null) : (floor == To ? _exit : null);
    }
}
