# Benchmark kit

## Model stand-in and replay

Two standard-library Python 3 scripts (3.9 or later, macOS or Linux, nothing to install) that measure the
cloud-model part of a request without the app: `model_stub.py` records the exact requests the app sends,
and `replay_openai.py` sends those recordings to a real OpenAI-compatible endpoint and times and judges
the replies.

### model_stub.py: a stand-in model that records

```sh
python3 scripts/bench/model_stub.py --port 8765 --record scripts/bench/fixtures/my-set \
  --captured-commit "$(git rev-parse --short HEAD)" --captured-os "macOS 15.5" --captured-display 1024x768
```

Then, in Airglide's Manage Models, add a profile with provider **OpenAI compatible**, endpoint
`http://127.0.0.1:8765/v1/chat/completions`, any model id and any key (for example `stub`). The Mac tools
provider works on the same path; the Messages API (`/v1/messages`) and Gemini
(`/v1beta/models/{model}:generateContent`) paths answer in their own shapes. The stub listens on
127.0.0.1 only, prints one line per call to standard error, and stops cleanly on SIGTERM or Ctrl-C.

- Replies are canned: `{"action":"done","message":"Stub reply"}` unless `--replies FILE` says otherwise
  (see `stub_replies.json` for the format: match by request text or id, content, refusal, finish reason,
  per-reply delay, HTTP error status with `Retry-After`).
- `--delay-ms` and `--chunk-ms` add simulated delays. Token counts in replies are made up. Nothing timed
  against the stub says anything about a real model.
- Streaming (`"stream": true`) is answered with chat completion chunks as server-sent events. Only the
  chat completions path streams.

**What a fixture holds** (`<request id>.<call>.json`, see the shared format): the request id (from the
`User request:` line of the instruction, matched against `say` and `variants` in `requests.json`; an
unlisted request gets a slug of its words), the call number, the provider, the path without its query
string, what `--captured-*` gave, the body size in bytes, and the exact JSON body with each inline image
replaced by `{"$image": "<file>"}` and written next to it byte for byte.

**What is never recorded or printed**: request headers (so no `Authorization`, `x-api-key` or
`x-goog-api-key` value), query strings (where a `key=` can hide), and any call whose body holds one of
those key values (it is answered but not saved). The body itself is kept as sent, including window
titles, app names and control labels, so capture only on a machine with nothing private on screen.

### replay_openai.py: replay recordings against a real endpoint

```sh
(umask 077; pbpaste > ~/.openai-key)      # once: the key from the clipboard into a private file
python3 scripts/bench/replay_openai.py --fixtures scripts/bench/fixtures/my-set \
  --models MODEL_A,MODEL_B --key-file ~/.openai-key --dry-run | head -1     # how many calls
python3 scripts/bench/replay_openai.py --fixtures scripts/bench/fixtures/my-set \
  --models MODEL_A,MODEL_B --key-file ~/.openai-key --max-requests 300 --out results.csv
```

Options: `--base-url` (default `https://api.openai.com/v1`; plain HTTP only on localhost), `--repeats`
(default 3), `--effort VALUE` (adds `"reasoning_effort": VALUE`, any value the endpoint accepts),
`--stream`, `--only id,id.call`, `--requests FILE` (default `requests.json` next to the script; a
fixture folder may also hold its own `requests.json`), `--timeout` (default 60 s without data, as the
app), `--max-requests` (default 100; a run that needs more is refused before anything is sent),
`--resume` (continue an interrupted CSV without repeating its calls), `--dry-run`.

- The key is read only from `--key-file` or `OPENAI_API_KEY`, sent only in the `Authorization` header to
  the `--base-url` host, and never printed or written. Error messages from the API are shown as type and
  message only, and withheld if they hold any part of the key.
- The body is the fixture's body with the image put back and `model` set. Nothing else changes unless
  `--effort` or `--stream` is given. Calls are made one at a time over one kept-alive connection, as the
  app's URLSession does; the time to open it is in `seconds_connect`, not in `seconds_total`.
- Every call is a row, written as soon as it ends. HTTP 429 is waited out (`Retry-After`, at most 120 s,
  three times) and the call is made again as a new row with the next `attempt` number. Nothing else is
  retried.
- The fixtures folder default skips the synthetic set; name a folder with `--fixtures` to replay it.

The CSV has the shared header
`id,call,model,effort,repeat,http_status,seconds_total,seconds_to_first_action,tokens_in,tokens_out,action,verdict,detail`
followed by `tokens_reasoning,tokens_cached,lenient_valid,stream,attempt,seconds_connect,seconds_to_first_token,finish_reason,fixture_set,host`.

- `seconds_total`: request sent to whole body received. `seconds_to_first_action`: with `--stream`, until
  the streamed text first holds one complete action that passes the app's checks; without it, the same
  as `seconds_total`. It is blank when the app would reject the reply.
- `verdict`: `invalid` when the app as it is today would reject the reply (finish reason other than
  `stop`, a refusal, not exactly one JSON action after stripping one leading code fence, an action that
  fails `Action.validated()`, or a control id that is not in the recorded list); otherwise `right` or
  `wrong` against `model_expect` for the first call of a request, or `unjudged` (no `model_expect`, a
  later call, a click by coordinates when the prompt gives control centres but no frames, or an
  expectation such as a mouse move that a planning reply cannot express). A shortcut expectation is
  always `wrong`, because a planning reply has no shortcut action. `error`: no reply to judge (HTTP
  error or no answer); `http_status` and `detail` say which.
- `lenient_valid`: whether a forgiving reader (text around the JSON, a fence anywhere, `<think>` blocks)
  would have found a valid action, so the cost of strict reading shows.
- The summary per model counts each call once, gives median and worst times, median tokens, and HTTP
  errors by status. Later repeats of the same body can be served from the provider's prompt cache
  (see `tokens_cached`), which the app's changing screenshots would not get, so the summary also gives
  the median for repeat 1 alone.

### Synthetic set

`fixtures/synthetic/` holds seven made-up calls written by `make_synthetic_fixtures.py`: instruction text
copied from the app's source, invented window and control lists, and a 64x40 grey JPEG made by the
script. Every file is marked `"synthetic": true`. Results on the synthetic set show only that the tools
work; they say nothing about any model.
