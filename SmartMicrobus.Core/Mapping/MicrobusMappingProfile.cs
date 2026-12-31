using AutoMapper;
using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.DTO.Microbus;

namespace SmartMicrobus.Core.Mapping
{
    public class MicrobusMappingProfile : Profile
    {
        public MicrobusMappingProfile()
        {
            CreateMap<Microbus, MicrobusListResponse>()
                .ForMember(d => d.DriverName,
                    o => o.MapFrom(src => GetDriverName(src)))
                .ForMember(d => d.RouteName,
                    o => o.MapFrom(src => GetRouteName(src)));

            CreateMap<Microbus, MicrobusDetailsResponse>()
                .ForMember(d => d.QrCode,
                    o => o.MapFrom(src => GetOwnedDriver(src) != null ? src.QrCode : null))
                .ForMember(d => d.DriverId,
                    o => o.MapFrom(src => GetDriverId(src)))
                .ForMember(d => d.DriverName,
                    o => o.MapFrom(src => GetDriverName(src)))
                .ForMember(d => d.RouteName,
                    o => o.MapFrom(src => GetRouteName(src)));
        }

        private static Driver? GetOwnedDriver(Microbus src)
        {
            return src.Driver != null &&
                src.StationId.HasValue &&
                src.Driver.StationId == src.StationId
                ? src.Driver
                : null;
        }

        private static Guid? GetDriverId(Microbus src)
        {
            return GetOwnedDriver(src)?.Id;
        }

        private static string? GetDriverName(Microbus src)
        {
            return GetOwnedDriver(src)?.ApplicationUser?.DisplayName;
        }

        private static string GetRouteName(Microbus src)
        {
            return src.Route is null ? string.Empty : $"{src.Route.FromAr} - {src.Route.ToAr}";
        }
    }
}
