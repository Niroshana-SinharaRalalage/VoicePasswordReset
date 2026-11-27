using VoicePasswordReset.Application.Interfaces;
using VoicePasswordReset.Application.Services;
using VoicePasswordReset.Infrastructure.MockIdentity;
using VoicePasswordReset.Infrastructure.Persistence;
using VoicePasswordReset.Infrastructure.MockPasswordReset;
using VoicePasswordReset.Infrastructure.MockTicketing;

var builder = WebApplication.CreateBuilder(args);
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



builder.Services.AddControllers();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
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

    await next();
});

app.UseDefaultFiles();
app.UseStaticFiles();
app.UseCors();

app.MapHealthChecks("/health");
app.MapControllers();

app.Run();
