using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration.Json;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace SmartMicrobus.API.StartupExtensions;

/// <summary>
/// Loads optional application configuration files and validates required startup settings.
/// </summary>
internal static class StartupConfiguration
{
    private const string ValidateConfigFlag = "--validate-config";
    private const int MinJwtKeyUtf8Bytes = 32;
    private const int MaxJwtExpirationMinutes = 43_200;
    private const int MaxRefreshTokenExpirationMinutes = 525_600;

    public static bool ExtractValidateConfigFlag(string[] args, out string[] remainingArgs)
    {
        remainingArgs = args.Where(arg => !arg.Equals(ValidateConfigFlag, StringComparison.OrdinalIgnoreCase)).ToArray();
        return remainingArgs.Length != args.Length;
    }

    public static void AddApplicationConfiguration(WebApplicationBuilder builder)
    {
        // Keep user secrets, environment and CLI above both sets of JSON files.
        var sources = builder.Configuration.Sources;
        var environmentFile = $"appsettings.{builder.Environment.EnvironmentName}.json";
        var lastSettingsFile = sources.OfType<JsonConfigurationSource>()
            .LastOrDefault(source => source.Path == "appsettings.json" || source.Path == environmentFile);
        var index = lastSettingsFile is null ? 0 : sources.IndexOf(lastSettingsFile) + 1;
        foreach (var name in new[] { "appsettings.json", environmentFile })
        {
            sources.Insert(index++, new JsonConfigurationSource
            {
                FileProvider = builder.Environment.ContentRootFileProvider,
                Path = $"Configurations/{name}",
                Optional = true,
                ReloadOnChange = false
            });
        }
    }

    public static IReadOnlyList<string> Validate(IConfiguration configuration)
    {
        var invalidFields = new List<string>();
        void Check(string field, Func<string?, bool> valid)
        {
            if (!valid(configuration[field]))
                invalidFields.Add(field);
        }

        Check("ConnectionStrings:DefaultConnection", IsValidSqlServerConnectionString);
        Check("Jwt:Issuer", value => !string.IsNullOrWhiteSpace(value));
        if (!IsValidAudiences(configuration.GetSection("Jwt:Audiences")))
            invalidFields.Add("Jwt:Audiences");

        Check("Jwt:Key", IsValidJwtKey);
        Check("Jwt:EXPIRATION_MINUTES", value => IsValidPositiveWholeMinutes(value, MaxJwtExpirationMinutes));
        Check("RefreshToken:EXPIRATION_MINUTES", value => IsValidPositiveWholeMinutes(value, MaxRefreshTokenExpirationMinutes));
        Check("RefreshToken:LONG_EXPIRATION_MINUTES", value => IsValidPositiveWholeMinutes(value, MaxRefreshTokenExpirationMinutes));
        Check("QrToken:AesKey", value => IsValidQrAesKey(value, configuration["Jwt:Key"]));
        Check("Osrm:BaseUrl", IsValidOsrmBaseUrl);
        Check("CustomWhatsApp:ApiUrl", value => TryParseAbsoluteHttpUrl(value, out _));
        Check("CustomWhatsApp:Token", value => !string.IsNullOrWhiteSpace(value) && !value.Contains('\r') && !value.Contains('\n'));
        return invalidFields;
    }

    private static bool IsValidSqlServerConnectionString(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return false;
        }

        try
        {
            var sqlBuilder = new SqlConnectionStringBuilder(connectionString);
            return !string.IsNullOrWhiteSpace(sqlBuilder.DataSource)
                && !string.IsNullOrWhiteSpace(sqlBuilder.InitialCatalog);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException or KeyNotFoundException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool IsValidAudiences(IConfigurationSection section)
    {
        var children = section.GetChildren().ToList();
        if (children.Count == 0)
        {
            return false;
        }

        foreach (var child in children)
        {
            if (!int.TryParse(child.Key, NumberStyles.None, CultureInfo.InvariantCulture, out _) ||
                child.GetChildren().Any() ||
                string.IsNullOrWhiteSpace(child.Value))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidJwtKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        return Encoding.UTF8.GetByteCount(key) >= MinJwtKeyUtf8Bytes;
    }

    private static bool IsValidPositiveWholeMinutes(string? value, int maxInclusive)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        return int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var minutes)
            && minutes >= 1
            && minutes <= maxInclusive;
    }

    private static bool IsValidQrAesKey(string? aesKey, string? jwtKey)
    {
        if (string.IsNullOrWhiteSpace(aesKey) || aesKey.Any(char.IsWhiteSpace))
        {
            return false;
        }

        byte[] decoded;
        try
        {
            decoded = Convert.FromBase64String(aesKey);
        }
        catch (FormatException)
        {
            return false;
        }

        if (decoded.Length is not (16 or 24 or 32))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(jwtKey))
        {
            if (string.Equals(aesKey, jwtKey, StringComparison.Ordinal) ||
                string.Equals(aesKey, jwtKey.Trim(), StringComparison.Ordinal))
            {
                return false;
            }

            var jwtKeyBytes = Encoding.UTF8.GetBytes(jwtKey);
            if (CryptographicOperations.FixedTimeEquals(decoded, jwtKeyBytes))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidOsrmBaseUrl(string? baseUrl)
    {
        if (!TryParseAbsoluteHttpUrl(baseUrl, out var uri))
        {
            return false;
        }

        if (baseUrl!.Contains('?') ||
            baseUrl.Contains('#') ||
            !string.IsNullOrEmpty(uri.Query) ||
            !string.IsNullOrEmpty(uri.Fragment))
        {
            return false;
        }

        return baseUrl.EndsWith("/", StringComparison.Ordinal)
            && uri.AbsolutePath.EndsWith("/", StringComparison.Ordinal);
    }

    private static bool TryParseAbsoluteHttpUrl(string? value, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(value) ||
            !string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            return false;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var parsed))
        {
            return false;
        }

        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(parsed.Host))
        {
            return false;
        }

        uri = parsed;
        return true;
    }
}
