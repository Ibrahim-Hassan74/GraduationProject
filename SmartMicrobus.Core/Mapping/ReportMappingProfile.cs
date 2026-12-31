using AutoMapper;
using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.DTO.Report;
using System.Globalization;

namespace SmartMicrobus.Core.Mapping
{
    public class ReportMappingProfile : Profile
    {
        public ReportMappingProfile()
        {
            CreateMap<DriverReport, ReportResponse>()
                .ForMember(d => d.Status, opt => opt.MapFrom(sec => sec.Status.ToString()));

            CreateMap<DriverReport, ReportResponseWithDetails>()
                .ForMember(d => d.Reasons, opt => opt.MapFrom(src => GetReasons(src)));

            CreateMap<DriverReport, ReportResponseForManager>()
                 .IncludeBase<DriverReport, ReportResponseWithDetails>()
                 .ForMember(d => d.PassengerName,
                     opt => opt.MapFrom(src => src.Passenger != null && src.Passenger.ApplicationUser != null
                         ? src.Passenger.ApplicationUser.DisplayName
                         : string.Empty))
                 .ForMember(d => d.DriverName,
                     opt => opt.MapFrom(src => src.GetStationDriverName()))
                 .ForMember(d => d.PassangerId,
                     opt => opt.MapFrom(src => src.PassengerId))
                 .ForMember(d => d.DriverId,
                     opt => opt.MapFrom(src => src.DriverId));
        }

        private static List<string> GetReasons(DriverReport src)
        {
            if (src.Reasons is null)
                return new List<string>();

            var isArabic = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar";
            return src.Reasons
                .Where(r => r.ReportReason != null)
                .Select(r => isArabic ? r.ReportReason.NameAr : r.ReportReason.NameEn)
                .ToList();
        }
    }
}
