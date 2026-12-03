using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;
using VoicePasswordReset.Api.Controllers;

namespace VoicePasswordReset.Api.OpenApi;

public static class ApiSwaggerConfiguration
{
    public static void Configure(SwaggerGenOptions options)
    {
        options.SupportNonNullableReferenceTypes();
        options.SchemaFilter<RequestSchemaFilter>();
        options.OperationFilter<ApiContractOperationFilter>();
    }
}

public sealed class RequestSchemaFilter : ISchemaFilter
{
    private static readonly string[] AllowedEscalationReasons =
    [
        "CallerRequestedHuman",
        "VerificationExhausted",
        "ResetLinkExpired",
        "BrowserUnavailable",
        "RecoveryAbandoned"
    ];

    public void Apply(IOpenApiSchema schema, SchemaFilterContext context)
    {
        if (context.Type != typeof(StartRecoveryRequest) &&
            context.Type != typeof(RecoveryController.VerifyCodeRequest) &&
            context.Type != typeof(RequestResetLinkRequest) &&
            context.Type != typeof(RecoveryController.EscalationRequestDto) &&
            context.Type != typeof(CompletePasswordResetRequest))
        {
            return;
        }

        OpenApiSchema mutableSchema;
        if (schema is OpenApiSchema directSchema)
        {
            mutableSchema = directSchema;
        }
        else if (schema is OpenApiSchemaReference reference &&
            !string.IsNullOrWhiteSpace(reference.Id) &&
            context.SchemaRepository.Schemas.TryGetValue(
                reference.Id,
                out var referencedSchema) &&
            referencedSchema is OpenApiSchema resolvedSchema)
        {
            mutableSchema = resolvedSchema;
        }
        else if (context.SchemaRepository.Schemas.TryGetValue(
            context.Type.Name,
            out var componentSchema) &&
            componentSchema is OpenApiSchema componentOpenApiSchema)
        {
            mutableSchema = componentOpenApiSchema;
        }
        else
        {
            throw new InvalidOperationException(
                "The request schema filter requires a mutable OpenAPI schema.");
        }

        if (context.Type == typeof(StartRecoveryRequest))
        {
            Require(mutableSchema, "accountId", property =>
            {
                property.MinLength = 1;
                property.Pattern = @"\S";
                property.Description = "Must contain at least one non-whitespace character.";
            });
        }
        else if (context.Type == typeof(RecoveryController.VerifyCodeRequest))
        {
            Require(mutableSchema, "sessionId");
            Require(mutableSchema, "code", property =>
            {
                property.MinLength = 6;
                property.MaxLength = 6;
                property.Description =
                    "Exactly six decimal digits, validated using .NET char.IsDigit.";
            });
        }
        else if (context.Type == typeof(RequestResetLinkRequest))
        {
            Require(mutableSchema, "operationId", property =>
                property.Description = "Must be a non-empty GUID.");
        }
        else if (context.Type == typeof(RecoveryController.EscalationRequestDto))
        {
            Require(mutableSchema, "reason", property =>
            {
                var allowedReasons = string.Join(
                    "|",
                    AllowedEscalationReasons.Select(Regex.Escape));
                property.Pattern = $"^({allowedReasons})$";
                property.Description = "One of the supported escalation reasons.";
            });
        }
        else if (context.Type == typeof(CompletePasswordResetRequest))
        {
            Require(mutableSchema, "token", property =>
            {
                property.MinLength = 1;
                property.Pattern = @"\S";
            });
            Require(mutableSchema, "newPassword", property =>
            {
                property.MinLength = 1;
                property.Description =
                    "Must be non-empty. A policy-compliant password is at least 12 characters and includes an uppercase letter, lowercase letter, digit, and non-alphanumeric character. Non-compliant values receive PASSWORD_POLICY_FAILED.";
            });
            Require(mutableSchema, "operationId", property =>
                property.Description = "Must be a non-empty GUID.");
        }
    }

    private static void Require(
        OpenApiSchema schema,
        string propertyName,
        Action<OpenApiSchema>? configure = null)
    {
        if (schema.Properties is not { } properties ||
            !properties.TryGetValue(propertyName, out var propertySchema) ||
            propertySchema is not OpenApiSchema property)
        {
            throw new InvalidOperationException(
                $"The request schema does not contain the expected '{propertyName}' property.");
        }

        schema.Required ??= new HashSet<string>(StringComparer.Ordinal);
        schema.Required.Add(propertyName);
        configure?.Invoke(property);
    }
}

