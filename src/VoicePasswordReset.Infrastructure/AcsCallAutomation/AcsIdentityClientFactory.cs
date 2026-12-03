using Azure;
using Azure.Communication.Identity;
using Azure.Identity;
using Microsoft.Extensions.Options;

namespace VoicePasswordReset.Infrastructure.AcsCallAutomation;

public sealed class AcsIdentityClientFactory(IOptions<AcsCallAutomationOptions> options)
{
    public const string ProductionEndpoint = "https://lankaconnect-communication-prod.unitedstates.communication.azure.com";

    public (Uri Endpoint, CommunicationIdentityClient Client) CreateProductionClient()
    {
        var settings = options.Value;
        var authentication = settings.Authentication;
        var clientOptions = new CommunicationIdentityClientOptions
        {
            Retry = { MaxRetries = 0 }
        };

        if (authentication.Mode == AcsCallAutomationOptions.ConnectionStringMode)
        {
            var (endpoint, key) = ParseProductionConnectionString(authentication.ConnectionString);
            return (endpoint, new CommunicationIdentityClient(endpoint, new AzureKeyCredential(key), clientOptions));
        }

        if (authentication.Mode == AcsCallAutomationOptions.DefaultCredentialMode)
        {
            var endpoint = VerifyProductionEndpoint(settings.Endpoint);
            var credential = new DefaultAzureCredential(new DefaultAzureCredentialOptions
            {
                ManagedIdentityClientId = string.IsNullOrWhiteSpace(authentication.ManagedIdentityClientId)
                    ? null
                    : authentication.ManagedIdentityClientId
            });
            return (endpoint, new CommunicationIdentityClient(endpoint, credential, clientOptions));
        }

        throw new AcsProductionTargetException("ACS identity authentication mode is invalid.");
    }

    private static (Uri Endpoint, string Key) ParseProductionConnectionString(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new AcsProductionTargetException("ACS connection string configuration is invalid.");
        }

        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var segment in connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = segment.IndexOf('=');
            if (separator <= 0 ||
                !fields.TryAdd(segment[..separator].Trim(), segment[(separator + 1)..].Trim()))
            {
                throw new AcsProductionTargetException("ACS connection string configuration is invalid.");
            }
        }

        if (fields.Count != 2 || !fields.TryGetValue("endpoint", out var value) ||
            !fields.TryGetValue("accesskey", out var key) || string.IsNullOrWhiteSpace(key))
        {
            throw new AcsProductionTargetException("ACS connection string configuration is invalid.");
        }

        return (VerifyProductionEndpoint(value), key);
    }

    private static Uri VerifyProductionEndpoint(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var endpoint) ||
            endpoint.Scheme != Uri.UriSchemeHttps ||
            !string.Equals(endpoint.Host, new Uri(ProductionEndpoint).Host, StringComparison.OrdinalIgnoreCase) ||
            endpoint.Port != 443 || endpoint.AbsolutePath != "/" ||
            !string.IsNullOrEmpty(endpoint.UserInfo) || !string.IsNullOrEmpty(endpoint.Query) ||
            !string.IsNullOrEmpty(endpoint.Fragment))
        {
            throw new AcsProductionTargetException("ACS identity endpoint does not match the required production target.");
        }

        return new Uri(ProductionEndpoint);
    }

    public CommunicationIdentityClient CreateClient()
    {
        var settings = options.Value;
        var authentication = settings.Authentication;
        var clientOptions = new CommunicationIdentityClientOptions
        {
            Retry = { MaxRetries = 0 }
        };

        if (authentication.Mode == AcsCallAutomationOptions.ConnectionStringMode &&
            authentication.HasRequiredCredentials())
        {
            try
            {
                return new CommunicationIdentityClient(authentication.ConnectionString!, clientOptions);
            }
            catch (Exception exception) when (exception is ArgumentException or FormatException or InvalidOperationException)
            {
                throw new InvalidOperationException("ACS connection string configuration is invalid.");
            }
        }

        if (authentication.Mode == AcsCallAutomationOptions.DefaultCredentialMode &&
            Uri.TryCreate(settings.Endpoint, UriKind.Absolute, out var endpoint) &&
            endpoint.Scheme == Uri.UriSchemeHttps)
        {
            var credential = new DefaultAzureCredential(new DefaultAzureCredentialOptions
            {
                ManagedIdentityClientId = string.IsNullOrWhiteSpace(authentication.ManagedIdentityClientId)
                    ? null
                    : authentication.ManagedIdentityClientId
            });
            return new CommunicationIdentityClient(endpoint, credential, clientOptions);
        }

        throw new InvalidOperationException("ACS identity authentication configuration is invalid.");
    }
}

public sealed class AcsProductionTargetException(string message) : InvalidOperationException(message);
