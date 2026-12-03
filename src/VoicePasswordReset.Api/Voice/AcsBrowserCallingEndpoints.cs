using System.Collections.Concurrent;
using Azure;
using Azure.Communication;
using Azure.Communication.Identity;
using Microsoft.Extensions.Options;
using VoicePasswordReset.Infrastructure.AcsCallAutomation;

namespace VoicePasswordReset.Api.Voice;

public sealed class AcsDevelopmentCallers(AcsIdentityClientFactory factory)
{
    private readonly ConcurrentDictionary<Guid, string> _callers = new();

    public async Task<DevelopmentCaller> CreateAsync(string destination, CancellationToken cancellationToken)
    {
        var response = await factory.CreateClient().CreateUserAndTokenAsync(
            [CommunicationTokenScope.VoIP], TimeSpan.FromHours(1), cancellationToken);
        var (user, token) = response.Value;
        var handle = Guid.NewGuid();
        if (!_callers.TryAdd(handle, user.Id))
        {
            throw new InvalidOperationException("Could not register the temporary caller.");
        }

        return new DevelopmentCaller(handle, user.Id, token.Token, token.ExpiresOn, destination);
    }

    public async Task<bool> DeleteAsync(Guid handle, CancellationToken cancellationToken)
    {
        if (!_callers.TryGetValue(handle, out var id))
        {
            return false;
        }

        await factory.CreateClient().DeleteUserAsync(new CommunicationUserIdentifier(id), cancellationToken);
        _callers.TryRemove(handle, out _);
        return true;
    }
}

public sealed record DevelopmentCaller(
    Guid CleanupHandle,
    string CallerIdentityId,
    string Token,
    DateTimeOffset ExpiresOn,
    string DestinationIdentityId);

public static class AcsBrowserCallingEndpoints
{
    public static bool IsAllowed(HttpContext context, bool isDevelopment, bool enabled)
    {
        var origin = context.Request.Headers.Origin.ToString();
        return enabled &&
            !string.IsNullOrWhiteSpace(origin) &&
            VoiceWebSocketAccessPolicy.IsAllowed(
                isDevelopment,
                context.Request.Host.ToUriComponent(),
                context.Request.Scheme,
                context.Connection.RemoteIpAddress,
                origin);
    }

    public static IEndpointRouteBuilder MapAcsBrowserCallingEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/browser-calling/callers", async (
            HttpContext context,
            IHostEnvironment environment,
            IOptions<AcsCallAutomationOptions> options,
            AcsDevelopmentCallers callers,
            ILogger<AcsDevelopmentCallers> logger) =>
        {
            if (!IsAllowed(context, environment.IsDevelopment(), options.Value.BrowserCalling.Enabled))
            {
                return Results.NotFound();
            }

            context.Response.Headers.CacheControl = "no-store";
            try
            {
                var caller = await callers.CreateAsync(
                    options.Value.BrowserCalling.DestinationIdentityId, context.RequestAborted);
                return Results.Ok(caller);
            }
            catch (RequestFailedException exception)
            {
                logger.LogWarning("Temporary caller creation failed with ACS status {Status}.", exception.Status);
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        }).ExcludeFromDescription();

        endpoints.MapDelete("/api/browser-calling/callers/{handle:guid}", async (
            Guid handle,
            HttpContext context,
            IHostEnvironment environment,
            IOptions<AcsCallAutomationOptions> options,
            AcsDevelopmentCallers callers,
            ILogger<AcsDevelopmentCallers> logger) =>
        {
            if (!IsAllowed(context, environment.IsDevelopment(), options.Value.BrowserCalling.Enabled))
            {
                return Results.NotFound();
            }

            context.Response.Headers.CacheControl = "no-store";
            try
            {
                return await callers.DeleteAsync(handle, context.RequestAborted)
                    ? Results.NoContent()
                    : Results.NotFound();
            }
            catch (RequestFailedException exception)
            {
                logger.LogWarning("Temporary caller deletion failed with ACS status {Status}.", exception.Status);
                return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        }).ExcludeFromDescription();

        return endpoints;
    }
}