public sealed class ApiContractOperationFilter : IOperationFilter
{
    public void Apply(
        OpenApiOperation operation,
        OperationFilterContext context)
    {
        var route = context.ApiDescription.RelativePath?.TrimStart('/');

        if (string.Equals(
            route,
            "api/mock-inbox/get-session/{accountId}",
            StringComparison.OrdinalIgnoreCase) ||
            string.Equals(
                route,
                "api/mock-inbox/get-passcode/{sessionId}",
                StringComparison.OrdinalIgnoreCase) ||
            string.Equals(
                route,
                "api/mock-inbox/get-reset-link/{sessionId}",
                StringComparison.OrdinalIgnoreCase))
        {
            RemoveResponseContent(operation, StatusCodes.Status401Unauthorized);
            RemoveResponseContent(operation, StatusCodes.Status404NotFound);
            if (string.Equals(
                route,
                "api/mock-inbox/get-session/{accountId}",
                StringComparison.OrdinalIgnoreCase))
            {
                operation.Description =
                    "Returns the most recently created non-terminal session within its original 240-second window. " +
                    "Expired, cancelled, completed and failed sessions are excluded. " +
                    "Account IDs are matched case-sensitively. A reset link may remain valid after the session window expires.";
            }
            AddOrUpdateHeader(
                operation,
                "X-Mock-Inbox-Key",
                "Required shared key for the mock inbox.");
        }
        else if (string.Equals(
            route,
            "api/recovery/{sessionId}/status",
            StringComparison.OrdinalIgnoreCase))
        {
            operation.Description =
                "Returns RESET_CONFIRMED when the password reset for this session has completed, " +
                "otherwise RESET_NOT_CONFIRMED. Not confirmed does not imply failure; " +
                "individual submission errors are not reported. No authentication is required. " +
                "Sessions are stored in memory and may be lost on restart.";
        }
        else if (string.Equals(
            route,
            "api/password-reset/operations/{operationId}",
            StringComparison.OrdinalIgnoreCase))
        {
            AddOrUpdateHeader(
                operation,
                "Authorization",
                "Required format: ResetToken <token>.");

            SetOneOfResponse(
                operation,
                context,
                StatusCodes.Status200OK,
                typeof(ResetConfirmedResponse),
                typeof(ResetPendingResponse),
                typeof(ResetPolicyFailedResponse));

            SetOneOfResponse(
                operation,
                context,
                StatusCodes.Status404NotFound,
                typeof(ResetOperationNotFoundResponse),
                typeof(ResetStatusUnavailableResponse));

            SetOneOfResponse(
                operation,
                context,
                StatusCodes.Status409Conflict,
                typeof(ResetIdempotencyConflictResponse),
                typeof(ResetTokenUsedResponse));
        }

        AddValidationProblemDetailsResponse(operation, context);
    }

    private static void RemoveResponseContent(
        OpenApiOperation operation,
        int statusCode)
    {
        var responses = operation.Responses;
        var responseKey = statusCode.ToString(
            System.Globalization.CultureInfo.InvariantCulture);

        if (responses is not null &&
            responses.TryGetValue(responseKey, out var response))
        {
            responses[responseKey] = new OpenApiResponse
            {
                Description = response.Description
            };
        }
    }

    private static void AddOrUpdateHeader(
        OpenApiOperation operation,
        string name,
        string description)
    {
        var parameters = operation.Parameters;
        if (parameters is null)
        {
            parameters = new List<IOpenApiParameter>();
            operation.Parameters = parameters;
        }

        var existingParameter = parameters.FirstOrDefault(candidate =>
            candidate.In == ParameterLocation.Header &&
            string.Equals(candidate.Name, name, StringComparison.OrdinalIgnoreCase));

        if (existingParameter is not null)
        {
            parameters.Remove(existingParameter);
        }

        parameters.Add(new OpenApiParameter
        {
            Name = name,
            In = ParameterLocation.Header,
            Required = true,
            Description = description,
            Schema = new OpenApiSchema { Type = JsonSchemaType.String }
        });
    }

    private static void SetOneOfResponse(
        OpenApiOperation operation,
        OperationFilterContext context,
        int statusCode,
        params Type[] responseTypes)
    {
        var responseKey = statusCode.ToString(
            System.Globalization.CultureInfo.InvariantCulture);

        var responses = operation.Responses;
        if (responses is null ||
            !responses.TryGetValue(responseKey, out var response))
        {
            return;
        }

        var schemas = responseTypes
            .Select(type => context.SchemaGenerator.GenerateSchema(
                type,
                context.SchemaRepository))
            .ToList();

        var content = response.Content;
        if (content is null)
        {
            return;
        }

        foreach (var mediaType in content.Values)
        {
            mediaType.Schema = new OpenApiSchema { OneOf = schemas };
        }
    }

    private static void AddValidationProblemDetailsResponse(
        OpenApiOperation operation,
        OperationFilterContext context)
    {
        var responses = operation.Responses;
        if (responses is null ||
            !responses.TryGetValue(
            StatusCodes.Status400BadRequest.ToString(
                System.Globalization.CultureInfo.InvariantCulture),
            out var response))
        {
            return;
        }

        var content = response.Content;
        if (content is null)
        {
            return;
        }

        content["application/problem+json"] = new OpenApiMediaType
        {
            Schema = context.SchemaGenerator.GenerateSchema(
                typeof(ValidationProblemDetails),
                context.SchemaRepository)
        };
    }
}
