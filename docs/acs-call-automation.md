# ACS call automation (assessment)

ACS is disabled by default. When disabled, the API starts without an ACS
connection string and does not construct an ACS client. When enabled in
`ConnectionString` mode, a missing connection string fails startup validation.
Configuration is read from the `AcsCallAutomation`
section; environment variables use `__` in place of `:`:

- `Enabled`: enable only after the prerequisites below are verified.
- `Endpoint`: ACS resource HTTPS endpoint.
- `CognitiveServicesEndpoint`: custom-subdomain HTTPS endpoint of the connected
  multi-service Azure AI Services resource used for text-to-speech.
- `PublicCallbackBaseUrl`: public HTTPS origin of this API, without a path,
  query, credentials, or fragment.
- `Authentication:Mode`: `ConnectionString` for the server deployment.
- `Authentication:ConnectionString`: ACS connection string, required when using
  `ConnectionString` mode. Supply `AcsCallAutomation__Authentication__ConnectionString`
  via a Container App secret reference, not a configuration file or command-line
  argument containing the secret.
- `Authentication:ManagedIdentityClientId`: optional client ID for the retained
  `DefaultAzureCredential` mode; ignored in `ConnectionString` mode.
- `Authentication:ResourceId`: full ACS ARM resource ID, used as the signed ACS
  callback token audience.
- `EventGridAuthentication:TenantId`: webhook application tenant ID.
- `EventGridAuthentication:Audience`: webhook application client ID, the
  expected audience of its Entra v2 access tokens.
- `EventGridAuthentication:SenderApplicationId`: Microsoft.EventGrid service
  principal application ID in the target Azure cloud.
- `EventGridAuthentication:SenderObjectId`: object ID of that service principal
  in the webhook application's tenant.

The [Call Automation known issues](https://learn.microsoft.com/en-us/azure/communication-services/concepts/voice-video-calling/known-issues-call-automation)
state that connection strings are the only currently supported authentication
for server applications. Although the SDK supports `DefaultAzureCredential`,
retain that mode only for future scenarios where Microsoft documents support;
do not use it for this server deployment. The existing Container App managed
identity remains available for `AcrPull`; it does not need an ACS role for
connection-string authentication. An ACS access key grants broad access to the
shared resource, so restrict secret access and plan for key rotation.

Use secure deployment configuration; do not put credentials in configuration
files or log access tokens. The webhook app registration must issue v2 access
tokens (`accessTokenAcceptedVersion` set to 2). Define the application role
`AzureEventGridSecureWebhookSubscriber` and assign it to the Microsoft.EventGrid
service principal. Configure the eventual Event Grid subscription to use Entra
authentication, the same tenant and application, the Event Grid schema, and
the `Microsoft.Communication.IncomingCall` event. The subscription writer also
needs the permissions described in the [secure delivery guide](https://learn.microsoft.com/en-us/azure/event-grid/secure-webhook-delivery).
Verify an actual validation handshake and token claims before relying on delivery.

Enable the **ACS resource's system-assigned managed identity**, connect ACS to
the multi-service AI resource, and grant that identity `Cognitive Services User`
at the AI resource scope as described in
the [integration guide](https://learn.microsoft.com/en-us/azure/communication-services/concepts/call-automation/azure-communication-services-azure-cognitive-services-integration).
This is separate from the Container App identity and ACS connection string.
Verify public HTTPS ingress, certificate, callback URL, phone number and AI
resource connectivity before testing a call.

Operation state is kept in memory for 24 hours after completion, on one replica
only, and is lost on restart. In-flight duplicates wait for the same result.
Only a definitive HTTP 429 rejection is retryable; other failures, including
network failures, timeouts, cancellation and server errors, are held as terminal
or uncertain to avoid an unsafe repeat. The SDK's automatic retries are disabled.
Failed or uncertain outcomes return 503 when the request can still be answered
and require operational investigation; a cancelled request may instead disconnect.
They can result in missed calls or a connected call if termination is uncertain.
There is no durable recovery or timeout-based hang-up. Run a single replica for
the assessment and do not treat this implementation as production-grade.
