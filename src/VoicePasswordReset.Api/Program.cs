using VoicePasswordReset.Application.Interfaces;
using VoicePasswordReset.Application.Services;
using VoicePasswordReset.Infrastructure.MockIdentity;
using VoicePasswordReset.Infrastructure.Persistence;
using VoicePasswordReset.Infrastructure.MockPasswordReset;
using VoicePasswordReset.Infrastructure.MockTicketing;
using VoicePasswordReset.Infrastructure.VoiceLive;
using VoicePasswordReset.Api.OpenApi;
using VoicePasswordReset.Api.Voice;
using VoicePasswordReset.Infrastructure.AcsCallAutomation;
using VoicePasswordReset.Api;
using Microsoft.Extensions.Options;

var provisionDestination = args is ["acs-provision-destination"];
var builder = WebApplication.CreateBuilder(provisionDestination ? [] : args);

if (provisionDestination)
{
    var options = builder.Configuration.GetSection(AcsCallAutomationOptions.SectionName)
        .Get<AcsCallAutomationOptions>() ?? new AcsCallAutomationOptions();
    try
    {
        var (endpoint, client) = new AcsIdentityClientFactory(Options.Create(options)).CreateProductionClient();
        var legacyPaths = new[]
        {
            Path.Combine(Environment.CurrentDirectory, AcsDestinationProvisioner.FileName),
            Path.Combine(builder.Environment.ContentRootPath, AcsDestinationProvisioner.FileName),
            Path.Combine(builder.Environment.ContentRootPath, "src", "VoicePasswordReset.Api", AcsDestinationProvisioner.FileName)
        };
        Environment.ExitCode = await AcsDestinationProvisioner.RunAsync(
            options, endpoint, AcsDestinationProvisioner.GetOutputPath(), legacyPaths,
            async () => (await client.CreateUserAsync()).Value.Id,
            Console.Out, Console.Error);
    }
    catch (AcsProductionTargetException exception)
    {
        Console.Error.WriteLine($"Destination preflight failed: {exception.Message}");
        Environment.ExitCode = 1;
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine($"Destination preflight failed: {exception.GetType().Name}. Verify the production credential and local output configuration.");
        Environment.ExitCode = 1;
    }
    return;
}
var corsOrigins = builder.Configuration["Cors:AllowedOrigins"]?
    .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
    ?? [];

builder.Services.AddSingleton<IRecoverySessionStore, InMemoryRecoverySessionStore>();

builder.Services.AddScoped<RecoveryOrchestrator>();
builder.Services.AddSingleton<ITicketService, MockTicketService>();

builder.Services.AddSingleton<MockIdentityVerificationService>();

builder.Services.AddSingleton<IIdentityVerificationService>(
    sp => sp.GetRequiredService<MockIdentityVerificationService>());

builder.Services.AddSingleton<IMockInboxService>(
    sp => sp.GetRequiredService<MockIdentityVerificationService>());

builder.Services.AddSingleton<MockPasswordResetService>();

builder.Services.AddSingleton<IPasswordResetService>(
    sp => sp.GetRequiredService<MockPasswordResetService>());

builder.Services.AddSingleton<IMockResetLinkInbox>(
    sp => sp.GetRequiredService<MockPasswordResetService>());

builder.Services
    .AddOptions<VoiceLiveOptions>()
    .BindConfiguration(VoiceLiveOptions.SectionName)
    .Validate(
        options =>
            Uri.TryCreate(options.Endpoint, UriKind.Absolute, out var endpoint) &&
            endpoint.Scheme == Uri.UriSchemeHttps,
        "Voice Live Endpoint must be an absolute HTTPS URI.")
    .Validate(
        options =>
            !string.IsNullOrWhiteSpace(options.Model) &&
            !string.IsNullOrWhiteSpace(options.Voice) &&
            !string.IsNullOrWhiteSpace(options.Instructions),
        "Voice Live Model, Voice and Instructions are required.")
    .ValidateOnStart();

builder.Services.AddSingleton<VoiceLiveClientFactory>();
builder.Services.AddSingleton<VoiceLiveSessionHandler>();

