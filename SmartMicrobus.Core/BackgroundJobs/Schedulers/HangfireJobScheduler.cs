using Hangfire;
using SmartMicrobus.Core.BackgroundJobs.Interfaces;
using SmartMicrobus.Core.BackgroundJobs.Jobs;
using SmartMicrobus.Core.ServiceContracts.Driver;

namespace SmartMicrobus.Core.BackgroundJobs.Schedulers
{
    public class HangfireJobScheduler : IJobScheduler
    {
        public const string ResetDailyQueueJobId = "ResetDailyQueueAsync";
        public const string ReconcileTripSchedulesJobId = "ReconcileTripSchedulesAsync";

        public void RegisterJobs()
        {
            RecurringJob.AddOrUpdate<ResetDailyQueueJob>(
                ResetDailyQueueJobId,
                job => job.ExecuteAsync(null),
                "0 0 * * *",
                new RecurringJobOptions
                {
                    TimeZone = TimeZoneInfo.FindSystemTimeZoneById("Africa/Cairo")
                });

            RecurringJob.AddOrUpdate<ITripService>(
                ReconcileTripSchedulesJobId,
                tripService => tripService.ReconcileTripSchedulesAsync(),
                "*/5 * * * *",
                new RecurringJobOptions
                {
                    TimeZone = TimeZoneInfo.Utc
                });
        }
    }
}
