using Microsoft.AspNetCore.Mvc;
using VoicePasswordReset.Application.Interfaces;

namespace VoicePasswordReset.Api.Controllers;

[ApiController]
[Route("api/mock-inbox")]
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

    [HttpGet("{sessionId:guid}")]    
    public async Task<IActionResult> GetMessage(
        Guid sessionId,
        [FromHeader(Name = "X-Mock-Inbox-Key")] string? mockInboxKey,
        CancellationToken cancellationToken)
    {
        var expectedKey = _configuration["MockInbox:AccessKey"];
        var suppliedKey = Request.Headers["X-Mock-Inbox-Key"].ToString();

        if (string.IsNullOrWhiteSpace(expectedKey) ||
            !string.Equals(
                expectedKey,
                suppliedKey,
                StringComparison.Ordinal))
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

    [HttpGet("reset-link/{sessionId:guid}")]
    public async Task<IActionResult> GetResetLink(
        Guid sessionId,
        [FromHeader(Name = "X-Mock-Inbox-Key")] string? mockInboxKey,
        CancellationToken cancellationToken)
    {
        var expectedKey = _configuration["MockInbox:AccessKey"];

        var suppliedKey = Request.Headers["X-Mock-Inbox-Key"].ToString();

        if (string.IsNullOrWhiteSpace(expectedKey) ||
            !string.Equals(
                expectedKey,
                suppliedKey,
                StringComparison.Ordinal))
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
}
