# airglide

airglide is an open-source version of skydive, the desktop assistant chatgpt launched. you talk or type, and it answers on screen, or out loud if you turn on speak replies. it points at things on your screen and works in your apps. you pick the model: a cloud one, a local one or your own endpoint. many everyday requests need no model at all.

it is a native mac app that lives in the menu bar, with a windows port.

site: [getairglide.pages.dev](https://getairglide.pages.dev)

https://github.com/user-attachments/assets/db482a0a-c138-4742-be3a-e120964447fd

**on this page:** [download](#download) · [first steps](#first-steps) · [works with no model](#works-with-no-model) · [clips](#clips) · [models](#models) · [faq](#faq) · [build](#build)

## download

| | mac | windows |
|---|---|---|
| **file** | [Airglide-Mac.dmg](https://github.com/castor639/airglide/releases/latest/download/Airglide-Mac.dmg) | [Airglide-Windows.zip](https://github.com/castor639/airglide/releases/download/windows-v0.1.1/Airglide-Windows.zip) |
| **runs on** | apple silicon macs, macos 14 or later | x64 pcs, windows 10 (2004 or later) and windows 11 |
| **first run** | the build is ad hoc signed, so macos blocks it the first time. don't press return on that first dialog: its default button is move to trash. close it, then open system settings, privacy & security, scroll to the bottom and click open anyway. | unzip it and run `Airglide.exe`. the build is unsigned, so windows smartscreen warns you the first time: more info, run anyway. |
| **more** | [all releases](https://github.com/castor639/airglide/releases) | setup and known limits are in the [release notes](https://github.com/castor639/airglide/releases/tag/windows-v0.1.1). the source is in [Windows](Windows). |

there is no build for intel macs, linux, android or ios.

## first steps

| to | mac | windows |
|---|---|---|
| **type a request** | click the mark or press `⌥⌘G`, type and press return | click the mark or press `Ctrl+Alt+G`, type and press enter |
| **talk** | tap the mic | press `Ctrl+D` or the mic button and wait for "listening" |
| **stop** | press stop or esc, or say "stop" | press the square or esc, or say "stop" |
| **see what is missing** | say or type "check my setup", or pick check setup… in the menu | pick permissions… from the tray icon |
| **add a model** | settings | the grid button or the tray icon, under models and voice |

typed and spoken requests run the same commands.

## works with no model

opening apps, shortcuts like "new tab" or "scroll down", charts, sums, diagrams and clocks run on your computer with no model call. these examples are from the windows build:

| say | what happens |
|---|---|
| "open calculator" · "switch to edge" | opens the app or brings it to the front |
| "open a new tab" · "scroll down" · "close this tab" | presses the shortcut in the app in front |
| "make a bar chart with live 2, fixture 44, partial 20" · "make it a pie chart" | draws the chart, then redraws it as a pie |
| "what is 84 times 36" · "open calculator and add 2 and 2" | does the sum |
| "draw a clock" · "set the clock to 10:10" | draws a clock you can change and save |
| "draw what we talk about" · "add to diagram: speech under voice control" | starts a live diagram, then adds a part to it |
| "show my files" | shows the newest file it saved |

anything that has to read your screen, a summary, or a chart from a description needs a model.

## clips

click a row to play it.

### mac

these mac clips and the video above were recorded with an earlier build. their requests were played from recorded audio or typed, and the video above is sped up and cut. clips spoken live in one take will replace them.

<details>
<summary><b>voice</b> · talk to it and it answers out loud</summary>

https://github.com/user-attachments/assets/fb4fe962-3551-4ad7-9f56-78e79058f2a3

</details>
<details>
<summary><b>charts</b> · select a table, ask for a chart, then ask for a pie chart</summary>

https://github.com/user-attachments/assets/e5f19fd8-69f7-4cd6-aa09-286797088e5f

</details>
<details>
<summary><b>email drafts</b> · ask it to email the chart. it saves an unsent draft and shows you the file</summary>

https://github.com/user-attachments/assets/c4ca4cd6-019c-46cf-adae-cf3cc8e878a7

</details>
<details>
<summary><b>diagrams</b> · describe a diagram. it draws each part as you speak and saves a png</summary>

https://github.com/user-attachments/assets/2ae00f88-9058-44bc-9992-ee19097b15b1

</details>
<details>
<summary><b>vector clock</b> · ask for a clock. it draws one, sets the hands to 10:10 and saves an svg</summary>

https://github.com/user-attachments/assets/b290af98-03f5-4491-a446-9144837bf02b

</details>
<details>
<summary><b>app control</b> · tell it to switch apps. it opens a chrome tab, then calculator, and presses 7, 8, 9</summary>

https://github.com/user-attachments/assets/65cf0de7-9e23-48e2-8612-95cf951802ec

</details>

### windows

every request in these clips is spoken, and each clip is one continuous take at real speed, recorded with 0.1.1.

<details>
<summary><b>full demo</b> · about eighty seconds in one take, every request spoken, one "allow once" to close a tab</summary>

https://github.com/user-attachments/assets/f07bf69a-9a81-4626-aa91-f7721bc09276

</details>
<details>
<summary><b>voice</b> · it answers on screen, turns the answer red, makes it bigger, clears it and opens calculator</summary>

https://github.com/user-attachments/assets/0b5a68bf-18ee-4fcc-a1ab-e1c404561186

</details>
<details>
<summary><b>charts</b> · a bar chart from five spoken numbers, then a pie chart, a donut chart and a bar chart again</summary>

https://github.com/user-attachments/assets/67d43464-33b2-4998-999a-8738d4437f1c

</details>
<details>
<summary><b>email drafts</b> · it makes a bar chart and a pie chart, drafts it to an example.com address as an unsent .eml and opens the folder in file explorer</summary>

https://github.com/user-attachments/assets/bd4aab6c-40c9-4af1-b11b-53e6c3f756a1

</details>
<details>
<summary><b>vector clock</b> · it draws a clock, sets it to 10:10, adds fine ticks and saves it as meridian</summary>

https://github.com/user-attachments/assets/cc5c1a2a-4cfd-4633-bc34-b33a8ab466b4

</details>
<details>
<summary><b>diagrams</b> · it starts a live diagram, adds four parts as you speak and saves a png</summary>

https://github.com/user-attachments/assets/db5684c6-f155-4546-acd7-b7420692af39

</details>
<details>
<summary><b>app control</b> · it switches to edge, scrolls, opens a new tab, closes it after one "allow once", then opens calculator and adds 2 and 2</summary>

https://github.com/user-attachments/assets/b81a1179-cc69-4b9a-85b9-ed6ee0485ac7

</details>

## parallel assistants

ask while airglide is busy and the request waits its turn on the same assistant. say "meanwhile…" or "in parallel…" to run something alongside in another assistant, up to three at once. a finished extra assistant closes by itself after a few seconds, unless it still shows or plays something, like a panel on the other screen, the movie editor or music. hover over it to keep it open, or close it sooner with ×.

## models

none ships with it. you pick a provider in settings, then add your key and a model id. every provider takes your own url: https anywhere, or http on localhost.

| provider | what it is | notes |
|---|---|---|
| **openai compatible** | any chat completions endpoint, in the cloud or on your own machine | for screen help with a local model, point this at one that takes images |
| **anthropic messages** | anthropic's messages api | |
| **gemini** | google's generatecontent api | |
| **custom json** | your own request and response shape | |
| **mac tools** · **windows tools** | a text-only model server on your own machine, at `127.0.0.1:8080` unless you change the url | airglide starts no server, you run one yourself |

a model that takes images can use the screen. a text-only model can still act, from the list of controls the front app names.

## faq

### getting started

| question | answer |
|---|---|
| **it does nothing when i ask. why?** | **mac:** say or type "check my setup", or pick check setup… in the menu. it lists what is missing and how to fix it: a permission, a model, a key, dictation, or a switch that is off. a new model starts with screen context and actions off, so it can only answer in words until you turn them on in settings.<br>**windows:** pick permissions… from the tray icon to see what windows blocks. then look at the model under models and voice: with "use screen context" off it can't see the screen, and with desktop actions off it can still press shortcuts, type and open apps, but asks before each one. |
| **the mic does nothing.** | **mac:** airglide recognises speech on your mac, and macos allows that only when dictation is on. turn dictation on in system settings, under keyboard, then tap the mic again. or turn on apple's servers in airglide's voice settings, which sends what you say to apple.<br>**windows:** speech is recognised on your pc: by the bundled whisper model on an english windows, by the windows speech recognizer otherwise. if windows keeps the microphone off, the first-run window and the bar name the switch to turn on.<br>typing always works. |
| **can i type instead of talking?** | yes. see [first steps](#first-steps). |
| **can i stop it?** | press stop or esc, or say "stop". a model's actions are off by default.<br>**mac:** with them on, each one asks "allow once" first unless you let it run without asking. moving the mouse or typing while it drives the pointer ends the task, and it pauses after ten actions.<br>**windows:** what you spell out yourself, like "click 7 in calculator" or "scroll down", runs at once. steps that can change or lose your work ask "allow once" first, and sending, deleting, passwords and terminals ask every time. if you move the mouse, click or type while it works, it gives control back to you. a request stops after ten steps. |
| **are the clips real?** | the windows clips are each one continuous take at real speed with every request spoken. the mac clips and the video at the top were recorded with an earlier build: their requests were played from recorded audio or typed, and the top video is sped up and cut. |

### models, speed and cost

| question | answer |
|---|---|
| **which model does it use?** | none ships with it. see [models](#models). |
| **can it run locally, or on my own endpoint?** | yes. every provider takes your own url, and with a local model nothing has to leave your computer. |
| **how fast is it?** | built-in commands run with no model call. on one mac on 2026-12-17, a command like "make it a pie chart" or "show my files" acted about 1.0 to 1.1 s after you stop talking, and most of that is the pause that decides you have finished.<br>everything else waits on your model: one call for an answer, one per step when it acts. on that mac's own recorded requests `gpt-6-luna` took a median 2.8 s a step, and 2.2 s at low reasoning effort.<br>`--timings` records the same times on your own machine, on the mac and on windows. |
| **what does it cost?** | airglide has no prices. you pay your model provider. in that mac replay a step sent about 2,100 tokens, nearly all of them cached after the first, and got about 150 to 200 back. commands that run on your computer cost nothing. |

### privacy

| question | answer |
|---|---|
| **what leaves my computer?** | only what goes to your model provider, plus reply text to elevenlabs if you use its voice.<br>**mac:** the model gets your request, any rules you saved, the current reply and your last three exchanges. with screen context on, each step adds one screenshot, window titles and app names. with actions on, it adds up to 48 control labels from the front window.<br>**windows:** the model gets your request and recent context. with screen context on, each step adds one screenshot of the display you chose, app names and up to 48 control labels from the front window.<br>speech is recognised on your own machine, unless you turn on apple's servers on a mac. no analytics, no update checks. with a local model and no elevenlabs key, airglide sends nothing off your computer. |
| **does it stream my screen?** | no. with screen context on it takes one screenshot per step while a request runs, kept in memory only. on a mac that is at most 1600 px on the long side. with screen context off it takes none.<br>the first time, macos asks whether airglide may "directly access your screen and audio". that is macos's wording for any app that takes screenshots this way. airglide takes still pictures only and never records your mac's audio. |

### platforms

| question | answer |
|---|---|
| **which systems does it run on?** | macos 14 or later on apple silicon, and x64 windows 10 (2004 or later) or windows 11. there is no build for intel macs, linux, android or ios. |
| **where are the known limits?** | for windows, in the [release notes](https://github.com/castor639/airglide/releases/tag/windows-v0.1.1). for the mac, in the notes of each [release](https://github.com/castor639/airglide/releases). |

## build

### mac

you need macos 14 or later and xcode 16 or newer. the package has no third-party dependencies. `./build.sh` also builds with only the command line tools, from 0.2.3 on. builds of 0.2.2 and earlier made that way crash when airglide opens an app.

```sh
./build.sh
open dist/Airglide.app
```

no api key yet? run `open dist/Airglide.app --args --demo` for a short preview.

`swift test` runs the tests. the mp4 files are in [clips](clips).

### windows

you need an x64 windows machine with the .net 8 sdk and powershell. from the [Windows](Windows) folder:

```powershell
.\build.ps1
.\dist\Get-Media.ps1 -Whisper
.\dist\Airglide.exe
```

`.\release.ps1` builds the exact zip of a release, byte for byte, so you can compare its sha-256 with the one in the release notes. more is in [Windows/README.md](Windows/README.md).

## license

mit license. airglide is independent and has no affiliation with openai.
