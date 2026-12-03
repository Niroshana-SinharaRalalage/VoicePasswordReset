using System.Text.Json;

namespace VoicePasswordReset.Api.Controllers;

public abstract record AcsWebhookEvent;

public sealed record AcsSubscriptionValidationEvent(string ValidationCode) : AcsWebhookEvent;

public sealed record AcsIncomingCallEvent(
    string EventId,
    string IncomingCallContext,
    string? DestinationIdentityId = null,
    bool IsPhoneDestination = false) : AcsWebhookEvent;

public static class AcsWebhookEventParser
{
    private const string SubscriptionValidationEventType =
        "Microsoft.EventGrid.SubscriptionValidationEvent";
    private const string IncomingCallEventType =
        "Microsoft.Communication.IncomingCall";

    public static IReadOnlyList<AcsWebhookEvent> Parse(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Array || body.GetArrayLength() == 0)
        {
            throw new FormatException("An Event Grid event array is required.");
        }

        var parsedEvents = new List<AcsWebhookEvent>();
        foreach (var item in body.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("eventType", out var eventTypeElement) ||
                eventTypeElement.ValueKind != JsonValueKind.String ||
                !item.TryGetProperty("data", out var data) ||
                data.ValueKind != JsonValueKind.Object)
            {
                throw new FormatException("The Event Grid event is malformed.");
            }

            var eventType = eventTypeElement.GetString();
            if (string.Equals(
                eventType,
                SubscriptionValidationEventType,
                StringComparison.Ordinal))
            {
                parsedEvents.Add(new AcsSubscriptionValidationEvent(
                    ReadRequiredString(data, "validationCode")));
            }
            else if (string.Equals(
                eventType,
                IncomingCallEventType,
                StringComparison.Ordinal))
            {
                var (identityId, isPhone) = ReadDestination(data);
                parsedEvents.Add(new AcsIncomingCallEvent(
                    ReadRequiredString(item, "id"),
                    ReadRequiredString(data, "incomingCallContext"),
                    identityId,
                    isPhone));
            }
            else
            {
                throw new NotSupportedException("The Event Grid event type is not supported.");
            }
        }

        if (parsedEvents.Any(item => item is AcsSubscriptionValidationEvent) &&
            parsedEvents.Count != 1)
        {
            throw new FormatException("A subscription validation event must be delivered alone.");
        }

        return parsedEvents;
    }

    private static (string? IdentityId, bool IsPhone) ReadDestination(JsonElement data)
    {
        if (!data.TryGetProperty("to", out var destination))
        {
            return (null, false);
        }

        if (destination.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("The incoming call destination is malformed.");
        }

        var kind = ReadOptionalDestinationString(destination, "kind");
        var rawId = ReadOptionalDestinationString(destination, "rawId");
        var hasUser = TryGetDestinationProperty(destination, "communicationUser", out var user);
        var hasPhone = TryGetDestinationProperty(destination, "phoneNumber", out var phone);
        var hasTeamsUser = TryGetDestinationProperty(destination, "microsoftTeamsUser", out _);
        var hasTeamsApp = TryGetDestinationProperty(destination, "microsoftTeamsApp", out _);
        var isUser = string.Equals(kind, "communicationUser", StringComparison.OrdinalIgnoreCase) ||
            hasUser || (rawId?.StartsWith("8:acs:", StringComparison.OrdinalIgnoreCase) ?? false);
        var isPhone = string.Equals(kind, "phoneNumber", StringComparison.OrdinalIgnoreCase) ||
            hasPhone || (rawId?.StartsWith("4:", StringComparison.Ordinal) ?? false);

        if ((isUser && isPhone) || ((isUser || isPhone) && (hasTeamsUser || hasTeamsApp)))
        {
            throw new FormatException("The incoming call destination is inconsistent.");
        }

        if (!isUser && !isPhone)
        {
            return (null, false);
        }

        var expectedKind = isUser ? "communicationUser" : "phoneNumber";
        if (kind is not null && !string.Equals(kind, expectedKind, StringComparison.OrdinalIgnoreCase))
        {
            throw new FormatException("The incoming call destination kind is inconsistent.");
        }

        string? nestedId = null;
        if ((isUser && hasUser) || (isPhone && hasPhone))
        {
            var identifier = isUser ? user : phone;
            if (identifier.ValueKind != JsonValueKind.Object)
            {
                throw new FormatException("The incoming call destination is malformed.");
            }

            nestedId = ReadOptionalDestinationString(identifier, isUser ? "id" : "value") ??
                throw new FormatException("The incoming call destination ID is missing.");
        }

        var id = nestedId ?? (isPhone && rawId?.StartsWith("4:", StringComparison.Ordinal) == true
            ? rawId[2..]
            : rawId);
        if (string.IsNullOrWhiteSpace(id) ||
            (isUser && !id.StartsWith("8:acs:", StringComparison.OrdinalIgnoreCase)) ||
            (isPhone && (id.Length < 2 || id.Length > 16 || id[0] != '+' ||
                id.AsSpan(1).ContainsAnyExceptInRange('0', '9'))))
        {
            throw new FormatException("The incoming call destination ID is malformed.");
        }

        var expectedRawId = isPhone ? $"4:{id}" : id;
        if (rawId is not null && !string.Equals(rawId, expectedRawId, StringComparison.Ordinal))
        {
            throw new FormatException("The incoming call destination IDs are inconsistent.");
        }

        return isUser ? (id, false) : (null, true);
    }

    private static string? ReadOptionalDestinationString(JsonElement element, string propertyName)
    {
        if (!TryGetDestinationProperty(element, propertyName, out var value))
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw new FormatException("The incoming call destination property is malformed.");
        }

        return value.GetString();
    }

    private static bool TryGetDestinationProperty(JsonElement element, string propertyName, out JsonElement value)
    {
        value = default;
        var found = false;
        foreach (var property in element.EnumerateObject())
        {
            if (!string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (found)
            {
                throw new FormatException("The incoming call destination property is duplicated.");
            }

            value = property.Value;
            found = true;
        }

        return found;
    }

    private static string ReadRequiredString(JsonElement element, string propertyName)
    {
        if (!element.TryGetProperty(propertyName, out var value) ||
            value.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(value.GetString()))
        {
            throw new FormatException("A required Event Grid property is missing.");
        }

        return value.GetString()!;
    }
}
