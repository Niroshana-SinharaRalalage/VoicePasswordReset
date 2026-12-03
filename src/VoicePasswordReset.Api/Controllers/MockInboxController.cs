using Microsoft.AspNetCore.Mvc;
using VoicePasswordReset.Application.Interfaces;
using VoicePasswordReset.Api.OpenApi;

namespace VoicePasswordReset.Api.Controllers;

[ApiController]
[Route("api/mock-inbox")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class MockInboxController : ControllerBase
{
    private readonly IMockInboxService _inboxService;
    private readonly IConfiguration _configuration;
    private readonly IMockResetLinkInbox _resetLinkInbox;

    public MockInboxController(
        IMockInboxService inboxService,
        IMockResetLinkInbox resetLinkInbox,
        IConfiguration configuration)
    {
        _inboxService = inboxService;
        _resetLinkInbox = resetLinkInbox;
        _configuration = configuration;
    }

    /// <summary>Returns the latest non-terminal session within its 240-second window.</summary>
    [HttpGet("get-session/{accountId}")]
    [ProducesResponseType(typeof(MockInboxSessionResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetSession(
        string accountId,
        [FromHeader(Name = "X-Mock-Inbox-Key")] string? mockInboxKey,
        CancellationToken cancellationToken)
    {
        if (!IsAuthorized(mockInboxKey))
        {
            return Unauthorized();
        }

        var sessionId = await _inboxService.GetLatestActiveSessionIdAsync(
            accountId, cancellationToken);
        return sessionId is Guid id ? Ok(new MockInboxSessionResponse(id)) : NotFound();
    }

    /// <summary>Returns the verification message for a recovery session.</summary>
    [HttpGet("get-passcode/{sessionId:guid}")]
    [ProducesResponseType(typeof(MockInboxMessage), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetMessage(
        Guid sessionId,
        [FromHeader(Name = "X-Mock-Inbox-Key")] string? mockInboxKey,
        CancellationToken cancellationToken)
    {
        if (!IsAuthorized(mockInboxKey))
        {
            return Unauthorized();
        }

        var message = await _inboxService.GetMessageAsync(
            sessionId,
            cancellationToken);

        if (message is null)
        {
            return NotFound();
        }

        return Ok(message);
    }

    /// <summary>Returns the reset-link message for a recovery session.</summary>
    [HttpGet("get-reset-link/{sessionId:guid}")]
    [ProducesResponseType(typeof(MockResetLinkMessage), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetResetLink(
        Guid sessionId,
        [FromHeader(Name = "X-Mock-Inbox-Key")] string? mockInboxKey,
        CancellationToken cancellationToken)
    {
        if (!IsAuthorized(mockInboxKey))
        {
            return Unauthorized();
        }

        var message = await _resetLinkInbox.GetResetLinkAsync(
            sessionId,
            cancellationToken);

        if (message is null)
        {
            return NotFound();
        }

        return Ok(message);
    }

    private bool IsAuthorized(string? suppliedKey)
    {
        var expectedKey = _configuration["MockInbox:AccessKey"];
        return !string.IsNullOrWhiteSpace(expectedKey) &&
            string.Equals(expectedKey, suppliedKey, StringComparison.Ordinal);
    }
}
