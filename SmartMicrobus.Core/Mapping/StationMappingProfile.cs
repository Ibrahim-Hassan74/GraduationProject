using AutoMapper;
using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.DTO.Station;
using System.Globalization;

namespace SmartMicrobus.Core.Mapping
{
    public class StationMappingProfile : Profile
    {
        public StationMappingProfile()
        {
            CreateMap<Station, StationResponse>()
                .ForMember(dest => dest.Name,
                    opt => opt.MapFrom(src =>
                        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar"
                            ? src.NameAr
                            : src.NameEn))
                .ForMember(dest => dest.City,
                    opt => opt.MapFrom(src =>
                        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar"
                            ? src.CityAr
                            : src.CityEn))
                .ForMember(dest => dest.Address,
                    opt => opt.MapFrom(src =>
                        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar"
                            ? src.AddressAr
                            : src.AddressEn))
                .ForMember(dest => dest.Lat,
                    opt => opt.MapFrom(src => src.Location.Y))
                .ForMember(dest => dest.Lng,
                    opt => opt.MapFrom(src => src.Location.X));

            MapStationRequest<StationAddRequest>();
            MapStationRequest<StationUpdateRequest>();
        }

        private void MapStationRequest<TRequest>() =>
            CreateMap<TRequest, Station>()
                .ForMember(dest => dest.Id, opt => opt.Ignore())
                .ForMember(dest => dest.Location, opt => opt.Ignore())
                .ForMember(dest => dest.Managers, opt => opt.Ignore())
                .ForMember(dest => dest.FromRoutes, opt => opt.Ignore())
                .ForMember(dest => dest.ToRoutes, opt => opt.Ignore())
                .ForMember(dest => dest.Queues, opt => opt.Ignore())
                .ForMember(dest => dest.StaffMembers, opt => opt.Ignore());
    }
}
