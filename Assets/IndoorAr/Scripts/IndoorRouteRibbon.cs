using System.Collections.Generic;
using UnityEngine;

namespace IndoorAr
{
    /// <summary>Geometry for the hallway ribbon: a rounded turn that fits the walk grid, and one strip mesh along it.</summary>
    internal static class IndoorRouteRibbon
    {
        /// <summary>Widest turn radius the ribbon tries. A metre reads as a bend, not a cut corner.</summary>
        public const float RadiusM = 1f;
        // Tighter than this and the bend reads as a break, so a sharp corner is drawn instead.
        const float MinRadiusM = .15f;
        // Each retry keeps most of the radius; the corner falls back to sharp once nothing fits.
        const float Shrink = .7f;
        // Eight steps keep a one-metre bend smooth at arm's length without doubling the vertex count.
        const int ArcSteps = 8;
        // A hairpin corner cannot widen the strip past about three times its width.
        const float MinMiter = .35f;

        /// <summary>Radius that fits the corner on the walk grid, or 0 when the corner has to stay sharp.</summary>
        public static float FitRadius(Vector3 before, Vector3 corner, Vector3 after, IndoorWalkGrid grid, float width)
        {
            var shortest = Mathf.Min((corner - before).magnitude, (after - corner).magnitude);
            var radius = Mathf.Min(RadiusM, shortest * .5f);
            // Shrink until the arc fits both legs; the grid, when present, only adds a clearance check.
            for (; radius >= MinRadiusM; radius *= Shrink)
            {
                var arc = Fillet(before, corner, after, radius);
                if (arc != null && (grid == null || Clear(grid, arc, width))) return radius;
            }
            return 0f;
        }

        /// <summary>Points from the tangent on the incoming leg to the tangent on the outgoing leg, or null when it cannot bend.</summary>
        public static Vector3[] Fillet(Vector3 before, Vector3 corner, Vector3 after, float radius)
        {
            var incoming = corner - before;
            var outgoing = after - corner;
            if (radius <= 0f || incoming.sqrMagnitude < 1e-6f || outgoing.sqrMagnitude < 1e-6f) return null;
            var enter = incoming.normalized;
            var leave = outgoing.normalized;
            var angle = Vector3.Angle(enter, leave) * Mathf.Deg2Rad;
            if (angle < 1e-2f || angle > Mathf.PI - 1e-2f) return null;
            var tangent = radius * Mathf.Tan(angle * .5f);
            // A fillet longer than half of either leg would swallow the shared control point.
            if (tangent > incoming.magnitude * .5f || tangent > outgoing.magnitude * .5f) return null;

            var axis = Vector3.Cross(enter, leave).normalized;
            var start = corner - enter * tangent;
            var center = start + Vector3.Cross(axis, enter) * radius;
            var offset = start - center;
            var points = new Vector3[ArcSteps + 1];
            for (var i = 0; i <= ArcSteps; i++)
                points[i] = center + Quaternion.AngleAxis(angle * Mathf.Rad2Deg * i / ArcSteps, axis) * offset;
            return points;
        }

        /// <summary>Builds one strip along the centreline. The chevron run is continuous, so no two chevrons overlap.</summary>
        public static void BuildStrip(Mesh mesh, IReadOnlyList<Vector3> center, float width, float tileM,
            out Vector3[] left, out Vector3[] right)
        {
            var count = center.Count;
            left = new Vector3[count];
            right = new Vector3[count];
            var total = 0f;
            for (var i = 1; i < count; i++) total += Vector3.Distance(center[i - 1], center[i]);
            var tiles = Mathf.Max(1, Mathf.RoundToInt(total / tileM));
            var vertices = new Vector3[count * 2];
            var uv = new Vector2[count * 2];
            var colors = new Color[count * 2];
            var triangles = new int[(count - 1) * 6];
            var along = 0f;
            for (var i = 0; i < count; i++)
            {
                var side = Side(center, i);
                var half = width * .5f * Miter(center, i);
                left[i] = center[i] - side * half;
                right[i] = center[i] + side * half;
                vertices[i] = left[i];
                vertices[count * 2 - 1 - i] = right[i];
                if (i > 0) along += Vector3.Distance(center[i - 1], center[i]);
                var v = tiles * (total > 0f ? along / total : 0f);
                uv[i] = new Vector2(0f, v);
                uv[count * 2 - 1 - i] = new Vector2(1f, v);
            }
            for (var i = 0; i < colors.Length; i++) colors[i] = Color.white;
            for (var i = 0; i < count - 1; i++)
            {
                var leftHere = i;
                var leftNext = i + 1;
                var rightHere = count * 2 - 1 - i;
                var rightNext = count * 2 - 2 - i;
                var triangle = i * 6;
                triangles[triangle] = leftHere;
                triangles[triangle + 1] = leftNext;
                triangles[triangle + 2] = rightHere;
                triangles[triangle + 3] = rightHere;
                triangles[triangle + 4] = leftNext;
                triangles[triangle + 5] = rightNext;
            }
            mesh.Clear();
            mesh.vertices = vertices;
            mesh.uv = uv;
            mesh.colors = colors;
            mesh.triangles = triangles;
            mesh.RecalculateBounds();
        }

        /// <summary>True when every segment of the line fits the walk grid at this width.</summary>
        internal static bool Clear(IndoorWalkGrid grid, IReadOnlyList<Vector3> line, float width)
        {
            for (var i = 1; i < line.Count; i++)
                if (!grid.IsRibbonClear(line[i - 1], line[i], width)) return false;
            return true;
        }

        // Width stays level over a climbing stair ribbon.
        static Vector3 Side(IReadOnlyList<Vector3> points, int i)
        {
            var forward = i == 0 ? points[1] - points[0]
                : i == points.Count - 1 ? points[i] - points[i - 1]
                : points[i + 1] - points[i - 1];
            forward.y = 0f;
            return forward.sqrMagnitude < 1e-8f ? Vector3.right : Vector3.Cross(Vector3.up, forward.normalized);
        }

        // 1/cos(half the turn), clamped so a hairpin corner cannot explode the strip width.
        static float Miter(IReadOnlyList<Vector3> points, int i)
        {
            if (i == 0 || i == points.Count - 1) return 1f;
            var before = points[i] - points[i - 1];
            var after = points[i + 1] - points[i];
            before.y = after.y = 0f;
            if (before.sqrMagnitude < 1e-8f || after.sqrMagnitude < 1e-8f) return 1f;
            var cosine = Vector3.Dot(before.normalized, after.normalized);
            return 1f / Mathf.Max(MinMiter, Mathf.Sqrt(Mathf.Max(0f, (1f + cosine) * .5f)));
        }
    }
}
