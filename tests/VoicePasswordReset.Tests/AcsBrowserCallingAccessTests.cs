using System.Net;
using Microsoft.AspNetCore.Http;
using VoicePasswordReset.Api.Voice;

namespace VoicePasswordReset.Tests;

public class AcsBrowserCallingAccessTests
{
    [Theory]
    [InlineData(true, true, "127.0.0.1", "localhost:5262", "http://localhost:5262", true)]
    [InlineData(false, true, "127.0.0.1", "localhost:5262", "http://localhost:5262", false)]
    [InlineData(true, false, "127.0.0.1", "localhost:5262", "http://localhost:5262", false)]
    [InlineData(true, true, "192.0.2.1", "localhost:5262", "http://localhost:5262", false)]
    [InlineData(true, true, "127.0.0.1", "example.test", "http://example.test", false)]
    [InlineData(true, true, "127.0.0.1", "localhost:5262", "http://attacker.example", false)]
    [InlineData(true, true, "127.0.0.1", "localhost:5262", "", false)]
    public void CallerEndpoint_RequiresDevelopmentLoopbackAndMatchingOrigin(
        bool development, bool enabled, string remote, string host, string origin, bool expected)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(remote);
        context.Request.Host = HostString.FromUriComponent(host);
        context.Request.Scheme = "http";
        context.Request.Headers.Origin = origin;

        Assert.Equal(expected, AcsBrowserCallingEndpoints.IsAllowed(context, development, enabled));
    }
}
