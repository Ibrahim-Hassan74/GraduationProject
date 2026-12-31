using Microsoft.EntityFrameworkCore;
using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.Domain.IdentityEntities;
using SmartMicrobus.Core.RepositoryContracts;
using SmartMicrobus.Infrastructure.Data;

namespace SmartMicrobus.Infrastructure.Repository
{
    public sealed class DriverActivationRepository : IDriverActivationRepository
    {
        private const string LegacyOtpLoginProvider = "OTP";
        private const string LegacyOtpTokenName = "AuthOTP";

        private readonly ApplicationDbContext _context;

        public DriverActivationRepository(ApplicationDbContext context)
        {
            _context = context;
        }

        public Task<bool> HasPhoneOrUserNameConflictAsync(string normalizedPhone) =>
            Candidates(normalizedPhone).AnyAsync();

        public async Task<DriverActivationLookupResult> LockAccountByPhoneAsync(string normalizedPhone)
        {
            // The unique Identity username is canonical for new accounts. Also detect old
            // phone formats and conflicting legacy rows before selecting an account.
            var candidates = Candidates(normalizedPhone).Select(u => u.Id).Take(2);
            var ids = await candidates.ToListAsync();
            if (ids.Count == 0)
                return DriverActivationLookupResult.NotFound();
            if (ids.Count > 1)
                return DriverActivationLookupResult.Ambiguous();

            var id = ids[0];
            var user = await _context.Users
                .FromSqlInterpolated($"SELECT * FROM [AspNetUsers] WITH (UPDLOCK, HOLDLOCK) WHERE [Id] = {id}")
                .SingleOrDefaultAsync();

            if (user is null || await candidates.ToListAsync() is not [var current] || current != id)
                return DriverActivationLookupResult.Ambiguous();

            return DriverActivationLookupResult.Found(await LoadAccountStateAfterLockAsync(user));
        }

        // A provider callback can arrive after a retry. Only the matching pending row may change.
        public async Task<bool> CompleteDeliveryAsync(Guid userId, Guid attemptId, bool sent, DateTimeOffset now)
        {
            var status = sent ? DriverActivationDeliveryStatus.Delivered : DriverActivationDeliveryStatus.Failed;
            DateTimeOffset? deliveredAt = sent ? now : null;
            return await _context.DriverActivations
                .Where(a => a.UserId == userId && a.AttemptId == attemptId &&
                    a.DeliveryStatus == DriverActivationDeliveryStatus.Pending && a.ExpiresAt > now &&
                    a.ApplicationUser.AuthVersion == a.AuthVersion && a.ApplicationUser.PhoneNumber == a.PhoneNumber)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(a => a.DeliveryStatus, status)
                    .SetProperty(a => a.DeliveredAt, deliveredAt)) == 1;
        }

        public void Add(DriverActivation activation)
        {
            _context.DriverActivations.Add(activation);
        }

        public void Remove(DriverActivation activation)
        {
            _context.DriverActivations.Remove(activation);
        }

        public async Task RemoveLegacyOtpTokensAsync(Guid userId)
        {
            var legacyTokens = await _context.UserTokens
                .Where(t =>
                    t.UserId == userId &&
                    t.LoginProvider == LegacyOtpLoginProvider &&
                    t.Name == LegacyOtpTokenName)
                .ToListAsync();

            if (legacyTokens.Count > 0)
            {
                _context.UserTokens.RemoveRange(legacyTokens);
            }
        }

        private IQueryable<ApplicationUser> Candidates(string number)
        {
            var local = $"0{number[2..]}";
            var plus = $"+{number}";
            return _context.Users.AsNoTracking().Where(u =>
                u.PhoneNumber == number || u.PhoneNumber == local || u.PhoneNumber == plus ||
                u.NormalizedUserName == number || u.NormalizedUserName == local || u.NormalizedUserName == plus);
        }

        private Task<DriverActivationAccountState> LoadAccountStateAfterLockAsync(ApplicationUser user)
        {
            // Keep the related profile and role checks in one query while holding the account lock.
            return _context.Users.Where(u => u.Id == user.Id)
                .Select(u => new DriverActivationAccountState
                {
                    User = u,
                    Driver = _context.Drivers.SingleOrDefault(d => d.Id == u.Id),
                    Activation = _context.DriverActivations.SingleOrDefault(a => a.UserId == u.Id),
                    HasPassenger = _context.Passangers.Any(p => p.Id == u.Id),
                    HasManager = _context.Managers.Any(m => m.Id == u.Id),
                    HasStaff = _context.Staff.Any(s => s.UserId == u.Id),
                    Roles = (from ur in _context.UserRoles
                             join role in _context.Roles on ur.RoleId equals role.Id
                             where ur.UserId == u.Id
                             select role.Name ?? string.Empty).ToList()
                })
                .SingleAsync();
        }
    }
}
