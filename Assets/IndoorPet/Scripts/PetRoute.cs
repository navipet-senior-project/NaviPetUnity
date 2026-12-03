using UnityEngine;

namespace IndoorPet
{
    public static class PetRoute
    {
        public static Vector3 SwimAhead(Vector3[] points, Transform mapSpace, Vector3 feet,
            out Vector3 heading, out bool atEnd)
        {
            Vector3 World(int index) => mapSpace == null ? points[index] : mapSpace.TransformPoint(points[index]);
            var foot = World(0);
            var leg = 1;
            var nearest = float.PositiveInfinity;
            var start = foot;
            for (var i = 1; i < points.Length; i++)
            {
                var end = World(i);
                var segment = end - start;
                var lengthSquared = segment.sqrMagnitude;
                if (lengthSquared > 1e-6f)
                {
                    var candidate = start + segment * Mathf.Clamp01(Vector3.Dot(feet - start, segment) / lengthSquared);
                    var distance = (candidate - feet).sqrMagnitude;
                    if (distance <= nearest)
                    {
                        foot = candidate;
                        leg = i;
                        nearest = distance;
                    }
                }
                start = end;
            }

            const float lead = 2.4f;
            var remaining = lead;
            heading = Vector3.zero;
            start = foot;
            for (var i = leg; i < points.Length; i++)
            {
                var end = World(i);
                var segment = end - start;
                var length = segment.magnitude;
                var direction = World(i) - World(i - 1);
                if (direction.sqrMagnitude > 1e-6f) heading = direction.normalized;
                if (remaining < length)
                {
                    var point = start + segment * (remaining / length);
                    if (length - remaining < .6f && i + 1 < points.Length)
                    {
                        var turn = World(i + 1) - end;
                        if (turn.sqrMagnitude > 1e-6f) heading = turn.normalized;
                    }
                    atEnd = false;
                    return point + Vector3.up * .7f;
                }
                remaining -= length;
                start = end;
            }

            atEnd = lead - remaining < .3f;
            return start + Vector3.up * .7f;
        }
    }
}
