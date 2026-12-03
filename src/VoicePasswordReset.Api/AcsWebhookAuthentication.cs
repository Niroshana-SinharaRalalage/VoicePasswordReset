using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

namespace VoicePasswordReset.Api;

public static class AcsWebhookAuthentication
{
    public const string EventGridPolicy = "AcsEventGrid";
    public const string EventGridRole = "AzureEventGridSecureWebhookSubscriber";

    public static IServiceCollection AddAcsWebhookAuthentication(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var tenantId = configuration["AcsCallAutomation:EventGridAuthentication:TenantId"];
        var senderApplicationId = configuration[
            "AcsCallAutomation:EventGridAuthentication:SenderApplicationId"];
        var senderObjectId = configuration[
            "AcsCallAutomation:EventGridAuthentication:SenderObjectId"];

        services.AddAuthentication()
            .AddJwtBearer(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                options.MetadataAddress =
                    "https://acscallautomation.communication.azure.com/calling/.well-known/acsopenidconfiguration";
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = "https://acscallautomation.communication.azure.com",
                    ValidateAudience = true,
                    ValidAudience = configuration["AcsCallAutomation:Authentication:ResourceId"],
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true
                };
            })
            .AddJwtBearer(EventGridPolicy, options =>
            {
                options.Authority = $"https://login.microsoftonline.com/{tenantId}/v2.0";
                options.MapInboundClaims = false;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = $"https://login.microsoftonline.com/{tenantId}/v2.0",
                    ValidateAudience = true,
                    ValidAudience = configuration["AcsCallAutomation:EventGridAuthentication:Audience"],
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true
                };
            });

        services.AddAuthorizationBuilder()
            .AddPolicy(EventGridPolicy, policy =>
            {
                policy.AddAuthenticationSchemes(EventGridPolicy);
                policy.RequireAuthenticatedUser();
                policy.RequireAssertion(context =>
                    Guid.TryParse(tenantId, out var expectedTenant) &&
                    Guid.TryParse(senderApplicationId, out var expectedApplication) &&
                    Guid.TryParse(senderObjectId, out var expectedObject) &&
                    Guid.TryParse(context.User.FindFirst("tid")?.Value, out var actualTenant) &&
                    Guid.TryParse(context.User.FindFirst("azp")?.Value, out var actualApplication) &&
                    Guid.TryParse(context.User.FindFirst("oid")?.Value, out var actualObject) &&
                    actualTenant == expectedTenant &&
                    actualApplication == expectedApplication &&
                    actualObject == expectedObject &&
                    context.User.HasClaim("roles", EventGridRole) &&
                    context.User.HasClaim("ver", "2.0"));
            });
        return services;
    }
}
