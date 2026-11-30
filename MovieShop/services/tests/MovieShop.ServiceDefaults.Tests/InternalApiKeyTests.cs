using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace MovieShop.ServiceDefaults.Tests;

public class InternalApiKeyTests
{
    private const string Key = "TestOnly_internal_key";

    private static AuthorizationFilterContext Context(string? configuredKey, string? headerValue, bool exempt = false)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [InternalApiKey.ConfigKey] = configuredKey })
            .Build();

        var http = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().AddSingleton<IConfiguration>(config).BuildServiceProvider()
        };
        if (headerValue != null)
            http.Request.Headers[InternalApiKey.HeaderName] = headerValue;

        var action = new ActionDescriptor
        {
            EndpointMetadata = exempt ? [new AllowWithoutInternalApiKeyAttribute()] : []
        };
        return new AuthorizationFilterContext(new ActionContext(http, new RouteData(), action), []);
    }

    private static IActionResult? Run(AuthorizationFilterContext context)
    {
        new RequireInternalApiKeyAttribute().OnAuthorization(context);
        return context.Result;
    }

    [Fact]
    public void MatchingKey_IsAllowed()
        => Assert.Null(Run(Context(Key, Key)));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("wrong-key")]
    public void MissingOrWrongKey_Is401(string? header)
        => Assert.IsType<UnauthorizedResult>(Run(Context(Key, header)));

    [Fact]
    public void UnconfiguredService_RejectsEveryRequest()
    {
        // Fail-closed: kulcs nélkül egy üres fejléc sem „egyezik”
        Assert.IsType<UnauthorizedResult>(Run(Context(null, "")));
        Assert.IsType<UnauthorizedResult>(Run(Context(null, "anything")));
    }

    [Fact]
    public void ExemptEndpoint_SkipsTheCheck()
        => Assert.Null(Run(Context(Key, null, exempt: true)));

    [Fact]
    public void AddTo_SetsHeaderOnlyWhenConfigured()
    {
        var configured = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [InternalApiKey.ConfigKey] = Key }).Build();
        var empty = new ConfigurationBuilder().Build();

        using var withKey = new HttpClient();
        InternalApiKey.AddTo(withKey, configured);
        Assert.Equal(Key, withKey.DefaultRequestHeaders.GetValues(InternalApiKey.HeaderName).Single());

        using var withoutKey = new HttpClient();
        InternalApiKey.AddTo(withoutKey, empty);
        Assert.False(withoutKey.DefaultRequestHeaders.Contains(InternalApiKey.HeaderName));
    }
}
