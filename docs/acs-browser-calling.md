# ACS browser-to-identity calling: milestone 1

This is a local assessment test, not a production caller interface. A browser
creates a temporary ACS identity A and calls the explicitly configured ACS
identity B. Event Grid delivers B's incoming call to the existing authenticated
webhook; Call Automation answers, plays the fixed greeting and hangs up. It does
not connect Voice Live, perform password recovery, or test PSTN.

Nothing below runs automatically. Provisioning B, changing the Container App,
creating a separate Event Grid subscription and making a call are Azure
operations requiring explicit authorization. Do not change the existing PSTN
subscription, its number filter, or either webhook's authentication.

## Prerequisites and prechecks

- Use the existing `lankaconnect-communication-prod` ACS resource for both
  identities; use an authorized ACS connection string from a secure source.
  Never print it, put it in a command argument, commit it, or enable debug logs.
- Ensure that the ACS resource's AI connection, public callback origin, Event
  Grid Entra application and ACS callback authentication are configured as
  described in [acs-call-automation.md](acs-call-automation.md).
- Check for an existing B before provisioning, both locally and in Azure. The
  provisioning command checks local settings and known local output paths only;
  it cannot detect an identity already configured in a remote app or a file
  left in another directory or on another machine.
- The deployed code must include these changes before enabling browser calling.
  The currently deployed revision may not include them. Deploying a new revision
  can discard the mock application's in-memory sessions.
- A modern supported browser, microphone access and localhost are required.
  The caller endpoint is intentionally available only in Development, with a
  loopback connection, loopback Host and matching Origin. It is not production
  authentication and must not be exposed via a proxy or public tunnel.

For example, inspect only the non-secret browser settings on the existing app:

```powershell
az containerapp show -g voicepasswordreset-rg -n voice-password-reset-api-e8678a `
  --query "properties.template.containers[0].env[?starts_with(name, 'AcsCallAutomation__BrowserCalling__')]" -o json
Test-Path (Join-Path $env:LOCALAPPDATA 'VoicePasswordReset\acs-browser-identity.local.json')
Test-Path .\acs-browser-identity.local.json
Test-Path .\src\VoicePasswordReset.Api\acs-browser-identity.local.json
```

Also inspect the local `AcsCallAutomation:BrowserCalling:DestinationIdentityId`
setting, if any, without displaying other settings. If B already exists, use
that ID rather than creating another. An ACS communication user ID is not a
token and B does not require a token for incoming calls.

## Local credential and B provisioning

From the repository root, configure the local Development user secret with the
connection string for the **production ACS resource** via standard input. The prompt does not echo it; this places
the secret in memory and in .NET user-secrets storage, which is **not encrypted**.
Protect the OS account, do not use terminal recording, and remove the secret
when no longer needed. Do not use this mechanism for production.

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$secure = Read-Host 'ACS connection string' -AsSecureString
$secret = [System.Net.NetworkCredential]::new('', $secure).Password
@{ AcsCallAutomation = @{ Authentication = @{ ConnectionString = $secret } } } |
  ConvertTo-Json -Depth 5 -Compress |
  dotnet user-secrets set --project .\src\VoicePasswordReset.Api\VoicePasswordReset.Api.csproj
Remove-Variable secret, secure
```

In `ConnectionString` mode the command extracts the endpoint from that connection
string, not from `AcsCallAutomation:Endpoint`. In `DefaultAzureCredential` mode
it validates `AcsCallAutomation:Endpoint`, which must be the production endpoint,
and uses the configured credential (with permissions to create ACS identities).
The command fails closed unless the endpoint is
`https://lankaconnect-communication-prod.unitedstates.communication.azure.com`;
it displays that endpoint and `lankaconnect-communication-prod` before
requesting creation. The endpoint check does not verify the Azure subscription
or whether the credential is authorized; verify those separately.

Only if no B is already configured and after explicit approval, from the
repository root:

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'Development'
dotnet run --no-launch-profile --project .\src\VoicePasswordReset.Api\VoicePasswordReset.Api.csproj -- acs-provision-destination
```

Development selects local configuration and user secrets; it does not select
the ACS resource. The installed stable Identity SDK 1.3.1 does not expose
`CreateUserAsync(customId)`, so creation is **not idempotent** and no custom ID
is used. No token is issued for B.

The output is reserved with exclusive creation at
`%LOCALAPPDATA%\VoicePasswordReset\acs-browser-identity.local.json`, independent
of the working directory. Its shape is:

```json
{
  "AcsCallAutomation": { "BrowserCalling": { "DestinationIdentityId": "<ACS identity ID>" } },
  "AcsEndpoint": "https://lankaconnect-communication-prod.unitedstates.communication.azure.com",
  "CreatedAtUtc": "<UTC timestamp>"
}
```

It contains no token or credential and is not automatically loaded. A
configured B, existing output, or legacy output in the current/content-root
or repository API directory blocks creation. The command cannot detect every
old output file or an existing identity elsewhere.

If creation succeeds but persistence fails, recover the non-secret ID printed
by the command and securely record it with the verified endpoint; configure it
explicitly after investigation. Keep the reserved file and **do not rerun**
the command. If the service request fails or its response is lost, the identity
may exist but its ID may be unknown: keep the file and investigate with Azure
support before retrying. The installed SDK cannot retrieve it using a custom ID.

For an existing B, supply its ID instead of reading the file:

```powershell
$identityFile = Join-Path $env:LOCALAPPDATA 'VoicePasswordReset\acs-browser-identity.local.json'
$identityId = (Get-Content $identityFile -Raw | ConvertFrom-Json).AcsCallAutomation.BrowserCalling.DestinationIdentityId
if ([string]::IsNullOrWhiteSpace($identityId)) { throw 'Destination ID missing; investigate before continuing.' }
```

## Explicitly approved Azure configuration

After deploying this code and verifying the existing app and credentials,
configure **only** the new settings with `--set-env-vars`, preserving all other
environment variables and secret references. `AcsCallAutomation__Enabled`
and all existing authentication settings must already be correctly configured;
these commands do not change them.

```powershell
az containerapp update -g voicepasswordreset-rg -n voice-password-reset-api-e8678a `
  --set-env-vars "AcsCallAutomation__BrowserCalling__Enabled=true" `
                 "AcsCallAutomation__BrowserCalling__DestinationIdentityId=$identityId"
