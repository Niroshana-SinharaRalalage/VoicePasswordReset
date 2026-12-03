# Voice Assistant

This React/Vite client is served by the existing ASP.NET Core API at
`/voice-assistant/`. Vite writes the production bundle into the API's
`wwwroot/voice-assistant/` directory, including the microphone audio worklet.

## Local development

1. Sign in with Azure CLI (`az login`) using an identity assigned the
   **Cognitive Services User** role on the configured Foundry resource.
2. From the repository root, build the browser app:

   ```powershell
   Set-Location frontend
   npm install
   npm run build
   ```

3. Run the existing API:

   ```powershell
   Set-Location ..
   dotnet run --project src/VoicePasswordReset.Api/VoicePasswordReset.Api.csproj
   ```

4. Open `http://localhost:5262/voice-assistant/` and allow microphone access.

The `/ws/voice` WebSocket endpoint accepts connections only in the Development
environment from loopback clients using a localhost/loopback Host. It returns
404 elsewhere and is not an anonymous production endpoint. Configuration can
be overridden with `VoiceLive__Endpoint`, `VoiceLive__Model`,
`VoiceLive__Voice`, and `VoiceLive__Instructions`; credentials stay on the
server and are resolved with `DefaultAzureCredential`.

The browser sends mono PCM16 audio at 24 kHz in binary WebSocket messages.
Assistant audio is returned in binary messages; status and transcript updates
are JSON text messages. Audio and transcripts are not written to application
logs or browser storage.

## Manual browser check

Start a conversation and speak a short phrase. Verify that the status changes,
the user and assistant transcript appears, and assistant audio plays. End the
conversation and verify the microphone indicator is no longer active. Browser
microphone testing requires a secure context; `localhost` is supported.
