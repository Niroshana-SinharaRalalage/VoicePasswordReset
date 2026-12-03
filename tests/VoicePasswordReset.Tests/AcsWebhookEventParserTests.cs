using System.Text.Json;
using Azure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VoicePasswordReset.Api.Controllers;
using VoicePasswordReset.Infrastructure.AcsCallAutomation;

namespace VoicePasswordReset.Tests;

public class AcsWebhookEventParserTests
{
    [Fact]
    public void Parse_RecognizesSubscriptionValidationEvent()
    {
        using var document = JsonDocument.Parse(
            """
            [
              {
                "eventType": "Microsoft.EventGrid.SubscriptionValidationEvent",
                "data": { "validationCode": "challenge-code" }
              }
            ]
            """);

        var result = Assert.IsType<AcsSubscriptionValidationEvent>(
            Assert.Single(AcsWebhookEventParser.Parse(document.RootElement)));

        Assert.Equal("challenge-code", result.ValidationCode);
    }

    [Fact]
    public void Parse_ExtractsIncomingCallEventIdAndContext()
    {
        using var document = JsonDocument.Parse(
            """
            [
              {
                "id": "event-123",
                "eventType": "Microsoft.Communication.IncomingCall",
                "data": { "incomingCallContext": "opaque-call-context" }
              }
            ]
            """);

        var result = Assert.IsType<AcsIncomingCallEvent>(
            Assert.Single(AcsWebhookEventParser.Parse(document.RootElement)));

        Assert.Equal("event-123", result.EventId);
        Assert.Equal("opaque-call-context", result.IncomingCallContext);
    }

    [Fact]
    public void Parse_ExtractsIdentityDestination()
    {
        using var document = JsonDocument.Parse(
            """
            [{"id":"event","eventType":"Microsoft.Communication.IncomingCall",
              "data":{"incomingCallContext":"context","to":{
                "kind":"communicationUser","rawId":"8:acs:test",
                "communicationUser":{"id":"8:acs:test"}}}}]
            """);

        var call = Assert.IsType<AcsIncomingCallEvent>(
            Assert.Single(AcsWebhookEventParser.Parse(document.RootElement)));
        Assert.Equal("8:acs:test", call.DestinationIdentityId);
    }

    [Theory]
    [InlineData("""{"kind":"communicationUser"}""")]
    [InlineData("""{"kind":"communicationUser","rawId":"8:acs:one","communicationUser":{"id":"8:acs:two"}}""")]
    [InlineData("""{"kind":"phoneNumber","communicationUser":{"id":"8:acs:test"}}""")]
    [InlineData("""{"kind":"communicationUser","communicationUser":{"id":""}}""")]
    [InlineData("""{"kind":"communicationUser","phoneNumber":{"value":"+18005550123"}}""")]
    [InlineData("""{"kind":"communicationUser","rawId":"4:+18005550123"}""")]
    [InlineData("""{"kind":"communicationUser","rawId":"8:acs:test","RawId":"8:acs:other"}""")]
    [InlineData("""{"communicationUser":{"id":"8:acs:test"},"microsoftTeamsUser":{"userId":"other"}}""")]
    public void Parse_RejectsMalformedIdentityDestination(string destination)
    {
        using var document = JsonDocument.Parse(
            $$$$"""[{"id":"event","eventType":"Microsoft.Communication.IncomingCall","data":{"incomingCallContext":"context","to":{{{{destination}}}}}}]""");
        Assert.Throws<FormatException>(() => AcsWebhookEventParser.Parse(document.RootElement));
    }

    [Theory]
    [InlineData("""{"kind":"phoneNumber","rawId":"4:+18005550123","phoneNumber":{"value":"+18005550123"}}""")]
    [InlineData("""{"phoneNumber":{"value":"+18005550123"}}""")]
    [InlineData("""{"PhoneNumber":{"Value":"+18005550123"}}""")]
    [InlineData("""{"rawId":"4:+18005550123"}""")]
    public void Parse_PreservesPstnDestination(string destination)
    {
        using var document = JsonDocument.Parse(
            $$$$"""[{"id":"event","eventType":"Microsoft.Communication.IncomingCall","data":{"incomingCallContext":"context","to":{{{{destination}}}}}}]""");

        var call = Assert.IsType<AcsIncomingCallEvent>(
            Assert.Single(AcsWebhookEventParser.Parse(document.RootElement)));
        Assert.Null(call.DestinationIdentityId);
        Assert.True(call.IsPhoneDestination);
    }