```

Verify the new revision, 100% traffic, health, and retained secret references.
Use the **existing** webhook's Entra tenant and webhook application ID (the
expected audience, not the Event Grid sender application ID). Set these
non-secret variables after verifying their current values:

```powershell
$tenantId = '<existing webhook tenant ID>'
$webhookApplicationId = '<existing webhook application ID or audience>'
$webhook = 'https://voice-password-reset-api-e8678a.icyforest-87ad498f.eastus2.azurecontainerapps.io/api/acs/incoming-calls'
```

Create a **separate** identity-filtered subscription on the existing system
topic, only after explicit approval. It performs an authenticated validation
handshake against the deployed webhook. It does not alter the PSTN subscription.

```powershell
az eventgrid system-topic event-subscription create `
  -g lankaconnect-prod --system-topic-name lankaconnect-acs-eventgrid-topic `
  --name voice-password-reset-incoming-identity-calls `
  --endpoint-type webhook --endpoint $webhook `
  --event-delivery-schema eventgridschema `
  --included-event-types Microsoft.Communication.IncomingCall `
  --advanced-filter data.to.rawId StringIn $identityId `
  --azure-active-directory-tenant-id $tenantId `
  --azure-active-directory-application-id-or-uri $webhookApplicationId `
  --max-delivery-attempts 2 --event-ttl 1
```

Check its provisioning status, exact filter, schema, authentication and retry
settings. Independently confirm the existing PSTN subscription remains
unchanged. An established subscription alone does not prove event publication,
delivery, callback JWT audience, or greeting playback.

With browser calling enabled, the webhook accepts the configured communication
user identity or a recognizable phone-number destination. A phone destination
can contain a `phoneNumber.value` or a `4:` raw ID; if both are present they
must agree. Missing, inconsistent or unknown destinations are rejected. The
phone-number subscription remains responsible for filtering the expected PSTN
number; the webhook does not itself compare it to a configured phone number.
Microsoft's IncomingCall schema example shows an identity destination, not a
complete PSTN payload, so verify the actual PSTN event shape before relying on
this compatibility behavior.

## Local browser call

In the same PowerShell session, configure B and enable only the local caller
interface. The local API need not enable Call Automation itself: the deployed
API receives the incoming event and callback. Keep the local user secret above.

```powershell
$env:AcsCallAutomation__BrowserCalling__Enabled = 'true'
$env:AcsCallAutomation__BrowserCalling__DestinationIdentityId = $identityId
Set-Location .\frontend
npm run build:acs
Set-Location ..
dotnet run --project .\src\VoicePasswordReset.Api\VoicePasswordReset.Api.csproj --launch-profile https
```

Open `https://localhost:7170/acs-calling/`, approve the local development
certificate if necessary, allow microphone access, and select **Call AI
Assistant** only when ready to initiate the real call. The API creates A and a
one-hour VoIP token in response to that action. The token stays in memory and
must never be copied into storage, logs, or diagnostics. On connection, expect
the fixed greeting followed by hang-up, not a conversation with an AI agent.

Inspect Event Grid published/matched/delivery metrics and the app's sanitized
logs for each stage if it fails. No metric series does not establish a delivery
failure. The actual ACS callback JWT audience and end-to-end behavior remain
unverified until a controlled call succeeds. A successful VoIP test does not
resolve the separate standalone trial PSTN number's eligibility or routing.

## Cleanup

The interface attempts to dispose the call and delete A (which revokes its
tokens) after disconnect or on **Hang Up**. Use **Clean up caller** if offered.
Browser closure, network failure or a local API restart can prevent cleanup; the
cleanup handles are in memory. Record the displayed **temporary caller ID**
before closing the page. It is not the destination ID B.
If caller creation succeeds in ACS but the response is lost, the browser may
never receive an ID to display. Treat that outcome as uncertain and investigate
before retrying; automatic cleanup cannot be guaranteed in that case.

If needed, explicitly delete only that A using the Azure CLI. Supply
`AZURE_COMMUNICATION_CONNECTION_STRING` privately in the current process
environment; never put the credential in the command line. The CLI command
group below is currently marked preview by the installed extension.

```powershell
$callerId = '<temporary caller ID shown in browser, not B>'
if ($callerId -eq $identityId) { throw 'Refusing to delete destination B.' }
az communication user-identity user delete --user $callerId
```

Remove the credential environment variable and local user secret afterwards:

```powershell
Remove-Item Env:\AZURE_COMMUNICATION_CONNECTION_STRING -ErrorAction SilentlyContinue
dotnet user-secrets remove AcsCallAutomation:Authentication:ConnectionString --project .\src\VoicePasswordReset.Api\VoicePasswordReset.Api.csproj
```

Removing the separate Event Grid subscription, disabling browser calling in the
Container App, or deleting B requires separate explicit approval.
