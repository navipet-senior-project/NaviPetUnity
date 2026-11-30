using System.Text.RegularExpressions;

namespace IndoorAr
{
    /// <summary>
    /// Floor from room-sign text: every VEC room number is 3 digits whose first digit is the floor, so any sign
    /// gives the floor, in the directory or not. A frame whose numbers name two floors is ignored, never a guess.
    /// </summary>
    public static class IndoorSignFloor
    {
        // A lone 3-digit group. Groups joined to other digits by '-' or '.' or wrapped in '(' ')' are phone numbers
        // ("(562) 985-4111"), not rooms.
        static readonly Regex Number = new Regex(@"(?<![0-9(]|[0-9][-.])[0-9]{3}(?![0-9)]|[-.][0-9])",
            RegexOptions.CultureInvariant);

        public static bool TryFloor(string number, out int floor)
        {
            floor = 0;
            if (number is not { Length: 3 } || !int.TryParse(number, out var n) || n < 101 || n > 599) return false;
            floor = n / 100;
            return true;
        }

        /// <summary>The one floor every room number in the frame agrees on; false when there is none or they disagree.</summary>
        public static bool TryFrameFloor(string text, out int floor)
        {
            floor = 0;
            if (string.IsNullOrWhiteSpace(text)) return false;
            foreach (Match number in Number.Matches(text))
            {
                if (!TryFloor(number.Value, out var candidate)) continue;
                if (floor != 0 && candidate != floor)
                {
                    floor = 0;
                    return false;
                }
                floor = candidate;
            }
            return floor != 0;
        }
    }
}
