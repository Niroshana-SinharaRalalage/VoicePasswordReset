using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.Swagger;
using VoicePasswordReset.Api.Controllers;
using VoicePasswordReset.Api.OpenApi;

namespace VoicePasswordReset.Tests;

public class ApiOpenApiContractTests
{
    [Fact]
    public void GeneratedDocument_ContainsExistingOperationsAndResponseContracts()
    {
        var document = GenerateDocument();

        var expectedOperations = new Dictionary<string, HttpMethod>
        {
            ["/api/acs/call-events"] = HttpMethod.Post,
            ["/api/acs/incoming-calls"] = HttpMethod.Post,
            ["/api/mock-inbox/get-session/{accountId}"] = HttpMethod.Get,
            ["/api/mock-inbox/get-passcode/{sessionId}"] = HttpMethod.Get,
            ["/api/mock-inbox/get-reset-link/{sessionId}"] = HttpMethod.Get,
            ["/api/password-reset/complete"] = HttpMethod.Post,
            ["/api/password-reset/operations/{operationId}"] = HttpMethod.Get,
            ["/api/recovery/start"] = HttpMethod.Post,
            ["/api/recovery/verify"] = HttpMethod.Post,
            ["/api/recovery/{sessionId}/status"] = HttpMethod.Get,
            ["/api/recovery/{sessionId}/request-reset-link"] = HttpMethod.Post,
            ["/api/recovery/{sessionId}/escalate"] = HttpMethod.Post
        };

        Assert.Equal(
            expectedOperations.Keys.OrderBy(path => path),
            document.Paths.Keys.OrderBy(path => path));

        foreach (var (path, method) in expectedOperations)
        {
            var operations = document.Paths[path].Operations
                ?? throw new InvalidOperationException($"No operations were generated for {path}.");
            Assert.Equal(new[] { method }, operations.Keys);
        }

        AssertResponseCodes(
            document,
            "/api/acs/incoming-calls",
            "200",
            "400",
            "401",
            "403",
            "503");
        AssertResponseCodes(
            document,
            "/api/acs/call-events",
            "200",
            "400",
            "401",
            "503");
        var eventGridOperation = GetOperation(document, "/api/acs/incoming-calls", HttpMethod.Post);
        var eventGridHeader = Assert.Single(eventGridOperation.Parameters!,
            parameter => parameter.Name == "aeg-event-type");
        Assert.True(eventGridHeader.Required);
        Assert.Equal(ParameterLocation.Header, eventGridHeader.In);
        AssertResponseCodes(
            document,
            "/api/recovery/start",
            "202",
            "400",
            "503");
        AssertResponseCodes(document, "/api/recovery/verify", "200", "400", "404");
        AssertResponseCodes(document, "/api/recovery/{sessionId}/status", "200", "404");
        AssertResponseCodes(
            document,
            "/api/recovery/{sessionId}/request-reset-link",
            "202",
            "400",
            "409");
        AssertResponseCodes(
            document,
            "/api/recovery/{sessionId}/escalate",
            "202",
            "400");
        AssertResponseCodes(
            document,
            "/api/password-reset/complete",
            "200",
            "400",
            "409");
        AssertResponseCodes(
            document,
            "/api/password-reset/operations/{operationId}",
            "200",
            "401",
            "404",
            "409");
        AssertResponseCodes(
            document,
            "/api/mock-inbox/get-session/{accountId}",
            "200",
            "401",
            "404");
        AssertResponseCodes(
            document,
            "/api/mock-inbox/get-passcode/{sessionId}",
            "200",
            "401",
            "404");
        AssertResponseCodes(
            document,
            "/api/mock-inbox/get-reset-link/{sessionId}",
            "200",
            "401",
            "404");

        var components = document.Components
            ?? throw new InvalidOperationException("The generated document has no components.");
        var schemas = components.Schemas
            ?? throw new InvalidOperationException("The generated document has no schemas.");
        Assert.Contains("MockInboxMessage", schemas.Keys);
        Assert.Contains("MockResetLinkMessage", schemas.Keys);
        Assert.Contains("MockInboxSessionResponse", schemas.Keys);
        Assert.Contains("RecoveryStartedResponse", schemas.Keys);
        Assert.Contains("RecoveryStatusResponse", schemas.Keys);
        Assert.Contains("EscalationAcceptedResponse", schemas.Keys);
        Assert.Contains("PasswordResetCompletedResponse", schemas.Keys);
        Assert.Contains("PasswordResetErrorResponse", schemas.Keys);
        Assert.Contains("ResetConfirmedResponse", schemas.Keys);
        Assert.Contains("ResetPendingResponse", schemas.Keys);
        Assert.Contains("ResetPolicyFailedResponse", schemas.Keys);
        Assert.Contains("ResetOperationNotFoundResponse", schemas.Keys);
        Assert.Contains("ResetStatusUnavailableResponse", schemas.Keys);
        Assert.Contains("ResetIdempotencyConflictResponse", schemas.Keys);
        Assert.Contains("ResetTokenUsedResponse", schemas.Keys);
        Assert.Contains("AcsSubscriptionValidationResponse", schemas.Keys);

        var operationStatus = GetOperation(
            document,
            "/api/password-reset/operations/{operationId}",
            HttpMethod.Get);
        var responses = operationStatus.Responses
            ?? throw new InvalidOperationException("The status operation has no responses.");
        AssertOneOfCount(responses["200"], 3);
        AssertOneOfCount(responses["404"], 2);
        AssertOneOfCount(responses["409"], 2);
    }

