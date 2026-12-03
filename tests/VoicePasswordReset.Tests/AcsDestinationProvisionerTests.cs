using System.Text.Json;
using Microsoft.Extensions.Options;
using VoicePasswordReset.Api.Voice;
using VoicePasswordReset.Infrastructure.AcsCallAutomation;

namespace VoicePasswordReset.Tests;

public class AcsDestinationProvisionerTests
{
    private const string Endpoint = AcsIdentityClientFactory.ProductionEndpoint;
    private const string Id = "8:acs:synthetic-destination";

    [Theory]
    [InlineData(Endpoint)]
    [InlineData(Endpoint + "/")]
    public void ProductionEndpoint_IsAcceptedForBothCredentialModes(string endpoint)
    {
        var connection = ConnectionOptions($"endpoint={endpoint};accesskey=dGVzdA==");
        var entra = EntraOptions(endpoint);

        Assert.Equal(Endpoint, new AcsIdentityClientFactory(Options.Create(connection))
            .CreateProductionClient().Endpoint.GetLeftPart(UriPartial.Authority));
        Assert.Equal(Endpoint, new AcsIdentityClientFactory(Options.Create(entra))
            .CreateProductionClient().Endpoint.GetLeftPart(UriPartial.Authority));
    }

    [Theory]
    [InlineData("https://lankaconnect-communication-staging.unitedstates.communication.azure.com")]
    [InlineData("https://other.example.com")]
    [InlineData("http://localhost:5000")]
    [InlineData("")]
    [InlineData("not-a-url")]
    [InlineData(Endpoint + "/path")]
    [InlineData(Endpoint + "?query=value")]
    [InlineData("https://user@lankaconnect-communication-prod.unitedstates.communication.azure.com")]
    public void OtherEndpoints_AreRejectedForBothCredentialModes(string endpoint)
    {
        var connection = ConnectionOptions($"endpoint={endpoint};accesskey=dGVzdA==");
        var entra = EntraOptions(endpoint);

        Assert.Throws<AcsProductionTargetException>(() =>
            new AcsIdentityClientFactory(Options.Create(connection)).CreateProductionClient());
        Assert.Throws<AcsProductionTargetException>(() =>
            new AcsIdentityClientFactory(Options.Create(entra)).CreateProductionClient());
    }

    [Theory]
    [InlineData("accesskey=synthetic-secret")]
    [InlineData("endpoint=synthetic-secret;accesskey=dGVzdA==")]
    [InlineData("endpoint=https://example.com;endpoint=https://lankaconnect-communication-prod.unitedstates.communication.azure.com;accesskey=synthetic-secret")]
    [InlineData("endpoint=https://lankaconnect-communication-prod.unitedstates.communication.azure.com;accesskey=synthetic-secret;extra=value")]
    public void ConnectionString_IsValidatedWithoutLeakingSensitiveValues(string connectionString)
    {
        var options = ConnectionOptions(connectionString, Endpoint);
        var error = Assert.Throws<AcsProductionTargetException>(() =>
            new AcsIdentityClientFactory(Options.Create(options)).CreateProductionClient());

        Assert.DoesNotContain("synthetic-secret", error.ToString());
        Assert.Null(error.InnerException);
    }

    [Fact]
    public void ConfiguredEndpoint_DoesNotOverrideConnectionStringTarget()
    {
        var options = ConnectionOptions("endpoint=https://staging.example.com;accesskey=dGVzdA==", Endpoint);

        Assert.Throws<AcsProductionTargetException>(() =>
            new AcsIdentityClientFactory(Options.Create(options)).CreateProductionClient());
    }