    [Theory]
    [InlineData("""{"kind":"phoneNumber"}""")]
    [InlineData("""{"phoneNumber":{}}""")]
    [InlineData("""{"phoneNumber":{"value":""}}""")]
    [InlineData("""{"phoneNumber":{"value":"not-a-number"}}""")]
    [InlineData("""{"phoneNumber":{"value":"+18005550123"},"rawId":"4:+18005550124"}""")]
    [InlineData("""{"phoneNumber":{"value":"+18005550123"},"PhoneNumber":{"Value":"+18005550124"}}""")]
    [InlineData("""{"kind":"unknown","phoneNumber":{"value":"+18005550123"}}""")]
    [InlineData("""{"phoneNumber":{"value":"+18005550123"},"microsoftTeamsApp":{"id":"other"}}""")]
    public void Parse_RejectsMalformedPhoneDestination(string destination)
    {
        using var document = JsonDocument.Parse(
            $$$$"""[{"id":"event","eventType":"Microsoft.Communication.IncomingCall","data":{"incomingCallContext":"context","to":{{{{destination}}}}}}]""");

        Assert.Throws<FormatException>(() => AcsWebhookEventParser.Parse(document.RootElement));
    }

    [Fact]
    public void Parse_RejectsUnsupportedEventTypes()
    {
        using var document = JsonDocument.Parse(
            """
            [
              {
                "id": "event-123",
                "eventType": "Microsoft.Communication.Unknown",
                "data": {}
              }
            ]
            """);

        Assert.Throws<NotSupportedException>(
            () => AcsWebhookEventParser.Parse(document.RootElement));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("""[{"eventType":"Microsoft.Communication.IncomingCall","data":{}}]""")]
    public void Parse_RejectsMalformedEventPayloads(string payload)
    {
        using var document = JsonDocument.Parse(payload);

        Assert.Throws<FormatException>(
            () => AcsWebhookEventParser.Parse(document.RootElement));
    }
}

public class AcsCallAutomationServiceTests
{
    [Theory]
    [InlineData(false, """{"kind":"phoneNumber","rawId":"4:+18005550123","phoneNumber":{"value":"+18005550123"}}""")]
    [InlineData(true, """{"kind":"phoneNumber","rawId":"4:+18005550123","phoneNumber":{"value":"+18005550123"}}""")]
    [InlineData(false, """{"PhoneNumber":{"Value":"+18005550123"}}""")]
    [InlineData(true, """{"PhoneNumber":{"Value":"+18005550123"}}""")]
    [InlineData(true, """{"rawId":"4:+18005550123"}""")]
    public async Task IncomingCalls_AcceptsPhoneDestinationWithOrWithoutBrowserCalling(
        bool browserEnabled, string destination)
    {
        using var document = JsonDocument.Parse(
            $$$$"""[{"id":"pstn-event","eventType":"Microsoft.Communication.IncomingCall","data":{"incomingCallContext":"pstn-context","to":{{{{destination}}}}}}]""");
        var callService = new FakeAcsCallAutomationService();
        var controller = CreateController(callService, browserEnabled);

        var result = await controller.IncomingCalls(document.RootElement, "Notification", CancellationToken.None);

        Assert.IsType<OkResult>(result);
        Assert.Equal(new[] { ("pstn-event", "pstn-context") }, callService.Answers);
    }

    [Theory]
    [InlineData("""{"communicationUser":{"id":"8:acs:expected"}}""")]
    [InlineData("""{"rawId":"8:acs:expected"}""")]
    public async Task IncomingCalls_AcceptsConfiguredIdentityWithPartialIdentifier(string destination)
    {
        using var document = JsonDocument.Parse(
            $$$$"""[{"id":"identity","eventType":"Microsoft.Communication.IncomingCall","data":{"incomingCallContext":"identity-context","to":{{{{destination}}}}}}]""");
        var callService = new FakeAcsCallAutomationService();
        var controller = CreateController(callService, browserEnabled: true);

        var result = await controller.IncomingCalls(document.RootElement, "Notification", CancellationToken.None);

        Assert.IsType<OkResult>(result);
        Assert.Equal(new[] { ("identity", "identity-context") }, callService.Answers);
    }

