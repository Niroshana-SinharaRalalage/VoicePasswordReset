using System.Net.WebSockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using VoicePasswordReset.Infrastructure.VoiceLive;

namespace VoicePasswordReset.Api.Voice;

public static class VoiceEndpointExtensions
{
    public static IEndpointRouteBuilder MapVoiceEndpoint(
        this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(
            "/ws/voice",
            async context =>
            {
                var environment = context.RequestServices.GetRequiredService<IHostEnvironment>();
                if (!VoiceWebSocketAccessPolicy.IsAllowed(
                    environment.IsDevelopment(),
                    context.Request.Host.ToUriComponent(),
                    context.Request.Scheme,
                    context.Connection.RemoteIpAddress,
                    context.Request.Headers.Origin.ToString()))
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }

                if (!context.WebSockets.IsWebSocketRequest)
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    return;
                }

                using var browserSocket =
                    await context.WebSockets.AcceptWebSocketAsync();
                var handler = context.RequestServices
                    .GetRequiredService<VoiceLiveSessionHandler>();
                await handler.HandleAsync(browserSocket, context.RequestAborted);
            })
            .ExcludeFromDescription();

        return endpoints;
    }
}