    [Fact]
    public async Task ConfiguredIdentity_PreventsCreation()
    {
        using var directory = new TestDirectory();
        var options = new AcsCallAutomationOptions
        {
            BrowserCalling = new AcsBrowserCallingOptions { DestinationIdentityId = Id }
        };
        var calls = 0;
        var error = new StringWriter();

        var result = await Run(options, directory.OutputPath, [], () => { calls++; return Task.FromResult(Id); }, error: error);

        Assert.Equal(1, result);
        Assert.Equal(0, calls);
        Assert.False(File.Exists(directory.OutputPath));
        Assert.Contains("already configured", error.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExistingOutputOrLegacyFile_PreventsCreationAndIsNotOverwritten(bool legacy)
    {
        using var directory = new TestDirectory();
        var existing = legacy ? directory.LegacyPath : directory.OutputPath;
        await File.WriteAllTextAsync(existing, "existing");
        var calls = 0;

        var result = await Run(new AcsCallAutomationOptions(), directory.OutputPath, [directory.LegacyPath],
            () => { calls++; return Task.FromResult(Id); });

        Assert.Equal(1, result);
        Assert.Equal(0, calls);
        Assert.Equal("existing", await File.ReadAllTextAsync(existing));
    }

    [Fact]
    public async Task SuccessfulCreation_PersistsIdentityEndpointAndTimestampOnly()
    {
        using var directory = new TestDirectory();
        var before = DateTimeOffset.UtcNow;
        var output = new StringWriter();

        var result = await Run(new AcsCallAutomationOptions(), directory.OutputPath, [], () =>
        {
            Assert.Contains(Endpoint, output.ToString());
            Assert.Contains(AcsDestinationProvisioner.ResourceName, output.ToString());
            return Task.FromResult(Id);
        }, output);

        Assert.Equal(0, result);
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(directory.OutputPath));
        var root = json.RootElement;
        Assert.Equal(Id, root.GetProperty("AcsCallAutomation").GetProperty("BrowserCalling").GetProperty("DestinationIdentityId").GetString());
        Assert.Equal(Endpoint, root.GetProperty("AcsEndpoint").GetString());
        Assert.InRange(root.GetProperty("CreatedAtUtc").GetDateTimeOffset(), before, DateTimeOffset.UtcNow);
        Assert.Equal(3, root.EnumerateObject().Count());
    }

    [Fact]
    public async Task PersistenceFailure_ReportsCreatedIdentityAndPreventsRetry()
    {
        using var directory = new TestDirectory();
        var output = new StringWriter();
        var error = new StringWriter();
        var calls = 0;
        var result = await Run(new AcsCallAutomationOptions(), directory.OutputPath, [],
            () => { calls++; return Task.FromResult(Id); }, output, error,
            (_, _) => throw new IOException("synthetic-secret"));

        Assert.Equal(1, result);
        Assert.Equal(1, calls);
        Assert.Contains(Id, output.ToString());
        Assert.Contains(Id, error.ToString());
        Assert.Contains("do not retry", error.ToString());
        Assert.DoesNotContain("synthetic-secret", error.ToString());
        Assert.True(File.Exists(directory.OutputPath));

        var retry = await Run(new AcsCallAutomationOptions(), directory.OutputPath, [],
            () => { calls++; return Task.FromResult(Id); });
        Assert.Equal(1, retry);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task CreationFailure_ReportsUncertainOutcomeWithoutLeakingError()
    {
        using var directory = new TestDirectory();
        var error = new StringWriter();

        var result = await Run(new AcsCallAutomationOptions(), directory.OutputPath, [],
            () => throw new InvalidOperationException("synthetic-secret"), error: error);

        Assert.Equal(1, result);
        Assert.Contains("may have succeeded", error.ToString());
        Assert.DoesNotContain("synthetic-secret", error.ToString());
        Assert.True(File.Exists(directory.OutputPath));
    }

    private static AcsCallAutomationOptions ConnectionOptions(string connectionString, string endpoint = "") =>
        new()
        {
            Endpoint = endpoint,
            Authentication = new AcsCallAutomationAuthenticationOptions { ConnectionString = connectionString }
        };

    private static AcsCallAutomationOptions EntraOptions(string endpoint) =>
        new()
        {
            Endpoint = endpoint,
            Authentication = new AcsCallAutomationAuthenticationOptions
            {
                Mode = AcsCallAutomationOptions.DefaultCredentialMode
            }
        };

    private static Task<int> Run(
        AcsCallAutomationOptions options,
        string path,
        IEnumerable<string> legacyPaths,
        Func<Task<string>> createIdentity,
        TextWriter? output = null,
        TextWriter? error = null,
        Func<Stream, AcsDestinationOutput, Task>? writeOutput = null) =>
        AcsDestinationProvisioner.RunAsync(options, new Uri(Endpoint), path, legacyPaths,
            createIdentity, output ?? TextWriter.Null, error ?? TextWriter.Null, writeOutput);

    private sealed class TestDirectory : IDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), $"acs-provision-test-{Guid.NewGuid():N}");

        public TestDirectory() => Directory.CreateDirectory(_path);

        public string OutputPath => Path.Combine(_path, "output.json");
        public string LegacyPath => Path.Combine(_path, "legacy.json");

        public void Dispose()
        {
            File.Delete(OutputPath);
            File.Delete(LegacyPath);
            Directory.Delete(_path);
        }
    }
}
