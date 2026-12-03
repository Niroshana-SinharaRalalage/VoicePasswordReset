using Azure.AI.VoiceLive;
using Azure.Identity;
using Microsoft.Extensions.Options;

namespace VoicePasswordReset.Infrastructure.VoiceLive;

public sealed class VoiceLiveClientFactory
{
    private readonly DefaultAzureCredential _credential = new();
    private readonly Uri _endpoint;

    public VoiceLiveClientFactory(IOptions<VoiceLiveOptions> options)
    {
        _endpoint = new Uri(options.Value.Endpoint, UriKind.Absolute);
    }

    public VoiceLiveClient CreateClient() => new(_endpoint, _credential);
}
