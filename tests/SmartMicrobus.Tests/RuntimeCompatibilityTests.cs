using AutoMapper;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using SkiaSharp;
using SmartMicrobus.Core;
using SmartMicrobus.Core.Domain.Entities;
using SmartMicrobus.Core.DTO.Common;
using SmartMicrobus.Core.DTO.Route;
using SmartMicrobus.Core.DTO.Station;
using SmartMicrobus.Core.ServiceContracts.Common;
using SmartMicrobus.Infrastructure.Data;
using System.Globalization;
using Xunit;
using Point = NetTopologySuite.Geometries.Point;

namespace SmartMicrobus.Tests;

public class RuntimeCompatibilityTests
{
    private static ServiceProvider CreateProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.ConfigureCore(new ConfigurationBuilder().Build());
        return services.BuildServiceProvider();
    }

    [Fact]
    public void RegisteredMappingsAreValid()
    {
        using var provider = CreateProvider();
        provider.GetRequiredService<IMapper>().ConfigurationProvider.AssertConfigurationIsValid();
    }

    [Theory]
    [InlineData("ar-EG", "القاهرة")]
    [InlineData("en-US", "Cairo")]
    public void StationResponseUsesRequestCultureAndCorrectCoordinates(string culture, string name)
    {
        using var provider = CreateProvider();
        var original = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            var station = new Station
            {
                NameAr = "القاهرة",
                NameEn = "Cairo",
                Location = new Point(31.24, 30.05) { SRID = 4326 }
            };
            var dto = provider.GetRequiredService<IMapper>().Map<StationResponse>(station);
            Assert.Equal(name, dto.Name);
            Assert.Equal(31.24, dto.Lng);
            Assert.Equal(30.05, dto.Lat);
        }
        finally
        {
            CultureInfo.CurrentUICulture = original;
        }
    }

    [Fact]
    public void AddRouteUsesRequestDestinationPriceAndDistance()
    {
        using var provider = CreateProvider();
        var request = new RouteAddRequest { ToStationId = Guid.NewGuid(), Price = 12.5m, DistanceKm = 14.2 };
        var entity = provider.GetRequiredService<IMapper>().Map<Route>(request);
        Assert.Equal((request.ToStationId, request.Price, request.DistanceKm),
            (entity.ToStationId, entity.Price, entity.DistanceKm));
    }

    [Fact]
    public void StationUpdateKeepsExistingRelationshipsAndLocationUntilRecalculated()
    {
        using var provider = CreateProvider();
        var id = Guid.NewGuid();
        var location = new Point(31.24, 30.05) { SRID = 4326 };
        var entity = new Station { Id = id, Location = location };
        var route = new Route { FromStationId = id };
        entity.FromRoutes.Add(route);
        var request = new StationUpdateRequest { NameEn = "Cairo", Longitude = 31.3, Latitude = 30.1 };
        provider.GetRequiredService<IMapper>().Map(request, entity);
        Assert.Equal(id, entity.Id);
        Assert.Same(location, entity.Location);
        Assert.Same(route, Assert.Single(entity.FromRoutes));
        Assert.Equal(("Cairo", 31.3, 30.1), (entity.NameEn, entity.Longitude, entity.Latitude));
    }

    [Fact]
    public void RouteUpdatePreservesExistingIdentityAndStations()
    {
        using var provider = CreateProvider();
        var id = Guid.NewGuid();
        var from = Guid.NewGuid();
        var to = Guid.NewGuid();
        var entity = new Route { Id = id, FromStationId = from, ToStationId = to };
        var update = new RouteUpdateRequest { RouteId = id, Price = 12.5m, DistanceKm = 14.2, ToEn = "Cairo" };
        provider.GetRequiredService<IMapper>().Map(update, entity);
        Assert.Equal((id, from, to), (entity.Id, entity.FromStationId, entity.ToStationId));
        Assert.Equal((12.5m, 14.2, "Cairo"), (entity.Price, entity.DistanceKm, entity.ToEn));
    }

    [Fact]
    public void SqlServerTranslatesStationDistance()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer("Server=localhost;Database=Offline", sql => sql.UseNetTopologySuite()).Options;
        using var context = new ApplicationDbContext(options);
        var origin = new Point(31.24, 30.05) { SRID = 4326 };
        var sql = context.Stations.OrderBy(station => station.Location!.Distance(origin)).ToQueryString();
        Assert.Contains("STDistance", sql);
    }

    [Fact]
    public async Task AvatarUploadCropsAndEncodesJpeg()
    {
        var root = Directory.CreateTempSubdirectory("wasla-image-");
        try
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                ContentRootPath = root.FullName,
                WebRootPath = root.FullName
            });
            builder.Services.AddLocalization();
            builder.Services.AddSingleton<IFileProvider>(builder.Environment.WebRootFileProvider);
            builder.Services.ConfigureCore(builder.Configuration);
            await using var app = builder.Build();
            using var source = new SKBitmap(40, 20);
            source.Erase(SKColors.Blue);
            source.Erase(SKColors.Red, new SKRectI(2, 2, 18, 18));
            using var stream = new MemoryStream();
            Assert.True(source.Encode(stream, SKEncodedImageFormat.Png, 100));
            stream.Position = 0;
            var upload = new FormFile(stream, 0, stream.Length, "avatar", "avatar.png");
            var crop = new ImageCropDTO { X = 2, Y = 2, Width = 16, Height = 16 };
            var avatars = app.Services.GetRequiredService<IImageService>();
            var path = await avatars.SaveUserAvatarAsync(upload, "users", crop);
            Assert.StartsWith("Images/users/", path);
            var absolutePath = Path.Combine(root.FullName, path);
            using var codec = SKCodec.Create(absolutePath);
            Assert.Equal(SKEncodedImageFormat.Jpeg, codec.EncodedFormat);
            using var image = SKBitmap.Decode(absolutePath);
            Assert.Equal((512, 512), (image.Width, image.Height));
            Assert.True(image.GetPixel(256, 256).Red > 240);
            Assert.True(image.GetPixel(480, 480).Blue < 16);

            crop.X = int.MaxValue;
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => avatars.SaveUserAvatarAsync(upload, "users", crop));
            using var invalid = new MemoryStream("invalid"u8.ToArray());
            var malformed = new FormFile(invalid, 0, invalid.Length, "avatar", "bad.png");
            await Assert.ThrowsAsync<InvalidDataException>(() => avatars.SaveUserAvatarAsync(malformed, "users", null));
            Assert.Single(root.EnumerateFiles("*.jpg", SearchOption.AllDirectories));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }
}
