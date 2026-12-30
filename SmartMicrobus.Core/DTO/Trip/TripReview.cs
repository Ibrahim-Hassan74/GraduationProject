using System.ComponentModel.DataAnnotations;
using SmartMicrobus.Core.Enums;

namespace SmartMicrobus.Core.DTO.Trip;

public sealed record TripReviewRequest(
    [Required, MaxLength(500)] string Reason,
    [Range(1, 120)] int? ExtensionMinutes = null);

public enum TripReviewAction { Extend, Confirm, Cancel }

public sealed record TripReviewItem(
    Guid TripId, Guid DriverId, string DriverName, string PlateNumber, Guid RouteId,
    TripStatus Status, DateTimeOffset StartedAt, DateTimeOffset? ExpectedEndAt,
    DateTimeOffset? OverdueAt, DateTimeOffset? ExpiresAt, DateTimeOffset? EndedAt,
    DateTimeOffset? ExtendedAt, int? ExtensionMinutes, string? ExtensionReason);

public readonly record struct ReviewingManager(Guid UserId, Guid StationId);
