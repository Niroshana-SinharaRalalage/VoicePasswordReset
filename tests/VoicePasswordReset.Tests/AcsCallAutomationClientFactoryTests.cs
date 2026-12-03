using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using VoicePasswordReset.Api.Controllers;
using VoicePasswordReset.Infrastructure.AcsCallAutomation;

namespace VoicePasswordReset.Tests;

public class AcsCallAutomationClientFactoryTests
{
    [Fact]
    public void DisabledFactory_DoesNotConstructClientAndRejectsExplicitUse()
    {
        var options = Options.Create(new AcsCallAutomationOptions
        {
            Enabled = false,
            Authentication = new AcsCallAutomationAuthenticationOptions
            {
                Mode = AcsCallAutomationOptions.ConnectionStringMode
            }
        });

        using var factory = new AcsCallAutomationClientFactory(options);
        var error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.Equal("ACS Call Automation is not enabled.", error.Message);
    }

    [Fact]
    public void ConnectionStringMode_BindsConfigurationAndCreatesClient()
    {
        var options = BindOptions(new Dictionary<string, string?>
        {
            ["Authentication:Mode"] = "ConnectionString",
            ["Authentication:ConnectionString"] =
                "endpoint=https://example.communication.azure.com/;accesskey=dGVzdC1rZXk="
        });

        Assert.True(options.Authentication.HasSupportedMode());
        Assert.True(options.Authentication.HasRequiredCredentials());
        using var factory = new AcsCallAutomationClientFactory(Options.Create(options));
        Assert.Same(factory.CreateClient(), factory.CreateClient());
    }

    [Fact]
    public void DefaultAzureCredentialMode_CreatesClientWithoutConnectionString()
    {
        var options = BindOptions(new Dictionary<string, string?>
        {
            ["Endpoint"] = "https://example.communication.azure.com/",
            ["Authentication:Mode"] = "DefaultAzureCredential",
            ["Authentication:ManagedIdentityClientId"] = "11111111-1111-1111-1111-111111111111"
        });

        Assert.True(options.Authentication.HasSupportedMode());
        Assert.True(options.Authentication.HasRequiredCredentials());
        using var factory = new AcsCallAutomationClientFactory(Options.Create(options));
        Assert.NotNull(factory.CreateClient());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void MissingConnectionString_IsRejected(string? connectionString)
    {
        var options = BindOptions(new Dictionary<string, string?>
        {
            ["Authentication:Mode"] = "ConnectionString",
            ["Authentication:ConnectionString"] = connectionString
        });

        Assert.False(options.Authentication.HasRequiredCredentials());
        using var factory = new AcsCallAutomationClientFactory(Options.Create(options));
        Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
    }

    [Fact]
    public void UnsupportedMode_IsRejected()
    {
        var options = BindOptions(new Dictionary<string, string?>
        {
            ["Authentication:Mode"] = "Unknown"
        });

        Assert.False(options.Authentication.HasSupportedMode());
        using var factory = new AcsCallAutomationClientFactory(Options.Create(options));
        Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
    }

    [Theory]
    [InlineData("synthetic-sensitive-marker")]
    [InlineData("endpoint=synthetic-sensitive-marker;accesskey=dGVzdA==")]
    public void MalformedConnectionString_IsNotIncludedInException(string connectionString)
    {
        const string sensitiveMarker = "synthetic-sensitive-marker";
        var options = BindOptions(new Dictionary<string, string?>
        {
            ["Authentication:ConnectionString"] = connectionString
        });

        using var factory = new AcsCallAutomationClientFactory(Options.Create(options));
        var error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());
        Assert.DoesNotContain(sensitiveMarker, error.ToString());
        Assert.Null(error.InnerException);
    }

    [Fact]
    public async Task MalformedConnectionString_IsNotIncludedInWebhookLogs()
    {
        const string sensitiveMarker = "synthetic-sensitive-marker";
        var options = BindOptions(new Dictionary<string, string?>
        {
            ["Authentication:ConnectionString"] = sensitiveMarker,
            ["CognitiveServicesEndpoint"] = "https://example.cognitiveservices.azure.com/",
            ["PublicCallbackBaseUrl"] = "https://example.com"
        });
        var wrappedOptions = Options.Create(options);
        using var factory = new AcsCallAutomationClientFactory(wrappedOptions);
        var service = new AcsCallAutomationService(
            new AcsCallAutomationOperations(factory, wrappedOptions),
            new InMemoryAcsEventDeduplicator(),
            wrappedOptions,
            NullLogger<AcsCallAutomationService>.Instance);
        var logger = new RecordingLogger<AcsWebhookController>();
        var controller = new AcsWebhookController(service, wrappedOptions, logger);
        using var payload = JsonDocument.Parse(
            """[{"id":"test","eventType":"Microsoft.Communication.IncomingCall","data":{"incomingCallContext":"test"}}]""");

        var response = Assert.IsType<StatusCodeResult>(
            await controller.IncomingCalls(payload.RootElement, "Notification", CancellationToken.None));

        Assert.Equal(503, response.StatusCode);
        Assert.NotEmpty(logger.Messages);
        Assert.All(logger.Messages, message => Assert.DoesNotContain(sensitiveMarker, message));
    }

    private static AcsCallAutomationOptions BindOptions(Dictionary<string, string?> values)
    {
        values["Enabled"] = "true";
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        using var services = new ServiceCollection()
            .AddOptions()
            .Configure<AcsCallAutomationOptions>(configuration)
            .BuildServiceProvider();
        return services.GetRequiredService<IOptions<AcsCallAutomationOptions>>().Value;
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception) + exception);
    }
}
