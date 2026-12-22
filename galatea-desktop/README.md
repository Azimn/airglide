# Galatea Desktop integration pilot

This is an opt-in Windows embodiment experiment. Airglide remains the desktop
interface and action authority. An existing, separately installed Galatea
text pilot remains responsible for local identity and state assembly. The
adapter does not implement a second cognitive architecture or a history store.
It invokes the private donor's existing Session and Ollama functions directly.

## Qualification and scope

Airglide baseline: bcf369ae420cce96260c71ec3f9ee6dd64bc7592. The existing
Windows review policy, action execution, native command routing, microphone
recognition and profile architecture are unchanged. The text adapter consumes
the Custom JSON request contract in Windows/Core/Client.cs. It only returns
a done action with literal prose. Native actions still go through Airglide's
existing reviews. Text requests that need screen context or model-planned
actions are intentionally not supported by this profile.

The private donor is the separately obtained Galatea text-host pilot, not a
new production memory service. Obtain its host.py and set_state.py from the
authorized private project checkout. Its Session(path, audit, infer) and
ollama(port, model, messages, seed, timeout) interfaces are required. The
validated donor version can recover an assembly revision from its audit
journal and rejects stale or conflicting snapshots. The pilot is synthetic,
not canonical shared history. No private source, snapshots, history, secrets,
or actual user text are included here. Use a single writer, keep the state
and audit together, and never point the pilot at production data.

## Windows local setup

Prerequisites: Python 3.10+, .NET 8 SDK for building Airglide, a running local
Ollama with a suitable text model already installed, and optionally a local
Kokoro-FastAPI-compatible service. Do not route either local service to an
external inference provider. These commands are PowerShell, from this fork's
checked-out development branch. Substitute the authorized private pilot path.

```powershell
$pilot = 'C:\path\to\private\galatea-text-host'
$trial = Join-Path $env:LOCALAPPDATA 'GalateaDesktopPilot'
New-Item -ItemType Directory -Force $trial | Out-Null
python "$pilot\set_state.py" start --state "$trial\state.json"
$env:GALATEA_DESKTOP_TOKEN = python -c "import secrets; print(secrets.token_hex(32))"
$env:GALATEA_DESKTOP_TOKEN
ollama list
python .\galatea-desktop\bridge.py --host "$pilot\host.py" --state "$trial\state.json" --audit "$trial\audit.jsonl" --model YOUR_LOCAL_MODEL
```

Choose an actual model ID from Ollama. Copy the generated token directly to
Airglide's key field, not into a commit or shared log. Keep the console
private. Start the bridge only after the fixture has been prepared. The
two-hour synthetic fixture expires; start a clean separate trial directory
rather than extending an old fixture. Never run two hosts against the same
state/audit pair.

In a separate PowerShell window, build and launch using the upstream instructions:

```powershell
dotnet test Windows/Tests --nologo
dotnet build Windows/Airglide.csproj --nologo
# Optional, only when the local Kokoro service is running:
$env:AIRGLIDE_KOKORO_ENDPOINT = 'http://127.0.0.1:8880/v1/audio/speech'
.\Windows\bin\Debug\net8.0-windows\win-x64\Airglide.exe
```

For Airglide's native direct Ollama setup without Galatea, use the built-in
OpenAI compatible provider with http://127.0.0.1:11434/v1/chat/completions.
Choose an installed model and disable vision for a text-only model.

For Galatea, create a separate profile:

| Setting | Value |
| --- | --- |
| Name | Galatea Desktop (pilot) |
| Provider | Custom JSON |
| Full POST URL | http://127.0.0.1:8765/step |
| Model | Same exact ID passed to bridge.py |
| Header | Authorization |
| Bearer prefix | Enabled |
| Key | Generated GALATEA_DESKTOP_TOKEN |
| Use screen context | Off |
| Allow desktop actions with individual approval | Off |
| JSON template | `{"model":"$model","prompt":"$prompt","image":"$jpeg"}` |
| Response path | reply |

Save and use the profile. The probe calls the configured local model with
a neutral synthetic prompt and checks the transport without exercising
state. A successful probe is not an identity or memory qualification.

Ask a neutral conversational question matching the synthetic fixture.
In another console, run `python "$pilot\set_state.py" correct --state "$trial\state.json"`.
Ask again, then stop and restart the bridge using the same state and audit
and ask again. The private donor should admit the correction, not the old
decision. Do not equate request assembly with actual model comprehension.

The adapter binds IPv4 loopback only, rejects browser-origin requests,
requires the profile's bearer token, rejects screenshot payloads and
unexpected model IDs, bounds requests and never returns executable actions.
It serializes requests through a single HTTPServer. The original Galatea
pilot controls context history and audit. Airglide cancellation does not yet
cancel an already-running donor inference; local backend timeout is 120
seconds. Identity is shared across this single pilot process, not across
independent Airglide sessions or surfaces. Use one private profile and one
operator only.

## Optional Kokoro voice

The opt-in environment variable above selects a local speech synthesizer
for the Windows process. It sends model kokoro, voice af_jessica, input text
and WAV format to the configured numeric IPv4 loopback endpoint only.
The target contract is documented at
[remsky/Kokoro-FastAPI](https://github.com/remsky/Kokoro-FastAPI/blob/master/docs/integrations/openai.md).
The speaker button and existing output settings still control speech.
The normal playback queue, cancellation, meter and microphone feedback
gate are reused. The voice settings dialog still describes ElevenLabs;
its separate voice preview/catalog is not a Kokoro configuration UI.
When the variable is unset, the original ElevenLabs/system voice behavior
is retained. With Kokoro selected, normal spoken replies do not fall back
to ElevenLabs. The pre-existing optional Windows voice fallback may handle
loader failures. The process-wide setting applies to all spoken replies,
including selections, while enabled. Do not enable it for sensitive content
unless the local speech service is trusted. No local live Kokoro service was
available for this test.

## Verification, December 22, 2026

The private original donor suite passed 29 discovered test invocations
(13 distinct methods, some inherited or repeated by discovery). The new
adapter suite passed 10 tests, including an actual private donor import,
HTTP loopback to a mock Ollama receiver, synthetic correction, cold restart,
and rollback refusal. No private pilot files were published with these tests.

```powershell
cd galatea-desktop
$env:GALATEA_TEST_HOST = "$pilot\host.py"
python -m unittest -v
```

Without GALATEA_TEST_HOST the standalone tests run, and the actual-donor
test is skipped. The backend in these tests is a fixed-response receiver,
not live Ollama. The Linux execution environment had Python 3.12 but no
.NET SDK or Windows runtime, so the existing Airglide C# baseline and new
Kokoro C# tests were not executed here. The Windows pipeline and native
profile need build and runtime qualification before shipping. No production
Galatea state, upstream main, or desktop permission settings were changed.
