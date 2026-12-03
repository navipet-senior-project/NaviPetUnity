using System;

namespace IndoorAr
{
    [Flags]
    public enum IndoorSignLabel
    {
        None = 0,
        Vec = 1,
        Room = 2,
        Plate = 4 // bare number alone on a line, as VEC door plates print it
    }

    /// <summary>A labeled VEC room gives its floor even when absent from the directory.</summary>
    public static class IndoorSignFloor
    {
        public static bool TryFloor(string number, out int floor)
        {
            floor = 0;
            if (number is not { Length: 3 } || !int.TryParse(number, out var n) || n < 101 || n > 599) return false;
            floor = n / 100;
            return true;
        }

        public static bool TryFrameFloor(string text, out int floor) => TryFrameFloor(text, out floor, out _);

        /// <summary>The floor all labeled rooms agree on and the label types seen in the frame.</summary>
        public static bool TryFrameFloor(string text, out int floor, out IndoorSignLabel label) =>
            TryFrameFloor(text, out floor, out label, out _);

        // Return a plate identity only when the frame names a single room number.
        internal static bool TryFrameFloor(string text, out int floor, out IndoorSignLabel label, out string plate)
        {
            floor = 0;
            label = IndoorSignLabel.None;
            plate = null;
            var conflict = false;
            foreach (var room in IndoorRoomIdentityMatcher.ReadSignLabels(text))
            {
                if (!TryFloor(room.Number, out var roomFloor)) continue;
                label |= room.Label;
                conflict |= floor != 0 && roomFloor != floor;
                if (floor == 0) plate = room.Number;
                else if (plate != room.Number) plate = null;
                floor = roomFloor;
            }
            if (conflict) floor = 0;
            return floor != 0;
        }
    }
}