    [Fact]
    public async Task IncomingCalls_AcceptsMixedPhoneAndConfiguredIdentityBatch()
    {
        using var document = JsonDocument.Parse(
            """
            [
              {"id":"pstn","eventType":"Microsoft.Communication.IncomingCall","data":{"incomingCallContext":"phone-context","to":{"phoneNumber":{"value":"+18005550123"}}}},
              {"id":"identity","eventType":"Microsoft.Communication.IncomingCall","data":{"incomingCallContext":"identity-context","to":{"kind":"communicationUser","rawId":"8:acs:expected","communicationUser":{"id":"8:acs:expected"}}}}
            ]
            """);
        var callService = new FakeAcsCallAutomationService();
        var controller = CreateController(callService, browserEnabled: true);

        var result = await controller.IncomingCalls(document.RootElement, "Notification", CancellationToken.None);

        Assert.IsType<OkResult>(result);
        Assert.Equal(new[] { ("pstn", "phone-context"), ("identity", "identity-context") }, callService.Answers);
    }

    [Fact]
    public async Task IncomingCalls_RejectsBatchWithMissingContextBeforeAnswering()
    {
        using var document = JsonDocument.Parse(
            """
            [
              {"id":"pstn","eventType":"Microsoft.Communication.IncomingCall","data":{"incomingCallContext":"phone-context","to":{"phoneNumber":{"value":"+18005550123"}}}},
              {"id":"invalid","eventType":"Microsoft.Communication.IncomingCall","data":{"to":{"communicationUser":{"id":"8:acs:expected"}}}}
            ]
            """);
        var callService = new FakeAcsCallAutomationService();
        var controller = CreateController(callService, browserEnabled: true);

        var result = await controller.IncomingCalls(document.RootElement, "Notification", CancellationToken.None);

        Assert.IsType<BadRequestResult>(result);
        Assert.Empty(callService.Answers);
    }

    [Fact]
    public async Task IncomingCalls_PreservesDestinationlessLegacyEventWhenBrowserCallingDisabled()
    {
        using var document = JsonDocument.Parse(
            """[{"id":"legacy","eventType":"Microsoft.Communication.IncomingCall","data":{"incomingCallContext":"context"}}]""");
        var callService = new FakeAcsCallAutomationService();
        var controller = CreateController(callService, browserEnabled: false);

        var result = await controller.IncomingCalls(document.RootElement, "Notification", CancellationToken.None);

        Assert.IsType<OkResult>(result);
        Assert.Equal(new[] { ("legacy", "context") }, callService.Answers);
    }

    [Theory]
    [InlineData("""{"kind":"communicationUser","rawId":"8:acs:other"}""")]
    [InlineData("""{"kind":"phoneNumber","phoneNumber":{}}""")]
    [InlineData("""{"kind":"unknown"}""")]
    public async Task IncomingCalls_RejectsMixedBatchBeforeAnsweringWhenDestinationIsInvalid(string destination)
    {
        using var document = JsonDocument.Parse(
            $$$$$"""
            [
              {"id":"pstn","eventType":"Microsoft.Communication.IncomingCall","data":{"incomingCallContext":"phone-context","to":{"phoneNumber":{"value":"+18005550123"}}}},
              {"id":"invalid","eventType":"Microsoft.Communication.IncomingCall","data":{"incomingCallContext":"invalid-context","to":{{{{{destination}}}}}}}
            ]
            """);
        var callService = new FakeAcsCallAutomationService();
        var controller = CreateController(callService, browserEnabled: true);

        var result = await controller.IncomingCalls(document.RootElement, "Notification", CancellationToken.None);

        Assert.IsType<BadRequestResult>(result);
        Assert.Empty(callService.Answers);
    }

