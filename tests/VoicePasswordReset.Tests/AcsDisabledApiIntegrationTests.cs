using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using VoicePasswordReset.Api.Controllers;

namespace VoicePasswordReset.Tests;

public class AcsDisabledApiIntegrationTests
{
    [Fact]
    public async Task DisabledWithoutConnectionString_StartsAndPreservesExistingFlows()
    {
        await using var api = StartApi(enabled: false);
        using var client = new HttpClient { BaseAddress = await api.ListeningAddress() };

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        var swagger = await client.GetAsync("/swagger/v1/swagger.json");
        Assert.Equal(HttpStatusCode.OK, swagger.StatusCode);
        var paths = (await ReadJson(swagger)).GetProperty("paths");
        Assert.True(paths.TryGetProperty("/api/mock-inbox/get-session/{accountId}", out _));
        Assert.True(paths.TryGetProperty("/api/mock-inbox/get-passcode/{sessionId}", out _));
        Assert.True(paths.TryGetProperty("/api/mock-inbox/get-reset-link/{sessionId}", out _));

        var resetPage = await client.GetStringAsync("/reset-password/");
        Assert.Contains("resetForm", resetPage);
        Assert.Contains("/reset-password/reset.js", resetPage);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/reset-password/reset.js")).StatusCode);

        var voicePage = await client.GetStringAsync("/voice-assistant/");
        var scriptPath = Regex.Match(voicePage, "src=\"(?<path>/voice-assistant/assets/[^\"]+\\.js)\"")
            .Groups["path"].Value;
        Assert.NotEmpty(scriptPath);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(scriptPath)).StatusCode);
        var callerPage = await client.GetStringAsync("/acs-calling/");
        var callerScriptPath = Regex.Match(callerPage, "src=\"(?<path>/acs-calling/assets/[^\"]+\\.js)\"")
            .Groups["path"].Value;
        Assert.NotEmpty(callerScriptPath);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(callerScriptPath)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/ws/voice")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync($"/api/recovery/{Guid.NewGuid()}/status")).StatusCode);

        var protectedPaths = new[]
        {
            "/api/mock-inbox/get-session/synthetic-account",
            $"/api/mock-inbox/get-passcode/{Guid.NewGuid()}",
            $"/api/mock-inbox/get-reset-link/{Guid.NewGuid()}"
        };
        foreach (var path in protectedPaths)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path)).StatusCode);
        }

        client.DefaultRequestHeaders.Add("X-Mock-Inbox-Key", "wrong-key");
        foreach (var path in protectedPaths)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(path)).StatusCode);
        }
        client.DefaultRequestHeaders.Remove("X-Mock-Inbox-Key");
        client.DefaultRequestHeaders.Add("X-Mock-Inbox-Key", "synthetic-test-inbox-key");
        foreach (var path in protectedPaths)
        {
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/mock-inbox/get-session/unknown-account")).StatusCode);
        var earlier = await client.PostAsJsonAsync("/api/recovery/start", new { accountId = "synthetic-account" });
        Assert.Equal(HttpStatusCode.Accepted, earlier.StatusCode);
        var earlierSessionId = (await ReadJson(earlier)).GetProperty("sessionId").GetGuid();
        var start = await client.PostAsJsonAsync("/api/recovery/start", new { accountId = "synthetic-account" });
        Assert.Equal(HttpStatusCode.Accepted, start.StatusCode);
        var sessionId = (await ReadJson(start)).GetProperty("sessionId").GetGuid();
        client.DefaultRequestHeaders.Remove("X-Mock-Inbox-Key");
        var status = await client.GetAsync($"/api/recovery/{sessionId}/status");
        Assert.Equal(HttpStatusCode.OK, status.StatusCode);
        Assert.True(status.Headers.CacheControl?.NoStore);
        var statusBody = await ReadJson(status);
        Assert.Equal(sessionId, statusBody.GetProperty("sessionId").GetGuid());
        Assert.Equal("RESET_NOT_CONFIRMED", statusBody.GetProperty("code").GetString());
        Assert.Equal(2, statusBody.EnumerateObject().Count());
        client.DefaultRequestHeaders.Add("X-Mock-Inbox-Key", "synthetic-test-inbox-key");
        var lookup = await client.GetAsync("/api/mock-inbox/get-session/synthetic-account");
        Assert.Equal(HttpStatusCode.OK, lookup.StatusCode);
        Assert.True(lookup.Headers.CacheControl?.NoStore);
        var lookupBody = await ReadJson(lookup);
        Assert.Equal(sessionId, lookupBody.GetProperty("sessionId").GetGuid());
        Assert.Single(lookupBody.EnumerateObject());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/mock-inbox/{sessionId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/mock-inbox/reset-link/{sessionId}")).StatusCode);

        var inbox = await client.GetAsync($"/api/mock-inbox/get-passcode/{sessionId}");
        Assert.Equal(HttpStatusCode.OK, inbox.StatusCode);
        Assert.True(inbox.Headers.CacheControl?.NoStore);
        var code = (await ReadJson(inbox)).GetProperty("code").GetString();
        var verify = await client.PostAsJsonAsync("/api/recovery/verify", new { sessionId, code });
        Assert.Equal(HttpStatusCode.OK, verify.StatusCode);

        var link = await client.PostAsJsonAsync(
            $"/api/recovery/{sessionId}/request-reset-link", new { operationId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Accepted, link.StatusCode);
        var resetInbox = await client.GetAsync($"/api/mock-inbox/get-reset-link/{sessionId}");
        Assert.Equal(HttpStatusCode.OK, resetInbox.StatusCode);
        Assert.True(resetInbox.Headers.CacheControl?.NoStore);
        var resetUrl = (await ReadJson(resetInbox)).GetProperty("resetUrl").GetString();
        Assert.NotNull(resetUrl);
        var fragment = new Uri(resetUrl).Fragment;
        Assert.StartsWith("#token=", fragment);
        var token = Uri.UnescapeDataString(fragment["#token=".Length..]);

        var rejected = await client.PostAsJsonAsync(
            "/api/password-reset/complete",
            new { token, newPassword = "weak", operationId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Equal("RESET_NOT_CONFIRMED",
            (await ReadJson(await client.GetAsync($"/api/recovery/{sessionId}/status")))
                .GetProperty("code").GetString());

        var complete = await client.PostAsJsonAsync(
            "/api/password-reset/complete",
            new { token, newPassword = "SyntheticPassword123!", operationId = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.OK, complete.StatusCode);
        Assert.Equal("RESET_COMPLETED", (await ReadJson(complete)).GetProperty("code").GetString());
        client.DefaultRequestHeaders.Remove("X-Mock-Inbox-Key");
        Assert.Equal("RESET_CONFIRMED",
            (await ReadJson(await client.GetAsync($"/api/recovery/{sessionId}/status")))
                .GetProperty("code").GetString());
        Assert.Equal("RESET_NOT_CONFIRMED",
            (await ReadJson(await client.GetAsync($"/api/recovery/{earlierSessionId}/status")))
                .GetProperty("code").GetString());
        client.DefaultRequestHeaders.Add("X-Mock-Inbox-Key", "synthetic-test-inbox-key");
        var remaining = await client.GetAsync("/api/mock-inbox/get-session/synthetic-account");
        Assert.Equal(earlierSessionId, (await ReadJson(remaining)).GetProperty("sessionId").GetGuid());
    }

    [Fact]
    public async Task EnabledWithoutConnectionString_FailsStartupWithSafeError()
    {
        await using var api = StartApi(enabled: true);
        await api.WaitForExit();

        Assert.NotEqual(0, api.ExitCode);
        Assert.Contains(
            "ACS connection string is required when using ConnectionString authentication.",
            api.Output);
    }

    [Fact]
    public async Task BrowserCallerEndpoint_IsUnavailableInProductionEvenWhenEnabled()
    {
        await using var api = StartApi(enabled: false, browserEnabled: true);
        using var client = new HttpClient { BaseAddress = await api.ListeningAddress() };
        client.DefaultRequestHeaders.Add("Origin", client.BaseAddress!.GetLeftPart(UriPartial.Authority));
        var response = await client.PostAsync("/api/browser-calling/callers", null);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private static async Task<JsonElement> ReadJson(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }

    private static ApiProcess StartApi(bool enabled, bool browserEnabled = false)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "VoicePasswordReset.sln")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = Path.Combine(directory.FullName, "src", "VoicePasswordReset.Api"),
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        start.ArgumentList.Add(typeof(AcsWebhookController).Assembly.Location);
        foreach (var key in start.Environment.Keys
            .Where(key => key.StartsWith("AcsCallAutomation__", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            start.Environment.Remove(key);
        }

        start.Environment["DOTNET_ENVIRONMENT"] = "Production";
        start.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        start.Environment["ASPNETCORE_URLS"] = "http://127.0.0.1:0";
        start.Environment["Logging__LogLevel__Microsoft.Hosting.Lifetime"] = "Information";
        start.Environment["MockInbox__AccessKey"] = "synthetic-test-inbox-key";
        start.Environment["Swagger__Enabled"] = "true";
        start.Environment["AcsCallAutomation__Enabled"] = enabled.ToString();
        start.Environment["AcsCallAutomation__BrowserCalling__Enabled"] = browserEnabled.ToString();
        start.Environment["AcsCallAutomation__BrowserCalling__DestinationIdentityId"] = "8:acs:synthetic";
        if (browserEnabled)
        {
            start.Environment["AcsCallAutomation__Authentication__ConnectionString"] =
                "endpoint=https://acs.example.test;accesskey=dGVzdA==";
        }
        start.Environment["AcsCallAutomation__Authentication__Mode"] = "ConnectionString";
        if (enabled)
        {
            start.Environment["AcsCallAutomation__Endpoint"] = "https://example.communication.azure.com";
            start.Environment["AcsCallAutomation__CognitiveServicesEndpoint"] = "https://example.cognitiveservices.azure.com";
            start.Environment["AcsCallAutomation__PublicCallbackBaseUrl"] = "https://example.com";
            start.Environment["AcsCallAutomation__Authentication__ResourceId"] = "/subscriptions/test/resourceGroups/test/providers/Microsoft.Communication/communicationServices/test";
            start.Environment["AcsCallAutomation__EventGridAuthentication__TenantId"] = "11111111-1111-1111-1111-111111111111";
            start.Environment["AcsCallAutomation__EventGridAuthentication__Audience"] = "22222222-2222-2222-2222-222222222222";
            start.Environment["AcsCallAutomation__EventGridAuthentication__SenderApplicationId"] = "33333333-3333-3333-3333-333333333333";
            start.Environment["AcsCallAutomation__EventGridAuthentication__SenderObjectId"] = "44444444-4444-4444-4444-444444444444";
        }

        return new ApiProcess(start);
    }

    private sealed class ApiProcess : IAsyncDisposable
    {
        private readonly Process _process;
        private readonly StringBuilder _output = new();
        private readonly TaskCompletionSource<Uri> _address = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ApiProcess(ProcessStartInfo start)
        {
            _process = new Process { StartInfo = start, EnableRaisingEvents = true };
            _process.OutputDataReceived += RecordOutput;
            _process.ErrorDataReceived += RecordOutput;
            _process.Exited += (_, _) => _address.TrySetException(
                new InvalidOperationException("The API exited before listening."));
            _process.Start();
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();
        }

        public int ExitCode => _process.ExitCode;

        public string Output
        {
            get { lock (_output) return _output.ToString(); }
        }

        public Task<Uri> ListeningAddress() => _address.Task.WaitAsync(TimeSpan.FromSeconds(60));

        public async Task WaitForExit()
        {
            await _process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
            _process.WaitForExit();
        }

        private void RecordOutput(object sender, DataReceivedEventArgs args)
        {
            if (args.Data is not { } line)
            {
                return;
            }

            lock (_output) _output.AppendLine(line);
            const string prefix = "Now listening on: ";
            var index = line.IndexOf(prefix, StringComparison.Ordinal);
            if (index >= 0 && Uri.TryCreate(line[(index + prefix.Length)..].Trim(), UriKind.Absolute, out var address))
            {
                _address.TrySetResult(address);
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                await _process.WaitForExitAsync();
            }

            _process.Dispose();
        }
    }
}
