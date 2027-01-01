using SmartMicrobus.Core.Helper;
using Xunit;

namespace SmartMicrobus.Tests;

public sealed class TripDeadlineTests
{
    [Theory]
    [InlineData(15, 30, 150)]
    [InlineData(30, 60, 180)]
    [InlineData(60, 120, 240)]
    [InlineData(90, 180, 360)]
    [InlineData(150, 300, 600)]
    public void GraceIsAtLeastTwoHoursAndScalesWithLongRoutes(double km, int eta, int cutoff)
    {
        var departure = new DateTimeOffset(2026, 12, 30, 23, 30, 0, TimeSpan.FromHours(2));
        Assert.True(TripDeadlines.TryCalculate(km, departure, out var expected, out var expires));
        Assert.Equal(departure.AddMinutes(eta), expected);
        Assert.Equal(departure.AddMinutes(cutoff), expires);
        Assert.Equal(TimeSpan.Zero, expires.Offset);
    }

    [Fact]
    public void InvalidDistanceOrUnrepresentableExpiryIsRejected()
    {
        foreach (var km in new[] { double.NaN, double.MaxValue, double.PositiveInfinity, -1d })
            Assert.False(TripDeadlines.TryCalculate(km, DateTimeOffset.UnixEpoch, out _, out _));
        Assert.False(TripDeadlines.TryCalculate(15, DateTimeOffset.MaxValue.AddHours(-2), out _, out _));
    }
}
