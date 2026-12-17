# airglide

airglide is an open-source version of skydive, the desktop assistant chatgpt launched. it is a native mac app that lives in the menu bar. you talk or type, and it answers on screen, or out loud if you turn on speak replies. it points at things on your screen and works in your apps. you pick the model: a cloud one, a local one or your own endpoint.

site: [getairglide.pages.dev](https://getairglide.pages.dev)

https://github.com/user-attachments/assets/db482a0a-c138-4742-be3a-e120964447fd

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

[Airglide-Windows.zip](https://github.com/castor639/airglide/releases/download/windows-v0.1.1/Airglide-Windows.zip) is a portable build for x64 windows 10 (2004 or later) and windows 11. unzip it and run `Airglide.exe`. setup and known limits are in the [release notes](https://github.com/castor639/airglide/releases/tag/windows-v0.1.1), and the source is in [Windows](Windows). every request in these clips is spoken, and each clip is one continuous take at real speed, recorded with 0.1.1.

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

## download

[Airglide-Mac.dmg](https://github.com/castor639/airglide/releases/latest/download/Airglide-Mac.dmg) for apple silicon macs on macos 14 or later. the build is ad hoc signed, so macos blocks it the first time. don't press return on that first dialog: its default button is move to trash. close it, then open system settings, privacy & security, scroll to the bottom and click open anyway.

[Airglide-Windows.zip](https://github.com/castor639/airglide/releases/download/windows-v0.1.1/Airglide-Windows.zip) for x64 windows 10 (2004 or later) and windows 11. the build is unsigned, so windows smartscreen warns you the first time: more info, run anyway.

## faq

**it does nothing when i ask. why?**
say or type "check my setup", or pick check setup… in the menu. it lists what is missing and how to fix it: a permission, a model, a key, dictation, or a switch that is off. a new model starts with screen context and actions off, so it can only answer in words until you turn them on in settings.

**the mic does nothing.**
airglide recognises speech on your mac, and macos allows that only when dictation is on. turn dictation on in system settings, under keyboard, then tap the mic again. or turn on apple's servers in airglide's voice settings, which sends what you say to apple. typing always works.

**which model does it use?**
none ships with it. in settings you pick openai compatible, anthropic messages, gemini, custom json or mac tools, then add your key and a model id. a model that takes images can use the screen. a text-only model can still act, from the list of controls the front app names.

**can it run locally, or on my own endpoint?**
yes. every provider takes your own url: https anywhere, or http on localhost. mac tools is text only and looks for a server at `127.0.0.1:8080`. airglide starts no server, you run one yourself. for screen help, point openai compatible at a local model that takes images.

**what leaves my mac?**
only what goes to your model provider, plus reply text to elevenlabs if you use its voice. the model gets your request, any rules you saved, the current reply and your last three exchanges. with screen context on, each step adds one screenshot, window titles and app names. with actions on, it adds up to 48 control labels from the front window. speech is recognised on your mac unless you turn on apple's servers. no analytics, no update checks. with a local model and no elevenlabs key, airglide sends nothing off your mac.

**does it stream my screen?**
no. with screen context on it takes one screenshot per step while a request runs, at most 1600 px on the long side, kept in memory only. with screen context off it takes none. the first time, macos asks whether airglide may "directly access your screen and audio". that is macos's wording for any app that takes screenshots this way. airglide takes still pictures only and never records your mac's audio.

**how fast is it?**
opening apps, shortcuts like "new tab" or "scroll down", charts, sums, diagrams and clocks run on your mac with no model call. measured on one mac on 2026-12-17: a built-in command like "make it a pie chart" or "show my files" acts about 1.0 to 1.1 s after you stop talking, and most of that is the pause that decides you have finished. everything else waits on your model: one call for an answer, one per step when it acts. on that mac's own recorded requests `gpt-6-luna` took a median 2.8 s a step, and 2.2 s at low reasoning effort. `--timings` records the same times on your mac.

**what does it cost?**
airglide has no prices. you pay your model provider. in that replay a step sent about 2,100 tokens, nearly all of them cached after the first, and got about 150 to 200 back. commands that run on your mac cost nothing.

**can i stop it?**
press stop or esc, or say "stop". actions are off by default. with them on, each one asks "allow once" first unless you let it run without asking. moving the mouse or typing while it drives the pointer ends the task, and it pauses after ten actions.

**can i type instead of talking?**
yes. click the mark or press `⌥⌘G`, type and press return. typed and spoken requests run the same commands.

**which systems does it run on?**
macos 14 or later on apple silicon. the windows port is under [windows](#windows). there is no build for intel macs, linux, android or ios.

## build

you need macos 14 or later and xcode 16 or newer. the package has no third-party dependencies. `./build.sh` also builds with only the command line tools, from 0.2.3 on. builds of 0.2.2 and earlier made that way crash when airglide opens an app.

```sh
./build.sh
open dist/Airglide.app
```

no api key yet? run `open dist/Airglide.app --args --demo` for a short preview.

`swift test` runs the tests. the mp4 files are in [clips](clips).

mit license. airglide is independent and has no affiliation with openai.
