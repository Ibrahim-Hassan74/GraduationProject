using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.DTO.Common;
using SmartMicrobus.Core.DTO.Route;
using SmartMicrobus.Core.Enums;
using SmartMicrobus.Core.ServiceContracts.Drivers;
using SmartMicrobus.Core.ServiceContracts.Route;
using Xunit;
using static SmartMicrobus.SqlTests.TransitScenario;

namespace SmartMicrobus.SqlTests;

[Collection(nameof(SqlServerFixture))]
public sealed class QueueTests(SqlServerFixture server)
{
    private const string Wave1 = "20260621120645_FixRelationBetweenManagerAndStation";

    [Fact]
    public async Task TiedLegacyPositionsRequireExplicitResolutionAndValidGapsKeepTheirOrder()
    {
        await using var s = new TransitScenario(server);
        var buses = await s.PrepareAsync(3);
        Assert.True((await s.Enter(buses[0])).Success);
        Assert.True((await s.Enter(buses[1])).Success);
        await s.Read(async db =>
        {
            await ClearFixtureOwners(db);
            await db.Database.MigrateAsync(Wave1);
            await db.Database.ExecuteSqlRawAsync("UPDATE dbo.QueueItems SET Position=1");
            var error = await Assert.ThrowsAsync<SqlException>(() => db.Database.MigrateAsync());
            Assert.Equal(51105, error.Number);
            Assert.Equal(2, await db.QueueItems.CountAsync());
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE dbo.QueueItems SET Position=8 WHERE MicrobusId={buses[1].Id}");
            await db.Database.MigrateAsync();
            // Restore the known fixture mapping independently of route direction.
            await db.Microbuses.ExecuteUpdateAsync(set => set.SetProperty(b => b.StationId, s.Origin));
            await db.Drivers.ExecuteUpdateAsync(set => set.SetProperty(d => d.StationId, s.Origin));
            return 0;
        });
        // Re-applying RevocableSessions invalidates every pre-upgrade staff principal.
        Assert.Equal(401, (await s.Enter(buses[2])).StatusCode);
        await s.ReloadGateStaffAsync();
        Assert.True((await s.Enter(buses[2])).Success);
        await AssertQueue(s, buses[2], 3);
        Assert.Equal(3, s.Events.Added.Last().Position);
    }

