using NUnit.Framework;

namespace IndoorAr.Tests
{
    public class IndoorPathVisibilityTests
    {
        [Test]
        public void PathVisibilityHoldsHalfASecondInBothDirections()
        {
            var visibility = new IndoorPathVisibility();
            Assert.IsFalse(visibility.Update(false, 1f), "the first sample counts at once");
            Assert.IsFalse(visibility.Update(true, .3f));
            Assert.IsTrue(visibility.Update(true, .21f), "visible after the hold");
            Assert.IsTrue(visibility.Update(false, .49f));
            Assert.IsFalse(visibility.Update(false, .02f), "hidden after the hold");
            // A short reversal restarts the hold instead of accumulating across it.
            Assert.IsFalse(visibility.Update(true, .3f));
            Assert.IsFalse(visibility.Update(false, .1f));
            Assert.IsFalse(visibility.Update(true, .2f));
            Assert.IsFalse(visibility.Update(false, 0f), "a short reversal leaves the settled state hidden");
            visibility.Reset();
            Assert.IsTrue(visibility.Update(true, 0f), "a reset seeds the next sample at once");
        }
    }
}
