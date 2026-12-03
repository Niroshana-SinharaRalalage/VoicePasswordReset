namespace VoicePasswordReset.Infrastructure.AcsCallAutomation;

public sealed class AcsCallAutomationOptions
{
    public const string SectionName = "AcsCallAutomation";
    public const string DefaultCredentialMode = "DefaultAzureCredential";
    public const string ConnectionStringMode = "ConnectionString";

    public bool Enabled { get; init; }

    public string Endpoint { get; init; } = string.Empty;

    public string CognitiveServicesEndpoint { get; init; } = string.Empty;

    public string PublicCallbackBaseUrl { get; init; } = string.Empty;

    public AcsCallAutomationAuthenticationOptions Authentication { get; init; } = new();

    public AcsEventGridAuthenticationOptions EventGridAuthentication { get; init; } = new();

    public AcsBrowserCallingOptions BrowserCalling { get; init; } = new();

    public Uri CreateCallEventsCallbackUri() =>
        new($"{PublicCallbackBaseUrl.TrimEnd('/')}/api/acs/call-events", UriKind.Absolute);
}

public sealed class AcsBrowserCallingOptions
{
    public bool Enabled { get; init; }

    public string DestinationIdentityId { get; init; } = string.Empty;
}

public sealed class AcsCallAutomationAuthenticationOptions
{
    public string Mode { get; init; } = AcsCallAutomationOptions.ConnectionStringMode;

    public string? ConnectionString { get; init; }

    public string? ManagedIdentityClientId { get; init; }

    public string ResourceId { get; init; } = string.Empty;

    public bool HasSupportedMode() =>
        Mode == AcsCallAutomationOptions.ConnectionStringMode ||
        Mode == AcsCallAutomationOptions.DefaultCredentialMode;

    public bool HasRequiredCredentials() =>
        Mode != AcsCallAutomationOptions.ConnectionStringMode ||
        !string.IsNullOrWhiteSpace(ConnectionString);
}

public sealed class AcsEventGridAuthenticationOptions
{
    public string TenantId { get; init; } = string.Empty;

    public string Audience { get; init; } = string.Empty;

    public string SenderApplicationId { get; init; } = string.Empty;

    public string SenderObjectId { get; init; } = string.Empty;
}
