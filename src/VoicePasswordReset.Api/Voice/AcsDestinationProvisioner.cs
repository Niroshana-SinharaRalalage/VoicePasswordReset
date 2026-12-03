using System.Text.Json;
using VoicePasswordReset.Infrastructure.AcsCallAutomation;

namespace VoicePasswordReset.Api.Voice;

public static class AcsDestinationProvisioner
{
    public const string FileName = "acs-browser-identity.local.json";
    public const string ResourceName = "lankaconnect-communication-prod";

    public static string GetOutputPath()
    {
        var localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localData) || !Path.IsPathFullyQualified(localData))
        {
            throw new InvalidOperationException("A local application data directory is required.");
        }

        return Path.Combine(localData, "VoicePasswordReset", FileName);
    }

    public static async Task<int> RunAsync(
        AcsCallAutomationOptions options,
        Uri verifiedEndpoint,
        string outputPath,
        IEnumerable<string> legacyPaths,
        Func<Task<string>> createIdentity,
        TextWriter output,
        TextWriter error,
        Func<Stream, AcsDestinationOutput, Task>? writeOutput = null)
    {
        if (!string.IsNullOrWhiteSpace(options.BrowserCalling.DestinationIdentityId) ||
            File.Exists(outputPath) || legacyPaths.Any(File.Exists))
        {
            await error.WriteLineAsync("A destination identity is already configured or an output file exists. Refusing to create another.");
            return 1;
        }

        string? identityId = null;
        var requestStarted = false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            await using var file = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await output.WriteLineAsync($"Verified ACS resource: {ResourceName}; endpoint: {verifiedEndpoint.GetLeftPart(UriPartial.Authority)}");
            requestStarted = true;
            identityId = await createIdentity();
            await output.WriteLineAsync($"Destination identity ID: {identityId}");
            var result = new AcsDestinationOutput(
                new AcsDestinationConfiguration(new AcsDestinationIdentity(identityId)),
                verifiedEndpoint.GetLeftPart(UriPartial.Authority),
                DateTimeOffset.UtcNow);
            if (writeOutput is null)
            {
                await JsonSerializer.SerializeAsync(file, result);
            }
            else
            {
                await writeOutput(file, result);
            }
            await file.FlushAsync();
        }
        catch (Exception exception)
        {
            await error.WriteLineAsync($"Destination provisioning failed ({exception.GetType().Name}).");
            if (identityId is not null)
            {
                await error.WriteLineAsync($"Identity was created but could not be persisted. Recover destination ID {identityId} from this output; retain the reserved file and do not retry.");
            }
            else if (requestStarted)
            {
                await error.WriteLineAsync("Creation may have succeeded without a returned ID. Retain the reserved file and investigate with Azure support before retrying.");
            }
            else
            {
                await error.WriteLineAsync("No identity creation request was started. Inspect any existing output file before retrying.");
            }
            return 1;
        }

        await output.WriteLineAsync($"Identity saved to {outputPath}. Configure this ID explicitly before another provisioning attempt.");
        return 0;
    }
}

public sealed record AcsDestinationOutput(
    AcsDestinationConfiguration AcsCallAutomation,
    string AcsEndpoint,
    DateTimeOffset CreatedAtUtc);

public sealed record AcsDestinationConfiguration(AcsDestinationIdentity BrowserCalling);

public sealed record AcsDestinationIdentity(string DestinationIdentityId);