    [Fact]
    public async Task MigrationRefusesToMoveAnExistingQueueToAnotherStation()
    {
        await using var s = new TransitScenario(server);
        await s.InitializeAsync(Wave1);
        await s.Read(async db =>
        {
            var route = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT Routes (Id, FromStationId, ToStationId, FromAr, FromEn, ToAr, ToEn, Price, DistanceKm)
                VALUES ({route}, {s.Origin}, {s.Destination}, 'A','A','B','B',10,8);
                INSERT Queues (Id, StationId, RouteId) VALUES (NEWID(), {s.Destination}, {route});
                """);
            var error = await Assert.ThrowsAsync<SqlException>(() => db.Database.MigrateAsync());
            Assert.Equal(51101, error.Number);
            Assert.Equal(Wave1, (await db.Database.GetAppliedMigrationsAsync()).Last());
            Assert.Equal(s.Destination, await db.Queues.Select(q => q.StationId).SingleAsync());
            return 0;
        });
    }

    [Fact]
    public async Task MigrationPreservesRoutesAndBackfillsExactlyOnce()
    {
        await using var s = new TransitScenario(server);
        await s.InitializeAsync(Wave1);
        var id = Guid.NewGuid();
        await s.Read(async db =>
        {
            db.Routes.Add(new Route
            {
                Id = id, FromStationId = s.Origin, ToStationId = s.Destination,
                FromAr = "A", FromEn = "A", ToAr = "B", ToEn = "B", Price = 10, DistanceKm = 9
            });
            await db.SaveChangesAsync();
            await db.Database.MigrateAsync();
            var queue = await db.Queues.AsNoTracking().SingleAsync();
            Assert.Equal((s.Origin, id), (queue.StationId, queue.RouteId));
            await db.Database.MigrateAsync(Wave1);
            await db.Database.MigrateAsync();
            Assert.Equal(queue.Id, (await db.Queues.AsNoTracking().SingleAsync()).Id);
            return 0;
        });
    }

    [Fact]
    public async Task DirectedRoutesAreAtomicAndUnusedRoutesCanBeRemoved()
    {
        await using var s = new TransitScenario(server);
        await s.InitializeAsync();
        Assert.False((await s.AddRoute(s.Origin, s.Origin)).Success);
        await s.Read(db => db.Database.ExecuteSqlRawAsync(
            "CREATE TRIGGER RejectQueue ON dbo.Queues AFTER INSERT AS THROW 51000, 'deliberate failure', 1;"));
        try { Assert.False((await s.AddRoute(s.Origin, s.Destination)).Success); }
        catch (DbUpdateException) { /* Expected SQL trigger rejection. */ }
        Assert.Equal(0, await s.Read(db => db.Routes.CountAsync()));
        await s.Read(db => db.Database.ExecuteSqlRawAsync("DROP TRIGGER RejectQueue"));
        var result = await Race(() => s.AddRoute(s.Origin, s.Destination), () => s.AddRoute(s.Origin, s.Destination));
        Assert.Single(result, r => r.Success);
        var forward = await s.Read(db => db.Queues.Include(q => q.Route).SingleAsync());
        Assert.Equal(s.Origin, forward.StationId);
        Assert.Equal(12, forward.Route.Price);
        Assert.True((await s.AddRoute(s.Destination, s.Origin, 17)).Success);
        var reverse = await s.Read(db => db.Queues.Include(q => q.Route).SingleAsync(q => q.StationId == s.Destination));
        Assert.Equal(17, reverse.Route.Price);
        Assert.True((await s.Run<IRoutesService, ApiResponse>(r => r.DeleteRouteAsync(reverse.RouteId, s.Destination))).Success);
        Assert.Equal(forward.Id, await s.Read(db => db.Queues.Select(q => q.Id).SingleAsync()));
    }

    [Fact]
    public async Task ConcurrentScansProduceOneContiguousPublicQueue()
    {
        await using var s = new TransitScenario(server);
        var buses = await s.PrepareAsync(11);
        var scans = await Race(buses.Take(10).Select(bus => (Func<Task<ApiResponse>>)(() => s.Enter(bus))).ToArray());
        Assert.All(scans, response => Assert.True(response.Success, response.Message));
        Assert.Equal(10, s.Events.Added.Count);
        await AssertQueue(s, buses[0], 10);
        var first = await s.Read(db => db.QueueItems.OrderBy(q => q.JoinedAt).FirstAsync());
        var second = buses.First(x => x.DriverId != first.DriverId);
        await s.Read(db => db.QueueItems.Where(q => q.DriverId == first.DriverId)
            .ExecuteUpdateAsync(set => set.SetProperty(q => q.Status, QueueStatus.YourTurn)));
        var joined = await s.Read(db => db.QueueItems.ToDictionaryAsync(q => q.DriverId, q => q.JoinedAt));
        var departing = buses.Single(b => b.DriverId == first.DriverId);
        var results = await Race(() => s.Depart(departing), () => s.Depart(departing),
            () => s.Run<IDriverService, ApiResponse>(d => d.SkipAsync(second.DriverId!.Value)),
            () => s.Run<IDriverService, ApiResponse>(async d =>
            {
                await d.ResetDailyQueueAsync();
                return new ApiResponse { Success = true };
            }));
        Assert.Single(results.Take(2), r => r.Success);
        Assert.True(results[2].Success);
        Assert.Single(s.Events.Removed, id => id == first.DriverId);
        Assert.Single(s.Events.Scheduled);
        Assert.Equal(1, await s.Read(db => db.Trips.CountAsync()));
        var remaining = await s.Read(db => db.QueueItems.Where(q => q.LeftAt == null).ToListAsync());
        Assert.Equal(8, remaining.Count);
        Assert.All(remaining, item => Assert.Equal(joined[item.DriverId], item.JoinedAt));
        Assert.True((await s.Enter(buses[10])).Success);
        Assert.Equal(9, s.Events.Added.Last().Position);
        await AssertQueue(s, buses[10], 9);
        Assert.False((await s.Run<IRoutesService, ApiResponse>(r => r.DeleteRouteAsync(departing.RouteId, s.Origin))).Success);
        Assert.Equal(11, await s.Read(db => db.QueueItems.CountAsync()));
    }

    private static async Task AssertQueue(TransitScenario s, Microbus member, int count)
    {
        var driver = member.DriverId!.Value;
        await s.Run<IDriverService, int>(async service =>
        {
            var list = (await service.GetMyQueueAsync(driver)).Data!.ToList();
            Assert.Equal(Enumerable.Range(1, count), list.Select(item => item.Position));
            var dashboard = (await service.GetDashboardAsync(driver)).Data!.Queue!;
            Assert.Equal(count, dashboard.TotalDrivers);
            Assert.Equal(list.Single(item => item.DriverId == driver).Position, dashboard.Position);
            Assert.Equal(dashboard.Position - 1, dashboard.DriversBefore);
            return 0;
        });
        var response = await s.Run<IRoutesService, ApiResponse>(r => r.GetMicrobusesAtStationAsync(member.RouteId));
        var atStation = Assert.IsType<ApiResponseWithData<List<MicrobusAtStationResponse>>>(response).Data!;
        Assert.Equal(Enumerable.Range(1, count), atStation.Select(item => item.Position));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CrossQueueDuplicatesHaveOneWinner(bool sameDriver)
    {
        await using var s = new TransitScenario(server);
        var buses = await s.PrepareAsync(2);
        var results = await Race(() => s.Enter(buses[0]),
            () => sameDriver ? s.Enter(buses[1], s.Destination, buses[0].DriverId)
                             : s.Enter(buses[0], s.Destination, buses[1].DriverId));
        Assert.Single(results, r => r.Success);
        Assert.Single(results, r => r.StatusCode is 400 or 409);
        Assert.Single(s.Events.Added);
        Assert.Equal(1, await s.Read(db => db.QueueItems.CountAsync()));
    }

    [Fact]
    public async Task EmptyQueueResetsOnlyAfterDepartureAndActiveSequenceIsUnique()
    {
        await using var s = new TransitScenario(server);
        var buses = await s.PrepareAsync(2);
        Assert.True((await s.Enter(buses[0])).Success);
        await s.Read(async db =>
        {
            var original = await db.QueueItems.SingleAsync();
            db.QueueItems.Add(new QueueItem
            {
                QueueId = original.QueueId, DriverId = buses[1].DriverId!.Value,
                MicrobusId = buses[1].Id, Sequence = original.Sequence, Status = QueueStatus.YourTurn
            });
            var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
            Assert.Equal(2601, Assert.IsType<SqlException>(error.InnerException).Number);
            return 0;
        });
        async Task<long> Reset()
        {
            await s.Run<IDriverService, int>(async service => { await service.ResetDailyQueueAsync(); return 0; });
            return await s.Read(db => db.Queues.Where(q => q.StationId == s.Origin).Select(q => q.NextSequence).SingleAsync());
        }
        Assert.Equal(2, await Reset());
        Assert.True((await s.Depart(buses[0])).Success);
        Assert.Equal(1, await Reset());
        Assert.True((await s.Enter(buses[1])).Success);
        Assert.Equal(1, s.Events.Added.Last().Position);
    }

    [Fact]
    public async Task ConcurrentReverseCheckInAndRouteDeletionLeaveNoOrphan()
    {
        await using var s = new TransitScenario(server);
        var bus = Assert.Single(await s.PrepareAsync(1));
        for (var i = 0; i < 10; i++)
        {
            var reverse = await s.Read(db => db.Routes.SingleAsync(r => r.FromStationId == s.Destination));
            var results = await Race(() => s.Enter(bus, s.Destination),
                () => s.Run<IRoutesService, ApiResponse>(r => r.DeleteRouteAsync(reverse.Id, s.Destination)));
            Assert.Single(results, result => result.Success);
            bool entered = results[0].Success;
            Assert.Equal(entered, await s.Read(db => db.Routes.AnyAsync(r => r.Id == reverse.Id)));
            Assert.Equal(entered, await s.Read(db => db.Queues.AnyAsync(q => q.RouteId == reverse.Id)));
            Assert.Equal(entered, await s.Read(db => db.QueueItems.AnyAsync(i => i.MicrobusId == bus.Id)));
            Assert.Equal(entered, s.Events.Added.TryDequeue(out _));
            if (entered)
            {
                // Clear the single synthetic entry so the same vehicle can race again.
                await s.Read(db => db.QueueItems.Where(item => item.MicrobusId == bus.Id).ExecuteDeleteAsync());
            }
            else
            {
                Assert.True((await s.AddRoute(s.Destination, s.Origin, 17)).Success);
            }
        }
    }

    [Fact]
    public async Task MissingReturnRouteDoesNotMutateTheQueue()
    {
        await using var s = new TransitScenario(server);
        var bus = Assert.Single(await s.PrepareAsync(1, reverse: false));
        Assert.False((await s.Enter(bus, s.Destination)).Success);
        Assert.Empty(s.Events.Added);
        Assert.Equal(0, await s.Read(db => db.QueueItems.CountAsync()));
    }
}