    [Fact]
    public void GeneratedDocument_RequiresSensitiveHeadersWithoutExamples()
    {
        var document = GenerateDocument();

        foreach (var path in new[]
        {
            "/api/mock-inbox/get-session/{accountId}",
            "/api/mock-inbox/get-passcode/{sessionId}",
            "/api/mock-inbox/get-reset-link/{sessionId}"
        })
        {
            var operation = GetOperation(document, path, HttpMethod.Get);
            var responses = operation.Responses
                ?? throw new InvalidOperationException("The operation has no responses.");
            Assert.Null(responses["401"].Content);
            Assert.Null(responses["404"].Content);

            var parameters = operation.Parameters
                ?? throw new InvalidOperationException("The operation has no parameters.");
            var header = Assert.Single(
                parameters,
                parameter => parameter.Name == "X-Mock-Inbox-Key");

            Assert.Equal(ParameterLocation.Header, header.In);
            Assert.True(header.Required);
            Assert.Contains(
                "shared key",
                header.Description ?? string.Empty,
                StringComparison.OrdinalIgnoreCase);
            Assert.Null(header.Example);
        }

        var statusOperation = GetOperation(
            document,
            "/api/password-reset/operations/{operationId}",
            HttpMethod.Get);
        var statusParameters = statusOperation.Parameters
            ?? throw new InvalidOperationException("The operation has no parameters.");
        var authorization = Assert.Single(
            statusParameters,
            parameter => parameter.Name == "Authorization");

        Assert.Equal(ParameterLocation.Header, authorization.In);
        Assert.True(authorization.Required);
        Assert.Contains("ResetToken <token>", authorization.Description ?? string.Empty);
        Assert.Null(authorization.Example);
    }

