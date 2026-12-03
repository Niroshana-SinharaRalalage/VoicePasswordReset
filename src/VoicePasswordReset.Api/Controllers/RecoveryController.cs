using Microsoft.AspNetCore.Mvc;
using VoicePasswordReset.Application.Services;
using VoicePasswordReset.Application.Interfaces;
using VoicePasswordReset.Application.Models;
using VoicePasswordReset.Api.OpenApi;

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
    [ProducesResponseType(typeof(string), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(RecoveryStartedResponse), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(MessageResponse), StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> StartRecovery(
        [FromBody] StartRecoveryRequest request,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.AccountId))
        {
            _logger.LogWarning("Recovery start rejected: account ID is missing.");
            return BadRequest("Account ID is required.");
        }

        _logger.LogInformation("Recovery start requested for account {AccountId}.", request.AccountId);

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

        _logger.LogInformation(
            "Recovery started for account {AccountId}, session {SessionId}.",
            request.AccountId, sessionId);

        return Accepted(new
        {
            Message = "If the account is eligible, a verification code will be sent to its registered recovery channel.",
            SessionId = sessionId
        });
    }

    [HttpPost("verify")]
    [ProducesResponseType(typeof(MessageResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(MessageResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(MessageResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> VerifyCode(
        [FromBody] VerifyCodeRequest request,
        CancellationToken cancellationToken)
    {
        _logger.LogInformation("Recovery verification requested for session {SessionId}.", request.SessionId);

        if (string.IsNullOrWhiteSpace(request.Code) ||
            request.Code.Length != 6 ||
            !request.Code.All(char.IsDigit))
        {
            _logger.LogWarning("Recovery verification rejected for session {SessionId}: invalid code format.", request.SessionId);
            return BadRequest(new
            {
                Message = "Please provide a six-digit verification code."
            });
        }

        var result = await _orchestrator.VerifyCodeAsync(
            request.SessionId,
            request.Code,
            cancellationToken);

        if (result == VerificationResult.Verified)
        {
            _logger.LogInformation("Recovery verification succeeded for session {SessionId}.", request.SessionId);
        }
        else
        {
            _logger.LogWarning(
                "Recovery verification failed for session {SessionId} with result {VerificationResult}.",
                request.SessionId, result);
        }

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
    [ProducesResponseType(typeof(MessageResponse), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(MessageResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(MessageResponse), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RequestResetLink(
        Guid sessionId,
        [FromBody] RequestResetLinkRequest request,
        CancellationToken cancellationToken)
    {
        _logger.LogInformation(
            "Recovery reset link requested for session {SessionId}, operation {OperationId}.",
            sessionId, request.OperationId);

        if (request.OperationId == Guid.Empty)
        {
            _logger.LogWarning("Recovery reset link rejected for session {SessionId}: operation ID is missing.", sessionId);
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
                _logger.LogWarning(
                    "Recovery reset link not issued for session {SessionId}, operation {OperationId}.",
                    sessionId, request.OperationId);
                return BadRequest(new
                {
                    Message = "Unable to continue the password recovery process."
                });
            }

            _logger.LogInformation(
                "Recovery reset link issued for session {SessionId}, operation {OperationId}.",
                sessionId, request.OperationId);
            return Accepted(new
            {
                Message = "If eligible, a password reset link has been sent to the registered recovery channel."
            });
        }
        catch (InvalidOperationException)
        {
            _logger.LogWarning(
                "Recovery reset link conflicted for session {SessionId}, operation {OperationId}.",
                sessionId, request.OperationId);
            return Conflict(new
            {
                Message = "A different reset-link operation already exists for this recovery session."
            });
        }
    }

    [HttpGet("{sessionId:guid}/status")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    [ProducesResponseType(typeof(RecoveryStatusResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(MessageResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetStatus(
        Guid sessionId,
        CancellationToken cancellationToken)
    {
        _logger.LogInformation("Recovery status requested for session {SessionId}.", sessionId);

        var completed = await _orchestrator.IsPasswordResetCompletedAsync(
            sessionId,
            cancellationToken);

        if (completed is null)
        {
            _logger.LogWarning("Recovery status not found for session {SessionId}.", sessionId);
            return NotFound(new MessageResponse("Recovery session not found."));
        }

        _logger.LogInformation(
            "Recovery status for session {SessionId}: reset confirmed {ResetConfirmed}.",
            sessionId, completed.Value);
        return Ok(new RecoveryStatusResponse(
            sessionId,
            completed.Value ? "RESET_CONFIRMED" : "RESET_NOT_CONFIRMED"));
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
    [ProducesResponseType(typeof(EscalationAcceptedResponse), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(MessageResponse), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Escalate(
        Guid sessionId,
        [FromBody] EscalationRequestDto request,
        CancellationToken cancellationToken)
    {
        _logger.LogInformation("Recovery escalation requested for session {SessionId}.", sessionId);

        if (!AllowedEscalationReasons.Contains(request.Reason))
        {
            _logger.LogWarning("Recovery escalation rejected for session {SessionId}: invalid reason.", sessionId);
            return BadRequest(new
            {
                Message = "Invalid escalation reason."
            });
        }

        _logger.LogInformation(
            "Recovery escalation for session {SessionId} has reason {Reason}.",
            sessionId, request.Reason);
        var ticket = await _orchestrator.EscalateAsync(
            sessionId,
            request.Reason,
            cancellationToken);

        if (ticket is null)
        {
            _logger.LogWarning("Recovery escalation was not accepted for session {SessionId}.", sessionId);
            return BadRequest(new
            {
                Message = "Unable to escalate this recovery session."
            });
        }

        _logger.LogInformation(
            "Recovery escalation accepted for session {SessionId}, ticket {TicketId}, status {TicketStatus}.",
            sessionId, ticket.TicketId, ticket.Status);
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
