using System;
using UnityEngine;

namespace IndoorAr
{
    /// <summary>Two walk-grid legs for one elevator, with the exit gated on a hinted fix.</summary>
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
            var prefix = "VECelev" + from;
            var landings = IndoorRoomIdentityMatcher.FloorConnectors(directory, to);
            var bestLength = float.PositiveInfinity;
            foreach (var (id, type, marker) in IndoorRoomIdentityMatcher.FloorConnectors(directory, from))
            {
                if (type != "elevator" || id == null || !id.StartsWith(prefix, StringComparison.Ordinal)
                    || id.Length != prefix.Length + 1 || id[^1] is not ('A' or 'B')) continue;
                var landingId = "VECelev" + to + id[^1];
                var landing = landings.Find(c => c.Type == "elevator" && c.Id == landingId);
                if (landing.Id == null || !entryGrid.TryRoute(start, marker, out var approach)) continue;
                var length = IndoorWalkGrid.LengthM(approach);
                // Route starts and ends at the walkable cells outside the elevator doors.
                if (length >= bestLength || !exitGrid.TryApproach(landing.PositionInMap, out var outside)
                    || !exitGrid.TryRoute(outside, destination, out var exit)
                    || !exitGrid.TryNextWaypoint(exit, outside, LiveDoorHud.RouteLookAheadM, out _)) continue;
                bestLength = length;
                leg = new IndoorElevatorLeg(from, to, marker, landing.PositionInMap, approach, exit);
            }
            return leg != null;
        }

        public bool ConfirmExit(int hintedFloor, int poseFloor)
        {
            if (!AwaitingExit || hintedFloor != To || poseFloor != To) return false;
            _exitConfirmed = true;
            return true;
        }

        public Vector3[] PathForFloor(int floor) =>
            AwaitingExit ? (floor == From ? Approach : null) : (floor == To ? _exit : null);
    }
}