builder.Services
    .AddOptions<AcsCallAutomationOptions>()
    .BindConfiguration(AcsCallAutomationOptions.SectionName)
    .Validate(
        options => !options.BrowserCalling.Enabled ||
            !string.IsNullOrWhiteSpace(options.BrowserCalling.DestinationIdentityId),
        "ACS browser calling requires a destination identity.")
    .Validate(
        options => !options.Enabled ||
            Uri.TryCreate(options.Endpoint, UriKind.Absolute, out var endpoint) &&
            endpoint.Scheme == Uri.UriSchemeHttps &&
            string.IsNullOrEmpty(endpoint.UserInfo) &&
            string.IsNullOrEmpty(endpoint.Query) &&
            string.IsNullOrEmpty(endpoint.Fragment),
        "ACS endpoint must be an absolute HTTPS URI when ACS call automation is enabled.")
    .Validate(
        options => !options.Enabled ||
            Uri.TryCreate(options.CognitiveServicesEndpoint, UriKind.Absolute, out var endpoint) &&
            endpoint.Scheme == Uri.UriSchemeHttps &&
            string.IsNullOrEmpty(endpoint.UserInfo) &&
            string.IsNullOrEmpty(endpoint.Query) &&
            string.IsNullOrEmpty(endpoint.Fragment),
        "ACS Cognitive Services endpoint must be an absolute HTTPS URI when ACS is enabled.")
    .Validate(
        options => !options.Enabled ||
            Uri.TryCreate(
                options.PublicCallbackBaseUrl,
                UriKind.Absolute,
                out var callbackBaseUri) &&
            callbackBaseUri.Scheme == Uri.UriSchemeHttps &&
            callbackBaseUri.AbsolutePath == "/" &&
            string.IsNullOrEmpty(callbackBaseUri.UserInfo) &&
            string.IsNullOrEmpty(callbackBaseUri.Query) &&
            string.IsNullOrEmpty(callbackBaseUri.Fragment),
        "ACS public callback base URL must be an absolute HTTPS URI without a query or fragment.")
    .Validate(
        options => !(options.Enabled || options.BrowserCalling.Enabled) ||
            options.Authentication.HasSupportedMode(),
        "ACS authentication mode must be ConnectionString or DefaultAzureCredential.")
    .Validate(
        options => !(options.Enabled || options.BrowserCalling.Enabled) || options.Authentication.HasRequiredCredentials(),
        "ACS connection string is required when using ConnectionString authentication.")
    .Validate(
        options => !options.BrowserCalling.Enabled ||
            options.Authentication.Mode != AcsCallAutomationOptions.DefaultCredentialMode ||
            Uri.TryCreate(options.Endpoint, UriKind.Absolute, out var endpoint) &&
            endpoint.Scheme == Uri.UriSchemeHttps,
        "ACS identity endpoint must be an absolute HTTPS URI when browser calling uses DefaultAzureCredential.")
    .Validate(
        options => !options.Enabled ||
            !string.IsNullOrWhiteSpace(options.Authentication.ResourceId),
        "ACS resource ID is required for callback authentication.")
    .Validate(
        options => !options.Enabled ||
            Guid.TryParse(options.EventGridAuthentication.TenantId, out var tenantId) &&
            tenantId != Guid.Empty &&
            !string.IsNullOrWhiteSpace(options.EventGridAuthentication.Audience) &&
            Guid.TryParse(options.EventGridAuthentication.SenderApplicationId, out var senderId) &&
            senderId != Guid.Empty &&
            Guid.TryParse(options.EventGridAuthentication.SenderObjectId, out var objectId) &&
            objectId != Guid.Empty,
        "Event Grid tenant, audience, sender application ID and sender object ID are required.")
    .ValidateOnStart();

builder.Services.AddSingleton<AcsCallAutomationClientFactory>();
builder.Services.AddSingleton<AcsIdentityClientFactory>();
builder.Services.AddSingleton<AcsDevelopmentCallers>();
builder.Services.AddSingleton<IAcsCallAutomationOperations, AcsCallAutomationOperations>();
builder.Services.AddSingleton<InMemoryAcsEventDeduplicator>();
builder.Services.AddSingleton<IAcsCallAutomationService, AcsCallAutomationService>();

builder.Services.AddAcsWebhookAuthentication(builder.Configuration);

builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(ApiSwaggerConfiguration.Configure);
builder.Services.AddHealthChecks();
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        policy.WithOrigins(corsOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod();
    });
});

var app = builder.Build();

app.UseWebSockets();

if (app.Environment.IsDevelopment() ||
    builder.Configuration.GetValue<bool>("Swagger:Enabled"))
{
    app.UseSwagger();
    app.UseSwaggerUI();
}


if (app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

// Security headers for the reset page.
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/reset-password"))
    {
        context.Response.Headers["Cache-Control"] = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";

        context.Response.Headers["Content-Security-Policy"] =
            "default-src 'self'; " +
            "script-src 'self'; " +
            "connect-src 'self'; " +
            "object-src 'none'; " +
            "base-uri 'none'; " +
            "frame-ancestors 'none'";
    }
    else if (context.Request.Path.StartsWithSegments("/voice-assistant"))
    {
        context.Response.Headers["Cache-Control"] = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers["X-Content-Type-Options"] = "nosniff";
        context.Response.Headers["Content-Security-Policy"] =
            "default-src 'self'; " +
            "script-src 'self'; " +
            "style-src 'self'; " +
            "connect-src 'self' ws://localhost:* wss://localhost:* ws://127.0.0.1:* wss://127.0.0.1:*; " +
            "object-src 'none'; " +
            "base-uri 'none'; " +
            "frame-ancestors 'none'";
    }

    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();
app.UseCors();
app.UseAuthentication();
app.UseAuthorization();

app.MapHealthChecks("/health");
app.MapVoiceEndpoint();
app.MapAcsBrowserCallingEndpoints();
app.MapControllers();

app.Run();
