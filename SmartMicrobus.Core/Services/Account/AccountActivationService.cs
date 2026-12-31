using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.Domain.IdentityEntities;
using SmartMicrobus.Core.DTO.Account;
using SmartMicrobus.Core.DTO.Common;
using SmartMicrobus.Core.Enums;
using SmartMicrobus.Core.Helper;
using SmartMicrobus.Core.RepositoryContracts;
using SmartMicrobus.Core.ServiceContracts.Common;
using System.Globalization;
using System.Security.Cryptography;

namespace SmartMicrobus.Core.Services.Account;

public sealed class AccountActivationService(
    IUnitOfWork work,
    UserManager<ApplicationUser> users,
    IOtpService passengerCodes,
    ICustomWhatsAppService messages,
    IStringLocalizer<AuthService> text,
    ILogger<AccountActivationService> logger,
    TimeProvider clock)
{
    private static readonly TimeSpan OtpLifetime = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan RegistrationLifetime = TimeSpan.FromMinutes(15);
    private const int MaxFailedAttempts = 5;
    private IDriverActivationRepository Store => work.DriverActivationRepository;

    public Task<ApiResponse> RegisterDriverAsync(RegisterDriverDTO dto)
    {
        if (dto is null)
            return Task.FromResult<ApiResponse>(InvalidRegistration());

        var validation = ValidationHelper.ModelValidation(dto);
        return validation.Success ? SendAsync(dto.PhoneNumber, dto) : Task.FromResult(validation);
    }

    public Task<ApiResponse> ResendAsync(string phone) => SendAsync(phone, null);

    // The account lock covers issuing and consuming codes. Never hold it across a provider call.
    private async Task<ApiResponse> SendAsync(string phone, RegisterDriverDTO? registration)
    {
        var number = EgyptianPhoneAttribute.NormalizePhone(phone);
        if (number is null)
            return ApiResponseFactory.BadRequest(text["VerifyOtp_Invalid_Data"]);

        string? code = null;
        DriverActivation? attempt = null;
        ApplicationUser? passenger = null;
        var success = ApiResponseFactory.Success(text[registration is null
            ? "ResendConfirmation_Success_Generic" : "RegisterDriver_Success"]);

        var response = await WithAccountAsync(number, async lookup =>
        {
            if (registration is null && lookup.Status == DriverActivationLookupStatus.NotFound)
                return success;

            var now = clock.GetUtcNow();
            if (lookup.Account is not { } state || !EligibleAccount(state, number, now))
                return InvalidRegistration();

            var user = state.User;
            if (registration is null && user.PhoneNumberConfirmed)
                return success;

            if (registration is null && IsPassenger(state))
            {
                passenger = user;
                try
                {
                    code = await passengerCodes.GenerateOtpAsync(user);
                    return success;
                }
                catch (Exception ex) when (ex.Message.StartsWith("OTP_COOLDOWN:", StringComparison.Ordinal))
                {
                    return ApiResponseFactory.TooManyRequests(text["OTP_Cooldown", ex.Message.Split(':')[1]]);
                }
            }

            if (!IsPendingDriver(state))
                return InvalidRegistration();

            var current = state.Activation;
            if (registration is null)
            {
                if (current is null || !BoundToDriver(current, state) || now >= current.CreatedAt + RegistrationLifetime)
                    return ApiResponseFactory.BadRequest(text["DriverActivation_Restart"]);
            }
            else if (registration.LicenseNumber.Trim() != state.Driver!.LicenseNumber.Trim())
                return InvalidRegistration();

            if (current is not null && now < current.CooldownUntil)
            {
                var seconds = (int)Math.Ceiling((current.CooldownUntil - now).TotalSeconds);
                return ApiResponseFactory.TooManyRequests(text["OTP_Cooldown", seconds]);
            }

            if (registration is not null)
            {
                foreach (var validator in users.PasswordValidators)
                {
                    var result = await validator.ValidateAsync(users, user, registration.Password);
                    if (!result.Succeeded)
                        return ApiResponseFactory.BadRequest(result.Errors.First().Description);
                }
            }

            attempt = current ?? new DriverActivation { UserId = user.Id };
            if (current is null)
                Store.Add(attempt);

            // The v1 confirmation only supplies phone and code. Don't reissue the code just replaced.
            do
            {
                code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6", CultureInfo.InvariantCulture);
            } while (current is not null && VerifyCode(user, current, code));

            if (registration is not null)
            {
                attempt.CreatedAt = now;
                attempt.PendingPasswordHash = users.PasswordHasher.HashPassword(user, registration.Password);
                attempt.PhoneNumber = number;
                attempt.LicenseNumber = state.Driver!.LicenseNumber.Trim();
                attempt.AuthVersion = user.AuthVersion;
            }

            attempt.AttemptId = Guid.NewGuid();
            attempt.OtpVerifierHash = users.PasswordHasher.HashPassword(user, VerifierInput(attempt, code));
            attempt.DeliveryStatus = DriverActivationDeliveryStatus.Pending;
            attempt.FailedAttempts = 0;
            var deadline = attempt.CreatedAt + RegistrationLifetime;
            attempt.ExpiresAt = now + OtpLifetime < deadline ? now + OtpLifetime : deadline;
            attempt.CooldownUntil = now + Cooldown;
            attempt.DeliveredAt = null;
            await Store.RemoveLegacyOtpTokensAsync(user.Id);
            return success;
        });

        if (!response.Success || code is null)
            return response;

        bool sent;
        try
        {
            var template = attempt is null ? "ConfirmAccount_Message" : "DriverActivation_Message";
            sent = await messages.SendMessageAsync(number, text[template, code]);
        }
        catch (Exception)
        {
            // Provider failures may include request details. Do not expose the message or code.
            sent = false;
        }

        if (attempt is not null)
        {
            var current = await Store.CompleteDeliveryAsync(attempt.UserId, attempt.AttemptId, sent, clock.GetUtcNow());
            if (sent && !current)
                return ApiResponseFactory.Conflict(text["RegisterDriver_Failed"]);
        }
        else if (!sent && passenger is not null)
            await passengerCodes.ClearOtpAsync(passenger);

        return sent ? response : ApiResponseFactory.InternalServerError(text["OTP_Send_Failed"]);
    }

    public async Task<ApiResponse> ConfirmAsync(ConfirmAccountDTO dto)
    {
        if (dto is null)
            return ApiResponseFactory.BadRequest(text["ConfirmAccount_Data_Required"]);
        var validation = ValidationHelper.ModelValidation(dto);
        if (!validation.Success)
            return validation;

        return await WithAccountAsync(dto.PhoneNumber, async lookup =>
        {
            var now = clock.GetUtcNow();
            if (lookup.Account is not { } state || !EligibleAccount(state, dto.PhoneNumber, now))
                return ApiResponseFactory.BadRequest(text["VerifyOtp_Invalid_Data"]);

            var user = state.User;
            if (user.PhoneNumberConfirmed)
                return ApiResponseFactory.BadRequest(text["ConfirmAccount_Already_Confirmed"]);

            if (IsPassenger(state))
            {
                if (!await passengerCodes.VerifyOtpAsync(user, dto.Otp))
                    return InvalidCode();
                user.PhoneNumberConfirmed = true;
                RequireSuccess(await users.UpdateAsync(user));
            }
            else
            {
                if (!IsPendingDriver(state) || state.Activation is not { } attempt ||
                    !BoundToDriver(attempt, state) || attempt.DeliveryStatus != DriverActivationDeliveryStatus.Delivered ||
                    now >= attempt.ExpiresAt || attempt.FailedAttempts >= MaxFailedAttempts)
                    return InvalidCode();

                if (!VerifyCode(user, attempt, dto.Otp))
                {
                    attempt.FailedAttempts++;
                    return InvalidCode(); // Commit the failed guess even though the request is rejected.
                }

                user.PasswordHash = attempt.PendingPasswordHash;
                user.PhoneNumberConfirmed = true;
                user.AccessFailedCount = 0;
                RequireSuccess(await users.UpdateSecurityStampAsync(user));
                if (state.Roles.Count == 0)
                    RequireSuccess(await users.AddToRoleAsync(user, nameof(UserRole.Driver)));

                Store.Remove(attempt);
                await Store.RemoveLegacyOtpTokensAsync(user.Id);
            }
            return ApiResponseFactory.Success(text["ConfirmAccount_Success"]);
        });
    }

    private async Task<ApiResponse> WithAccountAsync(
        string number, Func<DriverActivationLookupResult, Task<ApiResponse>> action)
    {
        ApiResponse? response = null;
        try
        {
            await work.ExecuteInTransactionAsync(async () =>
            {
                var lookup = await Store.LockAccountByPhoneAsync(number);
                if (lookup.Status == DriverActivationLookupStatus.Ambiguous)
                    logger.LogWarning("Account activation blocked by conflicting phone records. Review Identity data.");
                else if (lookup.Account is { } state && !state.User.PhoneNumberConfirmed &&
                         !state.User.IsDeleted && (!IsPassenger(state) && !IsPendingDriver(state) ||
                         state.HasStaff || state.HasManager || state.User.NormalizedUserName != number))
                    logger.LogWarning("Account activation blocked by inconsistent profiles for user {UserId}.", state.User.Id);
                response = await action(lookup);
            });
        }
        catch (IdentityWriteException)
        {
            return ApiResponseFactory.BadRequest(text["ConfirmAccount_Failed"]);
        }
        return response!;
    }

    // UserManager writes through the shared DbContext. A failed IdentityResult must roll back earlier writes.
    private sealed class IdentityWriteException : Exception { }

    private static void RequireSuccess(IdentityResult result)
    {
        if (!result.Succeeded)
            throw new IdentityWriteException();
    }

    private static string VerifierInput(DriverActivation attempt, string code) =>
        $"{attempt.UserId:N}:{attempt.AttemptId:N}:{code}";

    private bool VerifyCode(ApplicationUser user, DriverActivation attempt, string code) =>
        users.PasswordHasher.VerifyHashedPassword(user, attempt.OtpVerifierHash, VerifierInput(attempt, code))
            is PasswordVerificationResult.Success or PasswordVerificationResult.SuccessRehashNeeded;

    private static bool EligibleAccount(DriverActivationAccountState state, string number, DateTimeOffset now) =>
        state.User.PhoneNumber == number && state.User.NormalizedUserName == number &&
        !state.User.IsDeleted && !(state.User.LockoutEnd > now) && !state.HasManager && !state.HasStaff;

    private static bool IsPassenger(DriverActivationAccountState state) =>
        state.HasPassenger && state.Driver is null && state.Activation is null &&
        state.Roles is [nameof(UserRole.Passenger)] && !string.IsNullOrEmpty(state.User.PasswordHash);

    private static bool IsPendingDriver(DriverActivationAccountState state) =>
        !state.User.PhoneNumberConfirmed && !state.HasPassenger &&
        state.Driver?.LicenseNumber?.Trim() is { Length: > 0 and <= 50 } license && !license.Any(char.IsControl) &&
        state.Roles is [] or [nameof(UserRole.Driver)];

    private static bool BoundToDriver(DriverActivation attempt, DriverActivationAccountState state) =>
        attempt.PhoneNumber == state.User.PhoneNumber && attempt.AuthVersion == state.User.AuthVersion &&
        attempt.LicenseNumber == state.Driver!.LicenseNumber.Trim() &&
        !string.IsNullOrEmpty(attempt.PendingPasswordHash) && !string.IsNullOrEmpty(attempt.OtpVerifierHash);

    private ApiResponse InvalidRegistration() => ApiResponseFactory.BadRequest(text["RegisterDriver_Failed"]);
    private ApiResponse InvalidCode() => ApiResponseFactory.BadRequest(text["ConfirmAccount_Invalid_Or_Expired_Otp"]);
}