    [Fact]
    public void GeneratedDocument_DescribesRequestRequirementsAndValidation()
    {
        var document = GenerateDocument();

        var start = GetSchema(document, "StartRecoveryRequest");
        var startRequired = start.Required
            ?? throw new InvalidOperationException("The start request has no required properties.");
        Assert.Contains("accountId", startRequired);
        Assert.Equal(1, GetProperty(start, "accountId").MinLength);
        Assert.Equal(@"\S", GetProperty(start, "accountId").Pattern);

        var verify = GetSchema(document, "VerifyCodeRequest");
        var verifyRequired = verify.Required
            ?? throw new InvalidOperationException("The verify request has no required properties.");
        Assert.Contains("sessionId", verifyRequired);
        Assert.Contains("code", verifyRequired);
        Assert.Equal(6, GetProperty(verify, "code").MinLength);
        Assert.Equal(6, GetProperty(verify, "code").MaxLength);
        Assert.Null(GetProperty(verify, "code").Pattern);
        Assert.Contains(
            ".NET char.IsDigit",
            GetProperty(verify, "code").Description);

        var resetLink = GetSchema(document, "RequestResetLinkRequest");
        var resetLinkRequired = resetLink.Required
            ?? throw new InvalidOperationException("The reset-link request has no required properties.");
        Assert.Contains("operationId", resetLinkRequired);
        var operationId = GetProperty(resetLink, "operationId");
        Assert.NotNull(operationId.Description);
        Assert.Contains(
            "non-empty GUID",
            operationId.Description);

        var escalation = GetSchema(document, "EscalationRequestDto");
        var escalationRequired = escalation.Required
            ?? throw new InvalidOperationException("The escalation request has no required properties.");
        Assert.Contains("reason", escalationRequired);
        var reasonPattern = GetProperty(escalation, "reason").Pattern
            ?? throw new InvalidOperationException("The escalation reason has no pattern.");
        Assert.All(
            new[]
            {
                "CallerRequestedHuman",
                "VerificationExhausted",
                "ResetLinkExpired",
                "BrowserUnavailable",
                "RecoveryAbandoned"
            },
            reason => Assert.Matches(reasonPattern, reason));
        Assert.DoesNotMatch(reasonPattern, "UnsupportedReason");

        var reset = GetSchema(document, "CompletePasswordResetRequest");
        var resetRequired = reset.Required
            ?? throw new InvalidOperationException("The reset request has no required properties.");
        Assert.Contains("token", resetRequired);
        Assert.Contains("newPassword", resetRequired);
        Assert.Contains("operationId", resetRequired);
        Assert.Equal(1, GetProperty(reset, "token").MinLength);
        Assert.Equal(1, GetProperty(reset, "newPassword").MinLength);
        var newPassword = GetProperty(reset, "newPassword");
        Assert.NotNull(newPassword.Description);
        Assert.Contains(
            "at least 12 characters",
            newPassword.Description);
        Assert.Contains("PASSWORD_POLICY_FAILED", newPassword.Description);
    }

    private static OpenApiDocument GenerateDocument()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services
            .AddControllers()
            .AddApplicationPart(typeof(RecoveryController).Assembly);
        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddSwaggerGen(ApiSwaggerConfiguration.Configure);

        using var app = builder.Build();
        return app.Services
            .GetRequiredService<ISwaggerProvider>()
            .GetSwagger("v1");
    }

    private static void AssertResponseCodes(
        OpenApiDocument document,
        string path,
        params string[] expectedCodes)
    {
        var operations = document.Paths[path].Operations
            ?? throw new InvalidOperationException($"No operations were generated for {path}.");
        var operation = Assert.Single(operations).Value;

        var responses = operation.Responses
            ?? throw new InvalidOperationException($"No responses were generated for {path}.");
        Assert.Equal(
            expectedCodes.OrderBy(code => code),
            responses.Keys.OrderBy(code => code));

        foreach (var response in responses.Values)
        {
            var content = response.Content;
            if (content is null)
            {
                continue;
            }

            foreach (var mediaType in content.Values)
            {
                Assert.Null(mediaType.Example);
                Assert.True(mediaType.Examples is null || mediaType.Examples.Count == 0);
            }
        }
    }

    private static OpenApiOperation GetOperation(
        OpenApiDocument document,
        string path,
        HttpMethod method)
    {
        var operations = document.Paths[path].Operations
            ?? throw new InvalidOperationException($"No operations were generated for {path}.");
        return operations[method];
    }

    private static OpenApiSchema GetSchema(
        OpenApiDocument document,
        string name)
    {
        var components = document.Components
            ?? throw new InvalidOperationException("The generated document has no components.");
        var schemas = components.Schemas
            ?? throw new InvalidOperationException("The generated document has no schemas.");
        return Assert.IsType<OpenApiSchema>(schemas[name]);
    }

    private static OpenApiSchema GetProperty(
        OpenApiSchema schema,
        string name)
    {
        var properties = schema.Properties
            ?? throw new InvalidOperationException("The schema has no properties.");
        return Assert.IsType<OpenApiSchema>(properties[name]);
    }

    private static void AssertOneOfCount(IOpenApiResponse response, int expected)
    {
        var content = response.Content
            ?? throw new InvalidOperationException("The response has no content.");
        Assert.NotEmpty(content);
        foreach (var mediaType in content.Values)
        {
            var schema = Assert.IsType<OpenApiSchema>(mediaType.Schema);
            Assert.Equal(expected, schema.OneOf!.Count);
        }
    }
}
