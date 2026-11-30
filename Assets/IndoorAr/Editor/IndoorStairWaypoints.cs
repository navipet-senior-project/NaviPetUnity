using System.IO;
using UnityEditor;
using UnityEngine;

namespace IndoorAr.Editor
{
    static class IndoorStairWaypoints
    {
        const string OutputPath = "Assets/IndoorAr/Resources/IndoorStairs.json";

        // MapSet metres. Hand-picked through the centres of the scanned treads and landings.
        // A runs along X, except for the F1 entrance turn. B runs along Z.
        static readonly Vector3 A1 = new(27.125f, -2.00f, 20.625f);
        static readonly Vector3 A2 = new(25.875f, 2.08f, 21.875f);
        static readonly Vector3 A3 = new(26.875f, 5.85f, 20.375f);
        static readonly Vector3 A4 = new(26.625f, 9.97f, 20.625f);
        static readonly Vector3 A5 = new(26.625f, 14.30f, 21.125f);
        static readonly Vector3 B1 = new(-27.625f, -2.00f, 22.625f);
        static readonly Vector3 B2 = new(-27.375f, 2.08f, 22.625f);
        static readonly Vector3 B3 = new(-27.625f, 6.03f, 22.875f);
        static readonly Vector3 B4 = new(-27.625f, 10.02f, 22.875f);
        static readonly Vector3 B5 = new(-27.875f, 14.30f, 22.875f);

        static readonly IndoorStairsLeg.Data Survey = new()
        {
            spans = new[]
            {
                // floor 1 + 2.glb
                Span("A", 1, A1, new(27.125f, -2.00f, 17.125f), new(27.625f, -2.00f, 17.125f),
                    new(30.625f, -.50f, 17.125f), new(31.00f, -.50f, 17.125f), new(31.00f, -.50f, 18.625f),
                    new(30.625f, -.50f, 18.625f), new(26.375f, 2.08f, 18.625f), new(25.875f, 2.08f, 18.625f), A2),
                // floor 3 + 4.glb, lower flight also visible in floor 2 + 5.glb
                Span("A", 2, A2, new(27.625f, 2.08f, 21.875f), new(31.125f, 3.96f, 21.875f),
                    new(31.50f, 3.96f, 21.875f), new(31.50f, 3.96f, 19.625f), new(31.00f, 3.96f, 19.625f),
                    new(27.625f, 5.85f, 19.625f), new(26.875f, 5.85f, 19.625f), A3),
                // floor 3 + 4.glb
                Span("A", 3, A3, new(27.25f, 5.85f, 21.125f), new(27.875f, 5.85f, 21.125f),
                    new(31.125f, 7.91f, 21.125f), new(31.50f, 7.91f, 21.125f), new(31.50f, 7.91f, 19.375f),
                    new(31.00f, 7.91f, 19.375f), new(27.625f, 9.97f, 19.375f), new(26.65f, 9.97f, 19.375f), A4),
                // floor 2 + 5.glb
                Span("A", 4, A4, new(27.125f, 9.97f, 21.625f), new(27.75f, 9.97f, 21.625f),
                    new(31.125f, 12.23f, 21.625f), new(31.50f, 12.23f, 21.625f), new(31.50f, 12.23f, 19.875f),
                    new(31.00f, 12.23f, 19.875f), new(27.625f, 14.30f, 19.875f), new(27.125f, 14.30f, 20.375f), A5),
                // floor 1 + 2.glb
                Span("B", 1, B1, new(-27.875f, -2.00f, 21.375f), new(-27.875f, .10f, 17.00f),
                    new(-27.875f, .10f, 16.375f), new(-26.375f, .10f, 16.375f), new(-26.375f, .10f, 16.75f),
                    new(-26.375f, 2.08f, 20.625f), new(-26.375f, 2.08f, 21.625f), new(-27.375f, 2.08f, 21.625f), B2),
                // floor 2 + 5.glb
                Span("B", 2, B2, new(-27.875f, 2.08f, 20.875f), new(-27.875f, 4.10f, 17.375f),
                    new(-27.875f, 4.10f, 16.50f), new(-26.50f, 4.10f, 16.50f), new(-26.50f, 4.10f, 17.125f),
                    new(-26.50f, 6.03f, 20.75f), new(-26.50f, 6.03f, 21.625f), new(-27.625f, 6.03f, 21.625f), B3),
                // floor 3 + 4.glb
                Span("B", 3, B3, new(-27.875f, 6.03f, 20.625f), new(-27.875f, 8.00f, 17.375f),
                    new(-27.875f, 8.00f, 16.50f), new(-26.625f, 8.00f, 16.50f), new(-26.625f, 8.00f, 17.125f),
                    new(-26.625f, 10.02f, 20.75f), new(-26.625f, 10.02f, 21.625f), new(-27.625f, 10.02f, 21.625f), B4),
                // floor 2 + 5.glb
                Span("B", 4, B4, new(-27.875f, 10.02f, 21.125f), new(-27.875f, 12.30f, 17.375f),
                    new(-27.875f, 12.30f, 16.50f), new(-26.50f, 12.30f, 16.50f), new(-26.50f, 12.30f, 17.125f),
                    new(-26.50f, 14.30f, 20.875f), new(-26.50f, 14.30f, 21.625f), new(-27.875f, 14.30f, 21.625f), B5),
            },
        };

        static IndoorStairsLeg.Span Span(string stairwell, int lowerFloor, params Vector3[] points) =>
            new() { stairwell = stairwell, lowerFloor = lowerFloor, points = points };

        [MenuItem("Indoor AR/Export Stair Waypoints")]
        public static void Export()
        {
            File.WriteAllText(OutputPath, JsonUtility.ToJson(Survey, true) + "\n");
            AssetDatabase.ImportAsset(OutputPath);
        }
    }
}
