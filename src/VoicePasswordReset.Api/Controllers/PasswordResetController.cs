using Microsoft.AspNetCore.Mvc;
using VoicePasswordReset.Application.Models;
using VoicePasswordReset.Application.Services;
using VoicePasswordReset.Api.OpenApi;

namespace VoicePasswordReset.Api.Controllers;

[ApiController]
[Route("api/password-reset")]
[ResponseCache(
    NoStore = true,
    Location = ResponseCacheLocation.None)]
public class PasswordResetController : ControllerBase
{
    private readonly RecoveryOrchestrator _orchestrator;

    public PasswordResetController(
        RecoveryOrchestrator orchestrator)
    {
        _orchestrator = orchestrator;
    }

    [HttpPost("complete")]
    [ProducesResponseType(typeof(PasswordResetCompletedResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(PasswordResetErrorResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(PasswordResetErrorResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Complete(
        [FromBody] CompletePasswordResetRequest request,
        CancellationToken cancellationToken)
    {
        if (request.OperationId == Guid.Empty)
        {
            return BadRequest(new
            {
                Code = "INVALID_OPERATION_ID",
                Message = "A valid operation ID is required."
            });
        }

        if (string.IsNullOrWhiteSpace(request.Token) ||
            string.IsNullOrEmpty(request.NewPassword))
        {
            return BadRequest(new
            {
                Code = "INVALID_REQUEST",
                Message = "A valid reset request is required."
            });
        }

        var result = await _orchestrator.CompletePasswordResetAsync(
            request.Token,
            request.NewPassword,
            request.OperationId,
            cancellationToken);

        return result.Status switch
        {
            ResetCompletionStatus.Completed => Ok(new
            {
                Code = "RESET_COMPLETED",
                Message = "Your password has been reset successfully.",
                ReceiptId = result.ReceiptId
            }),

            ResetCompletionStatus.AlreadyCompleted => Ok(new
            {
                Code = "RESET_ALREADY_COMPLETED",
                Message = "This password reset has already been completed.",
                ReceiptId = result.ReceiptId
            }),

            ResetCompletionStatus.PasswordPolicyFailed => BadRequest(new
            {
                Code = "PASSWORD_POLICY_FAILED",
                Message = "Your password does not meet the required password policy."
            }),

            ResetCompletionStatus.IdempotencyConflict => Conflict(new
            {
                Code = "IDEMPOTENCY_CONFLICT",
                Message = "This operation ID was already used with a different request."
            }),

            ResetCompletionStatus.TokenUsed => Conflict(new
            {
                Code = "TOKEN_ALREADY_USED",
                Message = "This reset link has already been used."
            }),

            _ => BadRequest(new
            {
                Code = "INVALID_OR_EXPIRED_TOKEN",
                Message = "This reset link is invalid or has expired."
            })
        };
    }

    [HttpGet("operations/{operationId:guid}")]
    [ProducesResponseType(typeof(PasswordResetErrorResponse), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ResetConfirmedResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ResetOperationNotFoundResponse), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ResetIdempotencyConflictResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> GetOperationStatus(
        Guid operationId,
        CancellationToken cancellationToken)
    {
        // The reset token is supplied through the Authorization header.
        // Never accept it from the URL or query string.
        var authorizationHeader =
            Request.Headers.Authorization.ToString();

        const string scheme = "ResetToken ";

        if (string.IsNullOrWhiteSpace(authorizationHeader) ||
            !authorizationHeader.StartsWith(
                scheme,
                StringComparison.OrdinalIgnoreCase))
        {
            return Unauthorized(new
            {
                Code = "UNAUTHENTICATED",
                Message = "A valid reset authorization is required."
            });
        }

        var token = authorizationHeader[scheme.Length..].Trim();

        if (string.IsNullOrWhiteSpace(token))
        {
            return Unauthorized(new
            {
                Code = "UNAUTHENTICATED",
                Message = "A valid reset authorization is required."
            });
        }

        var result = await _orchestrator.ReconcileResetAsync(
            token,
            operationId,
            cancellationToken);

        return result.Status switch
        {
            ResetCompletionStatus.Completed or
            ResetCompletionStatus.AlreadyCompleted => Ok(new
            {
                Code = "RESET_CONFIRMED",
                Message = "The password reset was successfully completed.",
                OperationId = operationId,
                ReceiptId = result.ReceiptId
            }),

            ResetCompletionStatus.Pending => Ok(new
            {
                Code = "RESET_PENDING",
                Message = "The password reset operation is still pending.",
                OperationId = operationId
            }),

            ResetCompletionStatus.PasswordPolicyFailed => Ok(new
            {
                Code = "PASSWORD_POLICY_FAILED",
                Message = "The submitted password did not meet the password policy.",
                OperationId = operationId
            }),

            ResetCompletionStatus.OperationNotFound => NotFound(new
            {
                Code = "OPERATION_NOT_FOUND",
                Message = "The requested reset operation could not be found.",
                OperationId = operationId
            }),

            ResetCompletionStatus.IdempotencyConflict => Conflict(new
            {
                Code = "IDEMPOTENCY_CONFLICT",
                Message = "The operation ID was used with a different request.",
                OperationId = operationId
            }),

            ResetCompletionStatus.TokenUsed => Conflict(new
            {
                Code = "TOKEN_ALREADY_USED",
                Message = "This reset link has already been used."
            }),

            _ => NotFound(new
            {
                Code = "RESET_STATUS_UNAVAILABLE",
                Message = "The reset status could not be confirmed."
            })
        };
    }

}

public record CompletePasswordResetRequest(
    string Token,
    string NewPassword,
    Guid OperationId);
