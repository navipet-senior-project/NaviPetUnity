using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace IndoorAr
{
    [Flags]
    public enum IndoorSignLabel
    {
        None = 0,
        Prefix = 1,
        Suffix = 2,
        PrefixAndSuffix = Prefix | Suffix
    }

    /// <summary>A labeled VEC room gives its floor even when absent from the directory.</summary>
    public static class IndoorSignFloor
    {
        // Horizontal spacing keeps the prefix on the same OCR line. Numeric groups joined by '-' or '.' are ignored.
        static readonly Regex RoomLabel = new Regex(
            @"(?<!\w|[0-9][-.])(?:" +
            @"(?<prefix>VEC)[ \t]*-?[ \t]*(?<number>[0-9]{3})(?<suffix>[A-Z])?|" +
            @"(?<number>[0-9]{3})(?<suffix>[A-Z]))(?!\w|[-.][0-9])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public static bool TryFloor(string number, out int floor)
        {
            floor = 0;
            if (number is not { Length: 3 } || !int.TryParse(number, out var n) || n < 101 || n > 599) return false;
            floor = n / 100;
            return true;
        }

        internal static IEnumerable<(string Room, int Floor, IndoorSignLabel Label)> ReadRooms(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) yield break;
            foreach (Match match in RoomLabel.Matches(text))
            {
                var number = match.Groups["number"].Value;
                if (!TryFloor(number, out var floor)) continue;
                var suffix = match.Groups["suffix"];
                var label = match.Groups["prefix"].Success ? IndoorSignLabel.Prefix : IndoorSignLabel.None;
                if (suffix.Success) label |= IndoorSignLabel.Suffix;
                yield return (number + suffix.Value, floor, label);
            }
        }

        public static bool TryFrameFloor(string text, out int floor) => TryFrameFloor(text, out floor, out _);

        /// <summary>The floor all labeled rooms agree on and the label types seen in the frame.</summary>
        public static bool TryFrameFloor(string text, out int floor, out IndoorSignLabel label)
        {
            floor = 0;
            label = IndoorSignLabel.None;
            var conflict = false;
            foreach (var room in ReadRooms(text))
            {
                label |= room.Label;
                conflict |= floor != 0 && room.Floor != floor;
                floor = room.Floor;
            }
            if (conflict) floor = 0;
            return floor != 0;
        }
    }
}
