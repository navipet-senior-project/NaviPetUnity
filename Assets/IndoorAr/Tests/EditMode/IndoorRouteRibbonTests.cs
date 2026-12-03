using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace IndoorAr.Tests
{
    public class IndoorRouteRibbonTests
    {
        static IndoorWalkGrid CornerGrid(params string[] rows) => new IndoorWalkGrid(new IndoorWalkFloor
        {
            cell = 1f, width = rows[0].Length, height = rows.Length, rows = rows,
        });

        [Test]
        public void CornerRadiusShrinksUntilItFitsTheWalkGrid()
        {
            var grid = CornerGrid("110000", "110000", "110000", "110000", "111111", "111111");
            var foot = grid.CenterOf(1, 2);
            var corner = grid.CenterOf(1, 4);
            var after = grid.CenterOf(4, 4);

            var radius = IndoorRouteRibbon.FitRadius(foot, corner, after, grid, IndoorRoutePath.WidthM);

            Assert.That(radius, Is.GreaterThan(0f).And.LessThan(IndoorRouteRibbon.RadiusM),
                "the widest fillet bulges into a wall, so a smaller one is used");
            var arc = IndoorRouteRibbon.Fillet(foot, corner, after, radius);
            Assert.IsNotNull(arc);
            Assert.IsTrue(arc.All(grid.IsWalkableAt));
        }

        [TestCase(100f)]
        [TestCase(120f)]
        [TestCase(135f)]
        public void WideTurnBendsEvenWithoutAWalkGrid(float turnDegrees)
        {
            var corner = Vector3.zero;
            var before = corner - Vector3.forward * 2f;
            var after = corner + Quaternion.Euler(0f, turnDegrees, 0f) * Vector3.forward * 2f;

            var radius = IndoorRouteRibbon.FitRadius(before, corner, after, null, IndoorRoutePath.WidthM);

            Assert.That(radius, Is.GreaterThan(0f), "a wide turn still gets a bend without a grid");
            Assert.IsNotNull(IndoorRouteRibbon.Fillet(before, corner, after, radius),
                "the fitted radius fits both legs");
        }
    }
}
