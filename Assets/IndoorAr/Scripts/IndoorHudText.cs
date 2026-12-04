using UnityEngine;

namespace IndoorAr
{
    public static class IndoorHudText
    {
        public const float TurnAroundDegrees = 135f;

        public static void Apply(IndoorHudView view, string title = null, string detail = null,
            bool floorBanner = false, bool slowScan = false, int? stairLandingFloor = null)
        {
            view.Title = string.IsNullOrEmpty(title) ? TitleText(view, slowScan) : title;
            view.Detail = string.IsNullOrEmpty(detail) ? DetailText(view, slowScan) : detail;
            view.RoomText = view.LocalizeOnly ? "Location check" : RoomLine(view);
            view.FloorTrendText = stairLandingFloor is { } landing ? StairsHint(landing, view.Floor) : view.FloorTrend switch
            {
                IndoorFloorTrend.Up => "Moving up",
                IndoorFloorTrend.Down => "Moving down",
                _ => null,
            };
            view.CurrentFloorText = view.CurrentFloor > 0 && (stairLandingFloor.HasValue || view.FloorTrendText == null)
                ? CurrentFloorLine(view.CurrentFloor) : null;
            view.FloorBannerText = floorBanner ? view.CurrentFloorText : null;
        }

        /// <summary>The one wording for the user's own floor: "You're on the 3rd floor".</summary>
        public static string CurrentFloorLine(int floor) => "You're on the " + Ordinal(floor) + " floor";

        static string StairsHint(int landingFloor, int destinationFloor)
        {
            if (landingFloor <= 0 || destinationFloor <= 0 || landingFloor == destinationFloor) return null;
            var direction = landingFloor < destinationFloor ? "Keep going up" : "Go back down";
            return $"{direction} to the {Ordinal(destinationFloor)} floor";
        }

        internal static string WrongElevatorFloorLine(int currentFloor, int targetFloor) =>
            $"This is the {Ordinal(currentFloor)} floor. Take the elevator to the {Ordinal(targetFloor)} floor.";

        static string Ordinal(int n) => n + (n % 100 / 10 == 1 ? "th" : (n % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" });

        static string RoomLine(IndoorHudView view) => view.Outdoor ? view.Destination : view.Destination + " · Floor " + view.Floor;

        /// <summary>Feet under 1000, then miles, like the app's route steps.</summary>
        public static string DistanceLabel(double meters)
        {
            var feet = meters * 3.28084;
            return feet < 1000 ? Mathf.RoundToInt((float)feet) + " ft" : (meters / 1609.344).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " mi";
        }

        static string TitleText(IndoorHudView view, bool slowScan)
        {
            switch (view.State)
            {
                case IndoorHudState.Scanning: return view.Outdoor ? "Finding your position" : slowScan ? "Slow down" : "Scanning the hallway";
                case IndoorHudState.NotFound: return view.Outdoor ? "Couldn't check outdoor coverage" : "Couldn't find your position";
                case IndoorHudState.Localized: return "Location found";
                case IndoorHudState.Straight:
                    if (view.FollowingRoute) return RouteTitle(view);
                    if (view.WrongFloor) return view.Destination + " is on Floor " + view.Floor;
                    if (GuidanceCue.FacingWaypoint(view.ArrowYaw)) return view.Destination + " is ahead";
                    float yaw = Mathf.DeltaAngle(0f, view.ArrowYaw);
                    if (Mathf.Abs(yaw) > TurnAroundDegrees) return view.Destination + " is behind you";
                    return view.Destination + (yaw > 0f ? " is to your right" : " is to your left");
                default: return "You've arrived";
            }
        }

        // The aqua shimmer ribbon leads, with an arrow when the ribbon is out of sight.
        static string RouteTitle(IndoorHudView view)
        {
            if (view.OffRoute) return "You're off the route";
            if (!view.ShowArrow || GuidanceCue.FacingWaypoint(view.ArrowYaw)) return "Follow the path";
            float yaw = Mathf.DeltaAngle(0f, view.ArrowYaw);
            if (Mathf.Abs(yaw) > TurnAroundDegrees) return "Turn around";
            return yaw > 0f ? "Turn right" : "Turn left";
        }

        static string DetailText(IndoorHudView view, bool slowScan)
        {
            switch (view.State)
            {
                case IndoorHudState.Scanning: return view.Outdoor ? "Point the camera at the buildings around you" : slowScan ? "Move your phone more slowly" : "Move your phone slowly across the hallway";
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
    }
}