    private static AcsWebhookController CreateController(FakeAcsCallAutomationService service, bool browserEnabled) =>
        new(service, Options.Create(new AcsCallAutomationOptions
        {
            Enabled = true,
            BrowserCalling = new AcsBrowserCallingOptions
            {
                Enabled = browserEnabled, DestinationIdentityId = "8:acs:expected"
            }
        }), NullLogger<AcsWebhookController>.Instance);

    [Theory]
    [InlineData("")]
    [InlineData(""","to":{"kind":"unknown"}""")]
    public async Task IncomingCalls_RejectsMissingOrUnknownDestinationWhenBrowserCallingEnabled(string destination)
    {
        using var document = JsonDocument.Parse(
            $$$$"""[{"id":"event","eventType":"Microsoft.Communication.IncomingCall","data":{"incomingCallContext":"context"{{{{destination}}}}}}]""");
        var callService = new FakeAcsCallAutomationService();
        var controller = new AcsWebhookController(
            callService,
            Options.Create(new AcsCallAutomationOptions
            {
                Enabled = true,
                BrowserCalling = new AcsBrowserCallingOptions
                {
                    Enabled = true, DestinationIdentityId = "8:acs:expected"
                }
            }),
            NullLogger<AcsWebhookController>.Instance);

        var result = await controller.IncomingCalls(document.RootElement, "Notification", CancellationToken.None);

        Assert.IsType<BadRequestResult>(result);
        Assert.Equal(0, callService.AnswerCount);
    }

    [Fact]
    public async Task IncomingCalls_RejectsWholeBatchWhenAnIdentityDoesNotMatch()
    {
        using var document = JsonDocument.Parse(
            """
            [
              {"id":"one","eventType":"Microsoft.Communication.IncomingCall","data":{"incomingCallContext":"one","to":{"kind":"communicationUser","rawId":"8:acs:expected"}}},
              {"id":"two","eventType":"Microsoft.Communication.IncomingCall","data":{"incomingCallContext":"two","to":{"kind":"communicationUser","rawId":"8:acs:other"}}}
            ]
            """);
        var operations = new FakeAcsCallAutomationOperations();
        var options = Options.Create(new AcsCallAutomationOptions
        {
            Enabled = true,
            BrowserCalling = new AcsBrowserCallingOptions
            {
                Enabled = true, DestinationIdentityId = "8:acs:expected"
            }
        });
        var service = new AcsCallAutomationService(
            operations, new InMemoryAcsEventDeduplicator(), options,
            NullLogger<AcsCallAutomationService>.Instance);
        var controller = new AcsWebhookController(service, options, NullLogger<AcsWebhookController>.Instance);

        var result = await controller.IncomingCalls(document.RootElement, "Notification", CancellationToken.None);

        Assert.IsType<BadRequestResult>(result);
        Assert.Equal(0, operations.AnswerCount);
    }

    [Theory]
    [InlineData("8:acs:expected", true, true)]
    [InlineData("8:acs:other", true, false)]
    [InlineData("8:acs:expected", false, false)]
    public async Task IncomingCalls_ValidatesIdentityAndDeduplicates(
        string destination, bool browserEnabled, bool accepted)
    {
        using var document = JsonDocument.Parse(
            $$$$"""[{"id":"event","eventType":"Microsoft.Communication.IncomingCall","data":{"incomingCallContext":"context","to":{"kind":"communicationUser","rawId":"{{{{destination}}}}"}}}]""");
        var operations = new FakeAcsCallAutomationOperations();
        var options = Options.Create(new AcsCallAutomationOptions
        {
            Enabled = true,
            PublicCallbackBaseUrl = "https://voice.example.test",
            BrowserCalling = new AcsBrowserCallingOptions
            {
                Enabled = browserEnabled,
                DestinationIdentityId = "8:acs:expected"
            }
        });
        var service = new AcsCallAutomationService(
            operations, new InMemoryAcsEventDeduplicator(), options,
            NullLogger<AcsCallAutomationService>.Instance);
        var controller = new AcsWebhookController(
            service, options, NullLogger<AcsWebhookController>.Instance);

        var first = await controller.IncomingCalls(document.RootElement, "Notification", CancellationToken.None);
        var second = await controller.IncomingCalls(document.RootElement, "Notification", CancellationToken.None);

        if (accepted)
        {
            Assert.IsType<OkResult>(first);
            Assert.IsType<OkResult>(second);
            Assert.Equal(1, operations.AnswerCount);
            Assert.Equal("context", operations.IncomingCallContext);
        }
        else
        {
            Assert.IsType<BadRequestResult>(first);
            Assert.IsType<BadRequestResult>(second);
            Assert.Equal(0, operations.AnswerCount);
        }
    }

