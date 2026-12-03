using System.Text.Json;
using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using VoicePasswordReset.Infrastructure.AcsCallAutomation;

namespace VoicePasswordReset.Api.Controllers;

[ApiController]
[Route("api/acs")]
public sealed class AcsWebhookController(
    IAcsCallAutomationService callAutomationService,
    IOptions<AcsCallAutomationOptions> options,
    ILogger<AcsWebhookController> logger) : ControllerBase
{
    private readonly AcsCallAutomationOptions _options = options.Value;

    [HttpPost("incoming-calls")]
    [Authorize(Policy = AcsWebhookAuthentication.EventGridPolicy)]
    [ProducesResponseType(typeof(AcsSubscriptionValidationResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> IncomingCalls(
        [FromBody] JsonElement body,
        [FromHeader(Name = "aeg-event-type"), Required] string eventGridType,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<AcsWebhookEvent> events;
        try
        {
            events = AcsWebhookEventParser.Parse(body);
        }
        catch (NotSupportedException)
        {
            logger.LogWarning("Rejected an unsupported ACS Event Grid event.");
            return BadRequest();
        }
        catch (FormatException)
        {
            logger.LogWarning("Rejected a malformed ACS Event Grid event.");
            return BadRequest();
        }

        if (events is [AcsSubscriptionValidationEvent validationEvent])
        {
            if (!string.Equals(eventGridType, "SubscriptionValidation", StringComparison.OrdinalIgnoreCase))
            {
                return BadRequest();
            }

            return Ok(new AcsSubscriptionValidationResponse(validationEvent.ValidationCode));
        }

        if (!string.Equals(eventGridType, "Notification", StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest();
        }

        if (!_options.Enabled)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        if (events.OfType<AcsIncomingCallEvent>().Any(incomingCall =>
            (_options.BrowserCalling.Enabled &&
             incomingCall.DestinationIdentityId is null && !incomingCall.IsPhoneDestination) ||
            (incomingCall.DestinationIdentityId is not null &&
            (!_options.BrowserCalling.Enabled ||
             !string.Equals(
                 incomingCall.DestinationIdentityId,
                 _options.BrowserCalling.DestinationIdentityId,
                 StringComparison.Ordinal)))))
        {
            logger.LogWarning("Rejected an ACS incoming call for an unexpected destination.");
            return BadRequest();
        }

        foreach (var incomingCall in events.OfType<AcsIncomingCallEvent>())
        {
            try
            {
                await callAutomationService.TryAnswerIncomingCallAsync(
                    incomingCall.EventId,
                    incomingCall.IncomingCallContext,
                    cancellationToken);
            }
            catch (AcsOperationFailedException exception)
            {
                logger.LogError(
                    "ACS call answer failed with state {State}, service status {Status} and error type {ErrorType}.",
                    exception.State, exception.ServiceStatus, exception.ErrorType);
                return StatusCode(StatusCodes.Status503ServiceUnavailable);
            }
        }

        return Ok();
    }

    [HttpPost("call-events")]
    [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status503ServiceUnavailable)]
    public async Task<IActionResult> CallEvents(
        [FromBody] JsonElement body,
        CancellationToken cancellationToken)
    {
        if (!_options.Enabled)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }

        if (body.ValueKind != JsonValueKind.Array)
        {
            return BadRequest();
        }

        try
        {
            await callAutomationService.ProcessCallEventsAsync(
                BinaryData.FromString(body.GetRawText()),
                cancellationToken);
        }
        catch (AcsOperationFailedException exception)
        {
            logger.LogError(
                "ACS call event processing failed with state {State}, service status {Status} and error type {ErrorType}.",
                exception.State, exception.ServiceStatus, exception.ErrorType);
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
        catch (JsonException)
        {
            logger.LogWarning("Rejected malformed ACS call automation events.");
            return BadRequest();
        }
        catch (FormatException)
        {
            logger.LogWarning("Rejected malformed ACS call automation events.");
            return BadRequest();
        }

        return Ok();
    }
}

public sealed record AcsSubscriptionValidationResponse(string ValidationResponse);
