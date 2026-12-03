using Azure.Communication.CallAutomation;
using Azure.Identity;
using Microsoft.Extensions.Options;

namespace VoicePasswordReset.Infrastructure.AcsCallAutomation;

public sealed class AcsCallAutomationClientFactory : IDisposable
{
    private readonly AcsCallAutomationOptions _options;
    private readonly Lazy<CallAutomationClient> _client;

    public AcsCallAutomationClientFactory(IOptions<AcsCallAutomationOptions> options)
    {
        _options = options.Value;
        _client = new Lazy<CallAutomationClient>(CreateConfiguredClient);
    }

    public CallAutomationClient CreateClient()
    {
        if (!_options.Enabled)
        {
            throw new InvalidOperationException("ACS Call Automation is not enabled.");
        }

        return _client.Value;
    }

    private CallAutomationClient CreateConfiguredClient()
    {
        var authentication = _options.Authentication;
        var clientOptions = new CallAutomationClientOptions
        {
            Retry = { MaxRetries = 0 }
        };

        if (authentication.Mode == AcsCallAutomationOptions.ConnectionStringMode)
        {
            if (!authentication.HasRequiredCredentials())
            {
                throw new InvalidOperationException("ACS connection string is required.");
            }

            try
            {
                return new CallAutomationClient(authentication.ConnectionString!, clientOptions);
            }
            catch (Exception exception) when (exception is ArgumentException or FormatException or InvalidOperationException)
            {
                throw new InvalidOperationException("ACS connection string configuration is invalid.");
            }
        }

        if (authentication.Mode == AcsCallAutomationOptions.DefaultCredentialMode)
        {
            var credential = new DefaultAzureCredential(new DefaultAzureCredentialOptions
            {
                ManagedIdentityClientId =
                    string.IsNullOrWhiteSpace(authentication.ManagedIdentityClientId)
                        ? null
                        : authentication.ManagedIdentityClientId
            });
            return new CallAutomationClient(new Uri(_options.Endpoint, UriKind.Absolute), credential, clientOptions);
        }

        throw new InvalidOperationException("ACS authentication mode is not supported.");
    }

    public void Dispose()
    {
        if (_client.IsValueCreated && _client.Value is IDisposable client)
        {
            client.Dispose();
        }
    }
}
