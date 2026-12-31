using AutoMapper;
using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.DTO.Driver;
using SmartMicrobus.Core.DTO.Queue;
using SmartMicrobus.Core.DTO.Route;
using SmartMicrobus.Core.DTO.Trip;
using System.Globalization;

namespace SmartMicrobus.Core.Mapping
{
    public class DriverMappingProfile : Profile
    {
        public DriverMappingProfile()
        {
            //CreateMap<QueueItem, DriverDashboardDTO>()
            //    .ForMember(dest => dest.Status, opt => opt.MapFrom(src => src.Status.ToString()))
            //    .ForMember(dest => dest.Position, opt => opt.MapFrom(src => src.Position))
            //    .ForMember(dest => dest.RouteFrom, opt => opt.MapFrom(src => src.Queue.Route != null ? src.Queue.Route.FromEn : null))
            //    .ForMember(dest => dest.RouteTo, opt => opt.MapFrom(src => src.Queue.Route.ToEn));

            //CreateMap<QueueItem, DriverDashboardDTO>()
            //   .ForMember(dest => dest.Status, opt => opt.MapFrom(src => src.Status.ToString()))
            //   .ForMember(dest => dest.Position,opt => opt.MapFrom(src => src.Position))
            //   .ForMember(dest => dest.RouteFrom,
            //       opt => opt.MapFrom(src =>
            //           CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar"
            //               ? src.Queue.Route.FromAr
            //               : src.Queue.Route.FromEn))
            //   .ForMember(dest => dest.RouteTo,
            //       opt => opt.MapFrom(src =>
            //           CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar"
            //               ? src.Queue.Route.ToAr
            //               : src.Queue.Route.ToEn));


            CreateMap<Trip, TripHistoryDTO>()
                .ForMember(dest => dest.RouteFrom,
                    opt => opt.MapFrom(src =>
                        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar"
                            ? src.Route.FromAr
                            : src.Route.FromEn))

                .ForMember(dest => dest.RouteTo,
                    opt => opt.MapFrom(src =>
                        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar"
                            ? src.Route.ToAr
                            : src.Route.ToEn))

                .ForMember(dest => dest.Distance,
                    opt => opt.MapFrom(src => src.DistanceKm))
                .ForMember(dest => dest.Amount,
                    opt => opt.MapFrom(src => src.TotalAmount))
                .ForMember(dest => dest.StartedAt,
                    opt => opt.MapFrom(src => src.StartedAt.ToString("yyyy MM dd hh:mm")))
                .ForMember(dest => dest.EndedAt,
                    opt => opt.MapFrom(src => src.EndedAt.HasValue ? src.EndedAt.Value.ToString("yyyy MM dd hh:mm") : null));

            //CreateMap<Trip, DriverDashboardDTO>()
            //    .ForMember(dest => dest.DriverId,
            //        opt => opt.MapFrom(src => src.DriverId))

            //    .ForMember(dest => dest.Status,
            //        opt => opt.MapFrom(src => src.Status.ToString()))

            //    .ForMember(dest => dest.RouteFrom,
            //        opt => opt.MapFrom(src =>
            //            CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar"
            //                ? src.Route.FromAr
            //                : src.Route.FromEn))

            //    .ForMember(dest => dest.RouteTo,
            //        opt => opt.MapFrom(src =>
            //            CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar"
            //                ? src.Route.ToAr
            //                : src.Route.ToEn));

            CreateMap<Trip, TripDashboardDTO>()
                .ForMember(dest => dest.TripId,
                    opt => opt.MapFrom(src => src.Id))

                .ForMember(dest => dest.RouteFrom,
                    opt => opt.MapFrom(src =>
                        src.StationId == src.Route.FromStationId
                            ? (CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar"
                                ? src.Route.FromAr
                                : src.Route.FromEn)
                            : (CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar"
                                ? src.Route.ToAr
                                : src.Route.ToEn)
                    ))

                .ForMember(dest => dest.RouteTo,
                    opt => opt.MapFrom(src =>
                        src.StationId == src.Route.FromStationId
                            ? (CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar"
                                ? src.Route.ToAr
                                : src.Route.ToEn)
                            : (CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar"
                                ? src.Route.FromAr
                                : src.Route.FromEn)
                    ))

                .ForMember(dest => dest.DistanceKm,
                    opt => opt.MapFrom(src => src.DistanceKm))

                .ForMember(dest => dest.StartedAt,
                    opt => opt.MapFrom(src => src.StartedAt))

                .ForMember(dest => dest.EstimatedArrivalMinutes,
                    opt => opt.MapFrom(src =>
                        (int)Math.Ceiling(src.DistanceKm * 1.2)))

                .ForMember(dest => dest.FromStationId,
                    opt => opt.MapFrom(src =>
                        src.StationId == src.Route.FromStationId
                            ? src.Route.FromStationId
                            : src.Route.ToStationId))

                .ForMember(dest => dest.ToStationId,
                    opt => opt.MapFrom(src =>
                        src.StationId == src.Route.FromStationId
                            ? src.Route.ToStationId
                            : src.Route.FromStationId));

            CreateMap<Driver, DriverResponse>()
                .ForMember(dest => dest.From,
                    opt => opt.MapFrom(src => GetDriverRouteFrom(src)))
                .ForMember(dest => dest.To,
                    opt => opt.MapFrom(src => GetDriverRouteTo(src)))
                .ForMember(dest => dest.DriverName,
                    opt => opt.MapFrom(src => src.ApplicationUser != null ? src.ApplicationUser.DisplayName : string.Empty))
                .ForMember(dest => dest.DriverId,
                    opt => opt.MapFrom(src => src.Id))
                .ForMember(dest => dest.PlateNumber,
                    opt => opt.MapFrom(src => GetDriverPlateNumber(src)))
                .ForMember(dest => dest.PassengerCount,
                    opt => opt.MapFrom(src => GetDriverPassengerCount(src)))
                .ForMember(dest => dest.Model,
                    opt => opt.MapFrom(src => GetDriverModel(src)))
                .ForMember(dest => dest.Color,
                    opt => opt.MapFrom(src => GetDriverColor(src)));



            CreateMap<Trip, MicrobusOnTheWayResponse>()
                .ForMember(dest => dest.DriverName,
                    opt => opt.MapFrom(src => src.Driver.ApplicationUser.DisplayName))
                .ForMember(dest => dest.Status,
                    opt => opt.MapFrom(src => src.Status.ToString()))

                .ForMember(dest => dest.PlateNumber,
                    opt => opt.MapFrom(src => src.Microbus.PlateNumber))
                 .ForMember(dest => dest.PassengerCount,
                   opt => opt.MapFrom(src => src.Microbus.PassengerCount))
                .ForMember(dest => dest.Model,
                    opt => opt.MapFrom(src => src.Microbus.Model))
                .ForMember(dest => dest.Color,
                    opt => opt.MapFrom(src => src.Microbus.Color))

                .ForMember(dest => dest.Position,
                    opt => opt.Ignore())
                .ForMember(dest => dest.EstimatedArrivalMinutes,
                    opt => opt.Ignore());

        }

        private static Microbus? GetOwnedMicrobus(Driver src) =>
            src.Microbus != null &&
            src.StationId.HasValue &&
            src.Microbus.StationId == src.StationId
                ? src.Microbus
                : null;

        private static string? GetDriverRouteFrom(Driver src)
        {
            var route = GetOwnedMicrobus(src)?.Route;
            if (route is null)
                return null;

            return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar"
                ? route.FromAr
                : route.FromEn;
        }

        private static string? GetDriverRouteTo(Driver src)
        {
            var route = GetOwnedMicrobus(src)?.Route;
            if (route is null)
                return null;

            return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar"
                ? route.ToAr
                : route.ToEn;
        }

        private static string? GetDriverPlateNumber(Driver src) =>
            GetOwnedMicrobus(src)?.PlateNumber;

        private static int GetDriverPassengerCount(Driver src) =>
            GetOwnedMicrobus(src)?.PassengerCount ?? 0;

        private static string GetDriverModel(Driver src) =>
            GetOwnedMicrobus(src)?.Model ?? string.Empty;

        private static string GetDriverColor(Driver src) =>
            GetOwnedMicrobus(src)?.Color ?? string.Empty;
    }
}
