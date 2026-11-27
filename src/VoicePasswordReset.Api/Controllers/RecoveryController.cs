using Microsoft.AspNetCore.Mvc;
using VoicePasswordReset.Application.Services;
using VoicePasswordReset.Application.Interfaces;
using VoicePasswordReset.Application.Models;

namespace VoicePasswordReset.Api.Controllers;

[ApiController]
[Route("api/recovery")]
public class RecoveryController : ControllerBase
{
    private readonly RecoveryOrchestrator _orchestrator;
    private readonly ILogger<RecoveryController> _logger;

    public RecoveryController(
        RecoveryOrchestrator orchestrator,
        ILogger<RecoveryController> logger)
    {
        _orchestrator = orchestrator;
        _logger = logger;
    }

    [HttpPost("start")]
    public async Task<IActionResult> StartRecovery(
        [FromBody] StartRecoveryRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.AccountId))
        {
            return BadRequest("Account ID is required.");
        }

        Guid sessionId;
        try
        {
            sessionId = await _orchestrator.StartRecoveryAsync(
                request.AccountId,
                cancellationToken);
        }
        catch (VerificationCodeDeliveryException exception)
        {
            _logger.LogError(
                "Recovery event {EventId} occurred for session {SessionId}.",
                "RECOVERY_VERIFICATION_DELIVERY_FAILED",
                exception.SessionId);

            return StatusCode(
                StatusCodes.Status503ServiceUnavailable,
                new
                {
                    Message = "Unable to start recovery. If the account is eligible, follow the registered recovery channel."
                });
        }

        return Accepted(new
        {
            Message = "If the account is eligible, a verification code will be sent to its registered recovery channel.",
            SessionId = sessionId
        });
    }

    [HttpPost("verify")]
    public async Task<IActionResult> VerifyCode(
        [FromBody] VerifyCodeRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Code) ||
            request.Code.Length != 6 ||
            !request.Code.All(char.IsDigit))
        {
            return BadRequest(new
            {
                Message = "Please provide a six-digit verification code."
            });
        }

        var result = await _orchestrator.VerifyCodeAsync(
            request.SessionId,
            request.Code,
            cancellationToken);

        return result switch
        {
            VerificationResult.Verified => Ok(new
            {
                Message = "Verification successful."
            }),

            VerificationResult.InvalidCode => BadRequest(new
            {
                Message = "The verification code is incorrect."
            }),

            VerificationResult.Exhausted => BadRequest(new
            {
                Message = "Verification attempts have been exhausted."
            }),

            VerificationResult.Expired => BadRequest(new
            {
                Message = "The verification code has expired."
            }),

            _ => NotFound(new
            {
                Message = "Unable to continue verification."
            })
        };
    }

    [HttpPost("{sessionId:guid}/request-reset-link")]
    public async Task<IActionResult> RequestResetLink(
        Guid sessionId,
        [FromBody] RequestResetLinkRequest request,
        CancellationToken cancellationToken)
    {
        if (request.OperationId == Guid.Empty)
        {
            return BadRequest(new
            {
                Message = "A valid operation ID is required."
            });
        }

        try
        {
            var issued = await _orchestrator.RequestResetLinkAsync(
                sessionId,
                request.OperationId,
                cancellationToken);

            if (!issued)
            {
                return BadRequest(new
                {
                    Message = "Unable to continue the password recovery process."
                });
            }

            return Accepted(new
            {
                Message = "If eligible, a password reset link has been sent to the registered recovery channel."
            });
        }
        catch (InvalidOperationException)
        {
            return Conflict(new
            {
                Message = "A different reset-link operation already exists for this recovery session."
            });
        }
    }

    private static readonly HashSet<string> AllowedEscalationReasons =
    [
        "CallerRequestedHuman",
        "VerificationExhausted",
        "ResetLinkExpired",
        "BrowserUnavailable",
        "RecoveryAbandoned"
    ];

    [HttpPost("{sessionId:guid}/escalate")]
    public async Task<IActionResult> Escalate(
        Guid sessionId,
        [FromBody] EscalationRequestDto request,
        CancellationToken cancellationToken)
    {
        if (!AllowedEscalationReasons.Contains(request.Reason))
        {
            return BadRequest(new
            {
                Message = "Invalid escalation reason."
            });
        }

        var ticket = await _orchestrator.EscalateAsync(
            sessionId,
            request.Reason,
            cancellationToken);

        if (ticket is null)
        {
            return BadRequest(new
            {
                Message = "Unable to escalate this recovery session."
            });
        }

        return Accepted(new
        {
            Message = "Your request has been recorded for support follow-up.",
            TicketId = ticket.TicketId,
            Status = ticket.Status
        });
    }

    public record EscalationRequestDto(string Reason);

    public record VerifyCodeRequest(Guid SessionId, string Code);
}

public record StartRecoveryRequest(string AccountId);
public record RequestResetLinkRequest(Guid OperationId);
