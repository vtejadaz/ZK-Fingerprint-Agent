# ZK Fingerprint Agent
A small Windows tray application that lets a **web frontend** enroll fingerprints with a **ZKTeco Fingerprint** scanner. It runs on the client's machine next to the scanner driver, exposes a locked-down API on `127.0.0.1`, streams live capture feedback to the browser, and uploads the finished template directly to your backend.

> **Scope:** enrollment only (capture 3 samples, merge, upload). No matching, no local template storage.

## Why this exists

A browser cannot talk to the ZKTeco SDK (`libzkfpcsharp.dll` is a native Windows wrapper). This agent bridges the gap:
 
- The frontend asks the agent to start a capture and receives real-time events ("place finger", "lift", "try again", "done").
- The agent talks to the scanner and uploads the merged template to your backend over HTTPS.
- Your backend stays the source of truth: its own confirmation, not the agent's, is the authoritative success signal.

## Features

- Live progress over Server-Sent Events, with replay and reconnect support
- Exactly one capture at a time, with a clear state machine and timeouts
- Wrong-finger and low-quality detection between samples
- Scanner unplug detection while capturing
- Secure by default: loopback-only, strict origin allowlist, short-lived upload tokens, biometric data zeroed in memory
- Hardware-free development with a built-in fake scanner
- Tray icon with status, port, logs shortcut and graceful exit


# Requirements
 
