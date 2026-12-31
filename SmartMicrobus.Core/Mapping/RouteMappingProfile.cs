using AutoMapper;
using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.DTO.Queue;
using SmartMicrobus.Core.DTO.Route;
using System.Globalization;

namespace SmartMicrobus.Core.Mapping
{
    public class RouteMappingProfile : Profile
    {
        public RouteMappingProfile()
        {

            CreateMap<Route, DestinationResponse>()
               .ForMember(dest => dest.To,
                   opt => opt.MapFrom(src =>
                       CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar"
                           ? src.ToAr
                           : src.ToEn))
               .ForMember(dest => dest.RouteId,
                   opt => opt.MapFrom(src => src.Id))
               .ForMember(dest => dest.StationId,
                   opt => opt.MapFrom(src => src.ToStationId));


            CreateMap<FavoriteRoute, FavoriteRouteResponse>()
            .ForMember(dest => dest.From,
                opt => opt.MapFrom(src =>
                    CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar"
                        ? src.Route.FromAr
                        : src.Route.FromEn))

            .ForMember(dest => dest.To,
                opt => opt.MapFrom(src =>
                    CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar"
                        ? src.Route.ToAr
                        : src.Route.ToEn))

            .ForMember(dest => dest.Price,
                opt => opt.MapFrom(src => src.Route.Price));


            // RoutesService supplies the station names on creation. Updates keep the endpoints.
            MapRouteRequest<RouteAddRequest>()
                .ForMember(dest => dest.ToAr, opt => opt.Ignore())
                .ForMember(dest => dest.ToEn, opt => opt.Ignore());
            MapRouteRequest<RouteUpdateRequest>()
                .ForMember(dest => dest.ToStationId, opt => opt.Ignore());
            CreateMap<Route, RouteResponse>();

            CreateMap<Route, RouteDetails>()
            .ForMember(dest => dest.From,
                opt => opt.MapFrom(src =>
                    CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar"
                        ? src.FromAr
                        : src.FromEn))

            .ForMember(dest => dest.To,
                opt => opt.MapFrom(src =>
                    CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar"
                        ? src.ToAr
                        : src.ToEn));



        }

        private IMappingExpression<TRequest, Route> MapRouteRequest<TRequest>() =>
            CreateMap<TRequest, Route>()
                .ForMember(dest => dest.Id, opt => opt.Ignore())
                .ForMember(dest => dest.FromAr, opt => opt.Ignore())
                .ForMember(dest => dest.FromEn, opt => opt.Ignore())
                .ForMember(dest => dest.FromStationId, opt => opt.Ignore())
                .ForMember(dest => dest.FromStation, opt => opt.Ignore())
                .ForMember(dest => dest.ToStation, opt => opt.Ignore())
                .ForMember(dest => dest.Trips, opt => opt.Ignore())
                .ForMember(dest => dest.Microbuses, opt => opt.Ignore())
                .ForMember(dest => dest.Queues, opt => opt.Ignore())
                .ForMember(dest => dest.FavoriteRoutes, opt => opt.Ignore());
    }
}
