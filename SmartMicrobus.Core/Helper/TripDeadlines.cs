namespace SmartMicrobus.Core.Helper
{
    public static class TripDeadlines
    {
        public const double MinBusSpeedKmPerHour = 30;
        public const string OverdueStage = "Overdue";
        public const string ReminderStage = "Reminder";
        public const string ExpiredStage = "Expired";

        public static readonly TimeSpan MinimumGracePeriod = TimeSpan.FromHours(2);
        public static readonly TimeSpan ReminderDelay = TimeSpan.FromMinutes(30);

        public static bool TryCalculate(
            double distanceKm,
            DateTimeOffset startedAt,
            out DateTimeOffset expectedEndAt,
            out DateTimeOffset expiresAt)
        {
            expectedEndAt = default;
            expiresAt = default;

            if (!double.IsFinite(distanceKm) || distanceKm < 0)
                return false;

            var startedUtc = startedAt.ToUniversalTime();
            var remaining = DateTimeOffset.MaxValue - startedUtc;
            var estimatedHours = distanceKm / MinBusSpeedKmPerHour;
            if (estimatedHours >= remaining.TotalHours)
                return false;

            var expectedDuration = TimeSpan.FromHours(estimatedHours);
            if (expectedDuration < TimeSpan.Zero || expectedDuration > remaining)
                return false;

            var calculatedExpectedEndAt = startedUtc.Add(expectedDuration);
            var grace = expectedDuration > MinimumGracePeriod ? expectedDuration : MinimumGracePeriod;
            if (grace > DateTimeOffset.MaxValue - calculatedExpectedEndAt)
                return false;

            expectedEndAt = calculatedExpectedEndAt;
            expiresAt = calculatedExpectedEndAt.Add(grace);
            return true;
        }

    }
}