| Item | Requirement |
|---|---|
| OS | Windows |
| Runtime | .NET 10 (Windows) |
| Process bitness | **x86**, matching the ZKFinger SDK 10 native libraries |
| Scanner | ZKTeco FingerPrint Scanner with its driver installed |
| Browser | Chrome, Edge or Firefox on Windows (see [Browser notes](#browser-notes)) |

## Getting started

### 1. Get the SDK
 
The ZKTeco SDK is proprietary and **is not included in this repository**. Download the ZKFinger SDK 10 from ZKTeco, then:
 
1. Copy `libzkfpcsharp.dll` into the project's `libs/` folder.
2. Make sure the native `libzkfp.dll` (installed with the driver) is loadable at runtime.
  
```
libs/
```
 
### 2. Configure
 
Edit `appsettings.json`:
 
```json
{
  "Agent": {
    "BackendBaseUrl": "https://api.yoursaas.com",
    "AllowedOrigins": [ "https://app.yoursaas.com" ],
    "Port": 5199,
    "PortFallbackCount": 4
  }
}
```
 
For local development, create `appsettings.Development.json` (do not ship it):
 
```json
{
  "Agent": {
    "BackendBaseUrl": "http://127.0.0.1:5000",
    "AllowedOrigins": [ "http://localhost:3000" ]
  },
  "Fake": { "Enabled": false, "SkipUpload": true, "Scenario": "Success" }
}
```
 
### 3. Run
 
```bash
dotnet run                                   # Debug: console + tray icon
dotnet publish -c Release -r win-x86 --self-contained false   # Release: tray only, no console
```

## Configuration reference
 
| Key | Default | Description |
|---|---|---|
| `Agent:BackendBaseUrl` | required | HTTPS URL templates are uploaded to. Plain HTTP only for loopback in Development |
| `Agent:AllowedOrigins` | required | Exact origins allowed to call the API (`https://app.example.com`). No wildcards |
| `Agent:Port` / `PortFallbackCount` | 5199 / 4 | First port to try, and how many extra ports (5199 to 5203) |
| `Agent:Capture:SampleTimeoutSeconds` | 15 | Time to wait for a finger per attempt |
| `Agent:Capture:OverallTimeoutSeconds` | 120 | Total capture time limit |
| `Agent:Capture:MaxRejections` | 5 | Rejected samples allowed before `TOO_MANY_ATTEMPTS` |
| `Agent:Capture:MatchThreshold` | 60 | Minimum similarity between samples. **Tune with your real device** |
| `Agent:Capture:PollIntervalMs` | 100 | Scanner polling interval |
| `Agent:Capture:SessionRetentionSeconds` | 60 | How long a finished session can be replayed |
| `Agent:Upload:MaxRetries` / `RetryDelayMs` / `TimeoutSeconds` | 2 / 500 / 30 | Upload retry policy |
 
In **Release builds only `appsettings.json` next to the executable is read.** Environment variables and command-line arguments are ignored, so nothing can redirect uploads to another host.
 
## Local API (v1)
 
Base URL: `http://127.0.0.1:{port}/v1`
 
| Endpoint | Purpose |
|---|---|
| `GET /status` | Agent version, `Idle`/`Busy`, device `Connected`/`Disconnected` |
| `POST /captures` | Body `{ "sessionId", "token" }`. `202` accepted, `409` if another capture is running. Idempotent on `sessionId` |
| `DELETE /captures/{sessionId}` | Cancel. `202` cancelling, `204` already finished, `404` unknown |
| `GET /captures/{sessionId}/events` | SSE stream with replay (`Last-Event-ID`) and heartbeat |
 
**Events:** `Started`, `PlaceFinger`, `FingerDetected`, `SampleAccepted`, `LiftFinger`, `SampleRejected` (`LOW_QUALITY`, `MISMATCH`, `SAMPLE_TIMEOUT`), `Merging`, `Uploading`, and the terminal `Completed` or `Failed`.
 
**Error codes:** `DEVICE_NOT_FOUND`, `DEVICE_DISCONNECTED`, `DEVICE_BUSY`, `SDK_ERROR`, `CAPTURE_TIMEOUT`, `TOO_MANY_ATTEMPTS`, `CANCELLED`, `TOKEN_EXPIRED`, `TOKEN_INVALID`, `UPLOAD_FAILED`, `UPLOAD_REJECTED`, `INTERNAL_ERROR`.
 
The agent sends codes, not display text. The frontend localizes from `type`, `reason` and `code`.
 
## Backend contract
 
The agent uploads the merged template to your backend:
 
```
POST {BackendBaseUrl}/enrollment-sessions/{sessionId}/template
Authorization: Bearer <token>
Idempotency-Key: <sessionId>
Content-Type: application/octet-stream
X-Template-Format: zkteco-zkfp-v10
X-Samples-Used: 3
X-Agent-Version: 1.0.0
X-Device-Model: ZK9500
Body: raw template bytes
```
 
| Backend response | Agent result |
|---|---|
| `2xx` (also for a repeated `Idempotency-Key`) | Success |
| `401` with `X-Error-Code: TOKEN_EXPIRED` | `TOKEN_EXPIRED` |
| other `401`, `403`, `404`, `409`, `410` | `TOKEN_INVALID` |
| `408`, `429`, `5xx`, network error, timeout | `UPLOAD_FAILED` (retried automatically) |
| `3xx`, other `4xx` | `UPLOAD_REJECTED` |
 
Backend requirements: tokens must be short-lived, single-use and bound to the session; session ids must be random (GUID or ULID); the endpoint must reject `templateFormat: fake-v1` outside development.
 
## Security design
 
| Concern | Measure |
|---|---|
| Hostile websites | Exact `Origin` allowlist; missing, `null`, duplicate or unknown origins get `403` with no CORS headers |
| DNS rebinding | `Host` header must be `127.0.0.1` or `localhost` on the bound port |
| Network exposure | Kestrel binds to `127.0.0.1` only |
| Blind cross-site POSTs | JSON-only POST forces a CORS preflight; Private Network Access preflight answered only for allowed origins |
| Template in memory | Pinned buffers, zeroed on dispose; no base64 strings or JSON copies; SDK image and raw buffers zeroed after every poll |
| Token leaks | `BearerToken` type prints `[REDACTED]`; never logged |
| Injection | `SessionId` and token validated by strict patterns; device info sanitized before becoming headers |
| Upload | HTTPS enforced, redirects disabled, TLS 1.2/1.3 only, certificate validation never relaxed, response body never read |
| Information leaks | Fixed error messages, no stack traces, `Cache-Control: no-store` |
| Config tampering | Release reads only the installed `appsettings.json`; Development mode and the fake scanner are refused in Release |
| Resource abuse | 8 KB body limit, max 8 event streams, one capture at a time, event buffer cap |
 
> **Honest limit:** the origin checks stop malicious *websites*. A process already running on the same machine can forge headers, which is why real authorization is the backend's single-use token.
 
## Project structure
 
```
ZkAgent.Host/
├── Api/                  Endpoints, SSE, origin/host guard middleware
├── Application/          CaptureSession, CaptureSessionManager, CaptureEventLog, events, error codes
├── Abstractions/         IFingerprintScanner, IBackendClient, IScannerFactory, FingerTemplate
├── Configuration/        AgentOptions, paths, version
├── Infrastructure/
│   ├── Zk/               ZkTecoScanner (the ONLY code touching libzkfpcsharp.dll), probe, USB presence
│   ├── Backend/          HttpBackendClient
│   └── Fakes/            FakeScanner, FakeBackendClient (Development only)
├── Tray/                 Tray icon and menu
├── AgentHost.cs          Host and DI wiring
└── Program.cs            Single-instance entry point
```
 
Design notes: one session at a time with a plain sequential state machine; the vendor SDK is isolated behind `IFingerprintScanner`; the terminal event is emitted only after the scanner has been released, so an immediate retry never hits `DEVICE_BUSY`.
 
## Development without hardware
 
Enable the fake scanner in `appsettings.Development.json`:
 
```json
{ "Fake": { "Enabled": true, "SkipUpload": true, "Scenario": "Success" } }
```
 
Scenarios: `Success`, `DeviceNotFound`, `DisconnectMidCapture`, `LowQualityOnce`, `WrongFingerOnce`, `NeverFinger`, `AlwaysLowQuality`. The scenario is re-read for every new capture, so you can change it without restarting.
 
`SkipUpload: true` replaces the upload with a stub so the full flow works without a backend.
 
## Logs
 
Rolling daily files in `%LocalAppData%\ZkAgent\logs` (open from the tray menu). Logs contain session ids, states and error codes. Never tokens, templates or request bodies. Startup failures also write `startup-error.log` and show a message box.
 
## Browser notes
 
- An HTTPS page calling `http://127.0.0.1` is allowed in Chrome, Edge and Firefox.
- Recent Chrome versions may ask the user to allow local network access the first time. Denying it looks like "agent not detected".
- Brave blocks localhost requests by default.
- Safari and macOS are not supported.
 
## Troubleshooting
 
| Symptom | Likely cause |
|---|---|
| `SDK_ERROR` right at start | Wrong bitness (must be x86) or missing native SDK libraries. Check the log |
| `DEVICE_BUSY` | The vendor demo or another app holds the scanner |
| `DEVICE_NOT_FOUND` | Scanner unplugged or driver not installed |
| Unplug not detected | The SDK keeps reporting a device after unplugging, so the agent also checks Windows (WMI) for USB vendor ID `1B55`. Verify the ID in Device Manager |
| Agent won't start | Check the message box and `startup-error.log` (bad config, no free port) |
| `403 ORIGIN_NOT_ALLOWED` | The site's origin is not in `AllowedOrigins` |
 
## License

Copyright (c) 2026 The ZK Fingerprint Agent Authors

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated documentation files (the “Software”), to deal in the Software without restriction, including without limitation the rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED “AS IS”, WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

The ZKTeco SDK and driver remain subject to ZKTeco's own license terms and are not distributed with this project.
 
## Disclaimer
 
This project handles biometric data. Make sure your use complies with the privacy and biometric data laws that apply to you and your clients, and obtain consent where required. This project is not affiliated with ZKTeco.


