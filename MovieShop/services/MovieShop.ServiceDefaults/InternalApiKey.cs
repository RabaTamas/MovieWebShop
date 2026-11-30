using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace MovieShop.ServiceDefaults;

/// <summary>
/// A szolgáltatások közötti (/api/internal/…) végpontok védelme közös kulccsal.
///
/// A gateway ezeket az útvonalakat nem teszi közzé, de a felhőben (Azure Container Apps
/// Express környezet) a szolgáltatások egymást csak a nyilvános URL-jükön érhetik el,
/// így a belső végpontok is elérhetők lennének kívülről. Ezért a hívó szolgáltatás az
/// <see cref="HeaderName"/> fejlécben elküldi a közös kulcsot (InternalApi:Key), és a
/// végpont csak egyező kulccsal szolgálja ki a kérést.
/// </summary>
public static class InternalApiKey
{
    public const string HeaderName = "X-Internal-Key";
    public const string ConfigKey = "InternalApi:Key";

    /// <summary>A kimenő kéréshez adja a kulcsot, ha be van állítva.</summary>
    public static void AddTo(HttpClient client, IConfiguration configuration)
    {
        var key = configuration[ConfigKey];
        if (!string.IsNullOrEmpty(key))
            client.DefaultRequestHeaders.Add(HeaderName, key);
    }

    /// <summary>Időben állandó összehasonlítás, hogy a válaszidőből ne lehessen a kulcsra következtetni.</summary>
    public static bool Matches(string? expected, string? provided)
    {
        if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(provided))
            return false;

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(provided));
    }
}

/// <summary>
/// Csak a közös belső kulccsal érkező kérést engedi át. Ha a szolgáltatásban nincs kulcs
/// beállítva, minden kérést elutasít (fail-closed): egy elfelejtett beállítás így nem
/// teheti a belső végpontokat nyilvánossá.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
public sealed class RequireInternalApiKeyAttribute : Attribute, IAuthorizationFilter
{
    public void OnAuthorization(AuthorizationFilterContext context)
    {
        // A végpont saját kivétele (pl. az adminisztrátori JWT-vel védett republish)
        if (context.ActionDescriptor.EndpointMetadata.OfType<AllowWithoutInternalApiKeyAttribute>().Any())
            return;

        var configuration = context.HttpContext.RequestServices.GetRequiredService<IConfiguration>();
        var provided = context.HttpContext.Request.Headers[InternalApiKey.HeaderName].ToString();

        if (!InternalApiKey.Matches(configuration[InternalApiKey.ConfigKey], provided))
            context.Result = new UnauthorizedResult();
    }
}

/// <summary>
/// Kivétel a <see cref="RequireInternalApiKeyAttribute"/> alól olyan belső végpontnál,
/// amelyet nem szolgáltatás, hanem adminisztrátor hív a saját JWT-jével.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class AllowWithoutInternalApiKeyAttribute : Attribute;