    [Fact]
    public async Task IncomingCalls_ReturnsEventGridValidationResponse()
    {
        using var document = JsonDocument.Parse(
            """
            [
              {
                "eventType": "Microsoft.EventGrid.SubscriptionValidationEvent",
                "data": { "validationCode": "challenge-code" }
              }
            ]
            """);
        var callService = new FakeAcsCallAutomationService();
        var controller = new AcsWebhookController(
            callService,
            Options.Create(new AcsCallAutomationOptions()),
            NullLogger<AcsWebhookController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        var result = await controller.IncomingCalls(
            document.RootElement,
            "SubscriptionValidation",
            CancellationToken.None);

        var response = Assert.IsType<OkObjectResult>(result);
        Assert.Equal(StatusCodes.Status200OK, response.StatusCode);
        Assert.Equal(
            new AcsSubscriptionValidationResponse("challenge-code"),
            Assert.IsType<AcsSubscriptionValidationResponse>(response.Value));
        Assert.Equal(0, callService.AnswerCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Notification")]
    public async Task IncomingCalls_RejectsIncorrectValidationHeader(string header)
    {
        using var document = JsonDocument.Parse(
            """[{"eventType":"Microsoft.EventGrid.SubscriptionValidationEvent","data":{"validationCode":"challenge"}}]""");
        var callService = new FakeAcsCallAutomationService();
        var controller = new AcsWebhookController(
            callService, Options.Create(new AcsCallAutomationOptions()),
            NullLogger<AcsWebhookController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };
        Assert.IsType<BadRequestResult>(await controller.IncomingCalls(
            document.RootElement, header, CancellationToken.None));
        Assert.Equal(0, callService.AnswerCount);
    }

    [Fact]
    public async Task TryAnswerIncomingCallAsync_AnswersAnEventOnlyOnce()
    {
        var operations = new FakeAcsCallAutomationOperations();
        var service = CreateService(operations);

        var firstResult = await service.TryAnswerIncomingCallAsync(
            "event-123",
            "opaque-call-context",
            CancellationToken.None);
        var duplicateResult = await service.TryAnswerIncomingCallAsync(
            "event-123",
            "opaque-call-context",
            CancellationToken.None);

        Assert.True(firstResult);
        Assert.False(duplicateResult);
        Assert.Equal(1, operations.AnswerCount);
        Assert.Equal("opaque-call-context", operations.IncomingCallContext);
        Assert.Equal(
            new Uri("https://voice.example.test/api/acs/call-events"),
            operations.CallbackUri);
    }

    [Fact]
    public async Task TryAnswerIncomingCallAsync_ClaimsConcurrentDuplicatesOnlyOnce()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var operations = new FakeAcsCallAutomationOperations
        {
            AnswerAction = async _ =>
            {
                started.SetResult();
                await release.Task;
            }
        };
        var service = CreateService(operations);

        var first = service.TryAnswerIncomingCallAsync(
            "event-concurrent", "opaque-call-context", CancellationToken.None);
        await started.Task;
        var duplicates = Enumerable.Range(0, 31)
            .Select(_ => service.TryAnswerIncomingCallAsync(
                "event-concurrent", "opaque-call-context", CancellationToken.None))
            .ToArray();

        Assert.All(duplicates, duplicate => Assert.False(duplicate.IsCompleted));
        Assert.Equal(1, operations.AnswerCount);
        release.SetResult();
        var results = await Task.WhenAll(duplicates.Append(first));

        Assert.Single(results, result => result);
        Assert.Equal(1, operations.AnswerCount);
    }

    [Fact]
    public async Task Answer_RetriesConfirmedRateLimitFailure()
    {
        var operations = new FakeAcsCallAutomationOperations
        {
            AnswerAction = count => count == 1
                ? Task.FromException(new RequestFailedException(429, "throttled"))
                : Task.CompletedTask
        };
        var service = CreateService(operations);

        var failure = await Assert.ThrowsAsync<AcsOperationFailedException>(
            () => service.TryAnswerIncomingCallAsync("event", "context", CancellationToken.None));
        Assert.Equal(AcsOperationState.FailedRetryable, failure.State);
        Assert.True(await service.TryAnswerIncomingCallAsync("event", "context", CancellationToken.None));
        Assert.Equal(2, operations.AnswerCount);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(503)]
    [InlineData(400)]
    public async Task Answer_DoesNotRetryAmbiguousFailure(int status)
    {
        var operations = new FakeAcsCallAutomationOperations
        {
            AnswerAction = _ => Task.FromException(new RequestFailedException(status, "failure"))
        };
        var service = CreateService(operations);

        for (var i = 0; i < 2; i++)
        {
            var failure = await Assert.ThrowsAsync<AcsOperationFailedException>(
                () => service.TryAnswerIncomingCallAsync("event", "context", CancellationToken.None));
            Assert.Equal(AcsOperationState.FailedTerminal, failure.State);
        }

        Assert.Equal(1, operations.AnswerCount);
    }

    [Fact]
    public async Task Answer_DoesNotRetryTimeout()
    {
        var operations = new FakeAcsCallAutomationOperations
        {
            AnswerAction = _ => Task.FromException(new TimeoutException())
        };
        var service = CreateService(operations);
        for (var i = 0; i < 2; i++)
        {
            var failure = await Assert.ThrowsAsync<AcsOperationFailedException>(
                () => service.TryAnswerIncomingCallAsync("event", "context", CancellationToken.None));
            Assert.Equal(AcsOperationState.FailedTerminal, failure.State);
        }

        Assert.Equal(1, operations.AnswerCount);
    }

    [Fact]
    public async Task Answer_InFlightDuplicatesObserveFailureInsteadOfSuccess()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var operations = new FakeAcsCallAutomationOperations
        {
            AnswerAction = async _ =>
            {
                started.SetResult();
                await release.Task;
                throw new RequestFailedException(503, "uncertain");
            }
        };
        var service = CreateService(operations);
        var first = service.TryAnswerIncomingCallAsync("event", "context", CancellationToken.None);
        await started.Task;
        var duplicate = service.TryAnswerIncomingCallAsync("event", "context", CancellationToken.None);
        release.SetResult();

        await Assert.ThrowsAsync<AcsOperationFailedException>(() => first);
        await Assert.ThrowsAsync<AcsOperationFailedException>(() => duplicate);
        Assert.Equal(1, operations.AnswerCount);
    }

    [Fact]
    public async Task Deduplication_RetainsInflightAndExpiresCompletedOperations()
    {
        var clock = new TestTimeProvider();
        var deduplicator = new InMemoryAcsEventDeduplicator(clock);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var attempts = 0;
        async Task Operation(CancellationToken _)
        {
            Interlocked.Increment(ref attempts);
            started.TrySetResult();
            await release.Task;
        }

        var first = deduplicator.ExecuteAsync("event", Operation, CancellationToken.None);
        await started.Task;
        clock.Advance(TimeSpan.FromHours(25));
        var duplicate = deduplicator.ExecuteAsync("event", Operation, CancellationToken.None);
        Assert.False(duplicate.IsCompleted);
        release.SetResult();
        Assert.True(await first);
        Assert.False(await duplicate);
        Assert.Equal(1, attempts);

        clock.Advance(TimeSpan.FromHours(25));
        Assert.True(await deduplicator.ExecuteAsync("event", Operation, CancellationToken.None));
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task PlaybackFailure_EndsCallAndDoesNotReplayOnDuplicate()
    {
        var operations = new FakeAcsCallAutomationOperations
        {
            Events = [new(AcsCallAutomationEventKind.CallConnected, "call")],
            PlayAction = _ => Task.FromException(new RequestFailedException(503, "uncertain"))
        };
        var service = CreateService(operations);
        await Assert.ThrowsAsync<AcsOperationFailedException>(
            () => service.ProcessCallEventsAsync(BinaryData.FromString("[]"), CancellationToken.None));
        await service.ProcessCallEventsAsync(BinaryData.FromString("[]"), CancellationToken.None);
        Assert.Equal(1, operations.PlayCount);
        Assert.Equal(1, operations.HangUpCount);
    }

    [Fact]
    public async Task PlaybackFailureAndRetryableHangUpFailure_RetriesHangUpNotPlayback()
    {
        var operations = new FakeAcsCallAutomationOperations
        {
            Events = [new(AcsCallAutomationEventKind.CallConnected, "call")],
            PlayAction = _ => Task.FromException(new RequestFailedException(503, "uncertain")),
            HangUpAction = count => count == 1
                ? Task.FromException(new RequestFailedException(429, "throttled"))
                : Task.CompletedTask
        };
        var service = CreateService(operations);
        await Assert.ThrowsAsync<AcsOperationFailedException>(
            () => service.ProcessCallEventsAsync(BinaryData.FromString("[]"), CancellationToken.None));
        await Assert.ThrowsAsync<AcsOperationFailedException>(
            () => service.ProcessCallEventsAsync(BinaryData.FromString("[]"), CancellationToken.None));
        await service.ProcessCallEventsAsync(BinaryData.FromString("[]"), CancellationToken.None);
        Assert.Equal(1, operations.PlayCount);
        Assert.Equal(2, operations.HangUpCount);
    }

    [Fact]
    public async Task PlayFailed_HangsUpOnlyOnce()
    {
        var operations = new FakeAcsCallAutomationOperations
        {
            Events = [new(AcsCallAutomationEventKind.PlayFailed, "call")]
        };
        var service = CreateService(operations);
        await service.ProcessCallEventsAsync(BinaryData.FromString("[]"), CancellationToken.None);
        await service.ProcessCallEventsAsync(BinaryData.FromString("[]"), CancellationToken.None);
        Assert.Equal(1, operations.HangUpCount);
    }

    [Theory]
    [InlineData(429, 2)]
    [InlineData(503, 1)]
    public async Task HangUpFailure_OnlyRetriesConfirmedRejection(int status, int expectedCount)
    {
        var operations = new FakeAcsCallAutomationOperations
        {
            Events = [new(AcsCallAutomationEventKind.PlayFailed, "call")],
            HangUpAction = count => count == 1
                ? Task.FromException(new RequestFailedException(status, "failure"))
                : Task.CompletedTask
        };
        var service = CreateService(operations);
        await Assert.ThrowsAsync<AcsOperationFailedException>(
            () => service.ProcessCallEventsAsync(BinaryData.FromString("[]"), CancellationToken.None));
        if (status == 429)
        {
            await service.ProcessCallEventsAsync(BinaryData.FromString("[]"), CancellationToken.None);
        }
        else
        {
            await Assert.ThrowsAsync<AcsOperationFailedException>(
                () => service.ProcessCallEventsAsync(BinaryData.FromString("[]"), CancellationToken.None));
        }

        Assert.Equal(expectedCount, operations.HangUpCount);
    }

    [Theory]
    [InlineData(AcsCallAutomationEventKind.AnswerFailed, LogLevel.Warning)]
    [InlineData(AcsCallAutomationEventKind.CallDisconnected, LogLevel.Information)]
    public async Task TerminalCallbacksWithoutConnectionId_AreLogged(
        AcsCallAutomationEventKind kind, LogLevel expectedLevel)
    {
        var operations = new FakeAcsCallAutomationOperations { Events = [new(kind, null)] };
        var logger = new RecordingLogger();
        var service = CreateService(operations, logger);
        await service.ProcessCallEventsAsync(BinaryData.FromString("[]"), CancellationToken.None);
        Assert.Contains(expectedLevel, logger.Levels);
        Assert.Equal(0, operations.PlayCount);
        Assert.Equal(0, operations.HangUpCount);
    }

    [Fact]
    public async Task ProcessCallEventsAsync_PlaysGreetingAndEndsCallAfterPlayback()
    {
        var operations = new FakeAcsCallAutomationOperations
        {
            Events =
            [
                new AcsCallAutomationEvent(
                    AcsCallAutomationEventKind.CallConnected,
                    "call-a"),
                new AcsCallAutomationEvent(
                    AcsCallAutomationEventKind.PlayCompleted,
                    "call-a"),
                new AcsCallAutomationEvent(
                    AcsCallAutomationEventKind.CallDisconnected,
                    "call-a"),
                new AcsCallAutomationEvent(
                    AcsCallAutomationEventKind.AnswerFailed,
                    "call-b")
            ]
        };
        var service = CreateService(operations);

        await service.ProcessCallEventsAsync(
            BinaryData.FromString("[]"),
            CancellationToken.None);

        Assert.Equal(1, operations.PlayCount);
        Assert.Equal(1, operations.HangUpCount);
    }

    private static AcsCallAutomationService CreateService(
        FakeAcsCallAutomationOperations operations,
        ILogger<AcsCallAutomationService>? logger = null)
    {
        var options = Options.Create(new AcsCallAutomationOptions
        {
            Enabled = true,
            Endpoint = "https://acs.example.test",
            PublicCallbackBaseUrl = "https://voice.example.test"
        });

        return new AcsCallAutomationService(
            operations,
            new InMemoryAcsEventDeduplicator(),
            options,
            logger ?? NullLogger<AcsCallAutomationService>.Instance);
    }

    private sealed class FakeAcsCallAutomationOperations : IAcsCallAutomationOperations
    {
        private int _answerCount;
        private int _playCount;
        private int _hangUpCount;

        public int AnswerCount => _answerCount;

        public int PlayCount => _playCount;

        public int HangUpCount => _hangUpCount;

        public Uri? CallbackUri { get; private set; }
        public string? IncomingCallContext { get; private set; }

        public Func<int, Task>? AnswerAction { get; init; }
        public Func<int, Task>? PlayAction { get; init; }
        public Func<int, Task>? HangUpAction { get; init; }

        public IReadOnlyList<AcsCallAutomationEvent> Events { get; init; } =
            Array.Empty<AcsCallAutomationEvent>();

        public Task AnswerIncomingCallAsync(
            string incomingCallContext,
            Uri callbackUri,
            CancellationToken cancellationToken)
        {
            var count = Interlocked.Increment(ref _answerCount);
            CallbackUri = callbackUri;
            IncomingCallContext = incomingCallContext;
            return AnswerAction?.Invoke(count) ?? Task.CompletedTask;
        }

        public Task PlayGreetingAsync(
            string callConnectionId,
            CancellationToken cancellationToken)
        {
            var count = Interlocked.Increment(ref _playCount);
            return PlayAction?.Invoke(count) ?? Task.CompletedTask;
        }

        public Task HangUpAsync(
            string callConnectionId,
            CancellationToken cancellationToken)
        {
            var count = Interlocked.Increment(ref _hangUpCount);
            return HangUpAction?.Invoke(count) ?? Task.CompletedTask;
        }

        public IReadOnlyList<AcsCallAutomationEvent> ParseEvents(BinaryData payload) =>
            Events;
    }

    private sealed class RecordingLogger : ILogger<AcsCallAutomationService>
    {
        public List<LogLevel> Levels { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state,
            Exception? exception, Func<TState, Exception?, string> formatter) => Levels.Add(logLevel);
    }

    private sealed class TestTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan amount) => _now += amount;
    }

    private sealed class FakeAcsCallAutomationService : IAcsCallAutomationService
    {
        private int _answerCount;

        public int AnswerCount => _answerCount;
        public List<(string EventId, string Context)> Answers { get; } = [];

        public Task<bool> TryAnswerIncomingCallAsync(
            string eventId,
            string incomingCallContext,
            CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _answerCount);
            Answers.Add((eventId, incomingCallContext));
            return Task.FromResult(true);
        }

        public Task ProcessCallEventsAsync(
            BinaryData payload,
            CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
