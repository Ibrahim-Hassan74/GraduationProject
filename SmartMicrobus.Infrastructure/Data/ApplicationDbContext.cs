using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.Domain.IdentityEntities;
using System.Reflection;
using StaffEntity = SmartMicrobus.Core.Domain.Entities.Staff;

namespace SmartMicrobus.Infrastructure.Data
{
    public class ApplicationDbContext : IdentityDbContext<ApplicationUser, ApplicationRole, Guid>
    {
        public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options)
        {
        }
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);
            modelBuilder.ApplyConfigurationsFromAssembly(Assembly.GetExecutingAssembly());

        }

        public override int SaveChanges(bool acceptAllChangesOnSuccess)
        {
            if (AccountsToRevoke() is { } accounts)
                Revoke(accounts.ToList());
            return base.SaveChanges(acceptAllChangesOnSuccess);
        }

        public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess,
            CancellationToken cancellationToken = default)
        {
            if (AccountsToRevoke() is { } accounts)
                Revoke(await accounts.ToListAsync(cancellationToken));
            return await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }

        // Save the changed membership and its new auth version together. Identity marks all
        // properties modified during UpdateAsync, so compare the actual values.
        private IQueryable<ApplicationUser>? AccountsToRevoke()
        {
            var userIds = new HashSet<Guid>();
            var stationIds = new HashSet<Guid>();
            foreach (var entry in ChangeTracker.Entries())
            {
                if (entry.State == EntityState.Unchanged) continue;

                bool Changed(string name) => !Equals(entry.Property(name).OriginalValue, entry.Property(name).CurrentValue);
                switch (entry.Entity)
                {
                    case ApplicationUser user when entry.State == EntityState.Modified:
                        if (Changed(nameof(user.IsDeleted)) || Changed(nameof(user.PasswordHash)) ||
                            Changed(nameof(user.SecurityStamp)) || Changed(nameof(user.LockoutEnd)) ||
                            Changed(nameof(user.PhoneNumberConfirmed)) || Changed(nameof(user.LockoutEnabled)))
                            userIds.Add(user.Id);
                        break;
                    case IdentityUserRole<Guid> membership:
                        userIds.Add(membership.UserId);
                        break;
                    case StaffEntity staff when entry.State != EntityState.Modified ||
                        Changed(nameof(staff.IsActive)) || Changed(nameof(staff.StationId)) || Changed(nameof(staff.UserId)):
                        userIds.Add(staff.UserId);
                        userIds.Add((Guid)entry.Property(nameof(staff.UserId)).OriginalValue!);
                        break;
                    case Manager manager when entry.State != EntityState.Modified || Changed(nameof(manager.StationId)):
                        userIds.Add(manager.Id);
                        break;
                    case Station station when entry.State == EntityState.Deleted || Changed(nameof(station.IsActive)):
                        stationIds.Add(station.Id);
                        break;
                }
            }

            if (stationIds.Count == 0)
                return userIds.Count == 0 ? null : Users.Where(u => userIds.Contains(u.Id));

            return Users.Where(u => userIds.Contains(u.Id) ||
                Managers.Any(m => m.Id == u.Id && stationIds.Contains(m.StationId)) ||
                Staff.Any(s => s.UserId == u.Id && stationIds.Contains(s.StationId)));
        }

        private static void Revoke(IEnumerable<ApplicationUser> accounts)
        {
            foreach (var account in accounts)
            {
                account.RevokeSessions();
                account.ConcurrencyStamp = Guid.NewGuid().ToString();
            }
        }

        public virtual DbSet<Driver> Drivers { get; set; }
        public virtual DbSet<DriverActivation> DriverActivations { get; set; }
        public virtual DbSet<Passenger> Passangers { get; set; }
        public virtual DbSet<Photo> Photos { get; set; }

        public virtual DbSet<Microbus> Microbuses { get; set; }

        public virtual DbSet<Station> Stations { get; set; }

        public virtual DbSet<Route> Routes { get; set; }

        public virtual DbSet<Queue> Queues { get; set; }

        public virtual DbSet<QueueItem> QueueItems { get; set; }
        public virtual DbSet<Staff> Staff { get; set; }

        public virtual DbSet<Trip> Trips { get; set; }
        public virtual DbSet<FavoriteRoute> FavoriteRoute { get; set; }
        public virtual DbSet<Manager> Managers { get; set; }
        public virtual DbSet<DriverReport> DriverReports { get; set; }
        public virtual DbSet<ReportReason> ReportReasons { get; set; }
        public virtual DbSet<DriverReportReason> DriverReportReasons { get; set; }
        public virtual DbSet<FavoriteRoute> FavoriteRoutes { get; set; }
    }   
}
