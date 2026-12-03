using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using VoicePasswordReset.Api;

namespace VoicePasswordReset.Tests;

public class AcsWebhookAuthenticationTests
{
    private const string Tenant = "11111111-1111-1111-1111-111111111111";
    private const string Sender = "22222222-2222-2222-2222-222222222222";
    private const string SenderObject = "33333333-3333-3333-3333-333333333333";
    private const string Audience = "44444444-4444-4444-4444-444444444444";
    private const string AcsAudience = "/subscriptions/test/resourceGroups/test/providers/Microsoft.Communication/communicationServices/test";
    private const string EventGridIssuer = "https://login.microsoftonline.com/" + Tenant + "/v2.0";
    private const string AcsIssuer = "https://acscallautomation.communication.azure.com";
    private static readonly SymmetricSecurityKey EventGridKey = new(
        Encoding.UTF8.GetBytes("test-event-grid-signing-key-only-1234567890"));
    private static readonly SymmetricSecurityKey AcsKey = new(
        Encoding.UTF8.GetBytes("test-acs-signing-key-for-tests-only-1234567"));

    [Fact]
    public async Task ValidEventGridToken_AuthenticatesAndAuthorizes()
    {
        using var services = CreateServices();
        var result = await AuthenticateAsync(services, EventGridToken(), AcsWebhookAuthentication.EventGridPolicy);
        Assert.True(result.Succeeded);
        Assert.True((await services.GetRequiredService<IAuthorizationService>()
            .AuthorizeAsync(result.Principal!, null, AcsWebhookAuthentication.EventGridPolicy)).Succeeded);
    }

    [Theory]
    [InlineData("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", SenderObject, AcsWebhookAuthentication.EventGridRole)]
    [InlineData(Sender, "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", AcsWebhookAuthentication.EventGridRole)]
    [InlineData(Sender, SenderObject, "OtherRole")]
    public async Task IncorrectSenderOrRole_IsRejected(string sender, string senderObject, string role)
    {
        using var services = CreateServices();
        var result = await AuthenticateAsync(
            services, EventGridToken(sender, senderObject, role), AcsWebhookAuthentication.EventGridPolicy);
        Assert.True(result.Succeeded);
        Assert.False((await services.GetRequiredService<IAuthorizationService>()
            .AuthorizeAsync(result.Principal!, null, AcsWebhookAuthentication.EventGridPolicy)).Succeeded);
    }

    [Fact]
    public async Task AcsCallbackToken_IsRejectedByEventGridScheme()
    {
        using var services = CreateServices();
        var token = Token(AcsIssuer, AcsAudience, AcsKey, []);
        Assert.True((await AuthenticateAsync(services, token, JwtBearerDefaults.AuthenticationScheme)).Succeeded);
        Assert.False((await AuthenticateAsync(services, token, AcsWebhookAuthentication.EventGridPolicy)).Succeeded);
    }

    [Fact]
    public async Task EventGridToken_IsRejectedByAcsCallbackScheme()
    {
        using var services = CreateServices();
        Assert.False((await AuthenticateAsync(
            services, EventGridToken(), JwtBearerDefaults.AuthenticationScheme)).Succeeded);
    }

    [Fact]
    public async Task ExpiredOrIncorrectlySignedEventGridTokens_AreRejected()
    {
        using var services = CreateServices();
        var expired = Token(EventGridIssuer, Audience, EventGridKey, EventClaims(),
            DateTime.UtcNow.AddMinutes(-10));
        var wrongSignature = Token(EventGridIssuer, Audience, AcsKey, EventClaims());
        Assert.False((await AuthenticateAsync(services, expired, AcsWebhookAuthentication.EventGridPolicy)).Succeeded);
        Assert.False((await AuthenticateAsync(services, wrongSignature, AcsWebhookAuthentication.EventGridPolicy)).Succeeded);
    }

    [Fact]
    public async Task WrongEventGridIssuerAudienceOrTenant_AreRejected()
    {
        using var services = CreateServices();
        var wrongIssuer = Token("https://login.microsoftonline.com/other/v2.0", Audience, EventGridKey, EventClaims());
        var wrongAudience = Token(EventGridIssuer, AcsAudience, EventGridKey, EventClaims());
        var wrongTenantClaims = new[]
        {
            new Claim("tid", "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"), new Claim("azp", Sender),
            new Claim("oid", SenderObject), new Claim("roles", AcsWebhookAuthentication.EventGridRole),
            new Claim("ver", "2.0")
        };
        var wrongTenant = Token(EventGridIssuer, Audience, EventGridKey, wrongTenantClaims);
        Assert.False((await AuthenticateAsync(services, wrongIssuer, AcsWebhookAuthentication.EventGridPolicy)).Succeeded);
        Assert.False((await AuthenticateAsync(services, wrongAudience, AcsWebhookAuthentication.EventGridPolicy)).Succeeded);
        var result = await AuthenticateAsync(services, wrongTenant, AcsWebhookAuthentication.EventGridPolicy);
        Assert.True(result.Succeeded);
        Assert.False((await services.GetRequiredService<IAuthorizationService>()
            .AuthorizeAsync(result.Principal!, null, AcsWebhookAuthentication.EventGridPolicy)).Succeeded);
    }

    private static ServiceProvider CreateServices()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?>
            {
                ["AcsCallAutomation:Authentication:ResourceId"] = AcsAudience,
                ["AcsCallAutomation:EventGridAuthentication:TenantId"] = Tenant,
                ["AcsCallAutomation:EventGridAuthentication:Audience"] = Audience,
                ["AcsCallAutomation:EventGridAuthentication:SenderApplicationId"] = Sender,
                ["AcsCallAutomation:EventGridAuthentication:SenderObjectId"] = SenderObject
            }).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAcsWebhookAuthentication(configuration);
        ConfigureMetadata(services, AcsWebhookAuthentication.EventGridPolicy, EventGridIssuer, EventGridKey);
        ConfigureMetadata(services, JwtBearerDefaults.AuthenticationScheme, AcsIssuer, AcsKey);
        return services.BuildServiceProvider();
    }

    private static void ConfigureMetadata(
        IServiceCollection services, string scheme, string issuer, SecurityKey key)
    {
        services.Configure<JwtBearerOptions>(scheme, options =>
        {
            var metadata = new OpenIdConnectConfiguration { Issuer = issuer };
            metadata.SigningKeys.Add(key);
            options.Configuration = metadata;
        });
    }

    private static async Task<AuthenticateResult> AuthenticateAsync(
        IServiceProvider services, string token, string scheme)
    {
        using var scope = services.CreateScope();
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        context.Request.Headers.Authorization = $"Bearer {token}";
        return await context.AuthenticateAsync(scheme);
    }

    private static string EventGridToken(
        string sender = Sender,
        string senderObject = SenderObject,
        string role = AcsWebhookAuthentication.EventGridRole) =>
        Token(EventGridIssuer, Audience, EventGridKey, EventClaims(sender, senderObject, role));

    private static Claim[] EventClaims(
        string sender = Sender,
        string senderObject = SenderObject,
        string role = AcsWebhookAuthentication.EventGridRole) =>
        [new("tid", Tenant), new("azp", sender), new("oid", senderObject),
         new("roles", role), new("ver", "2.0")];

    private static string Token(
        string issuer, string audience, SecurityKey key, Claim[] claims, DateTime? expires = null)
    {
        var token = new JwtSecurityToken(
            issuer, audience, claims,
            expires: expires ?? DateTime.UtcNow.AddMinutes(10),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        return new JwtSecurityTokenHandler().WriteToken(token);
    }
}
