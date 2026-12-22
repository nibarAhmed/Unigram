using Telegram.VirtualBuffer.Core;
using Xunit;

namespace Telegram.VirtualBuffer.Tests
{
    public sealed class UserActivityTests
    {
        [Theory]
        [InlineData(false, 1_000u, 301_000u, 5, true)]
        [InlineData(false, 1_000u, 301_001u, 5, false)]
        [InlineData(false, 1_000u, 301_001u, 10, true)]
        [InlineData(true, 1_000u, 1_000u, 5, false)]
        [InlineData(false, null, 1_000u, 5, false)]
        [InlineData(false, uint.MaxValue - 999, 299_000u, 5, true)]
        [InlineData(false, uint.MaxValue - 999, 299_001u, 5, false)]
        public void IsActive_FollowsLockIdleTimeAndTickWrap(bool isLocked, uint? lastInputTick, uint nowTick, int idleMinutes, bool expected)
        {
            Assert.Equal(expected, UserActivity.IsActive(isLocked, lastInputTick, nowTick, idleMinutes));
        }
    }
}
