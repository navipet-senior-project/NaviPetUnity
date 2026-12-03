using NUnit.Framework;
using UnityEngine;

namespace IndoorPet
{
    public sealed class PetRouteTests
    {
        static readonly Vector3[] Route = { Vector3.zero, new Vector3(0, 0, 3), new Vector3(4, 0, 3) };

        [Test]
        public void SwimsFromProjectedFootAroundTheCornerInWorldSpace()
        {
            var map = new GameObject("Map space");
            try
            {
                map.transform.SetPositionAndRotation(new Vector3(10, 4, 9), Quaternion.Euler(0, 90, 0));
                var foot = new Vector3(11.5f, 4, 8.8f);

                var point = PetRoute.SwimAhead(Route, map.transform, foot, out var heading, out var atEnd);

                Assert.That(Vector3.Distance(point, new Vector3(13, 4.7f, 8.1f)), Is.LessThan(.001f));
                Assert.That(Vector3.Distance(heading, Vector3.back), Is.LessThan(.001f));
                Assert.That(atEnd, Is.False);
            }
            finally
            {
                Object.DestroyImmediate(map);
            }
        }

        [Test]
        public void ClampsToEndOfLeg()
        {
            var point = PetRoute.SwimAhead(Route, null, new Vector3(3.9f, 0, 3), out _, out var atEnd);

            Assert.That(Vector3.Distance(point, new Vector3(4, .7f, 3)), Is.LessThan(.001f));
            Assert.That(atEnd, Is.True);
        }
    }
}
