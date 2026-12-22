"""Opt-in, text-only Airglide adapter for an existing local Galatea pilot."""
import argparse
import hmac
import importlib.util
import json
import os
from pathlib import Path
from http.server import BaseHTTPRequestHandler, HTTPServer
import socket

MAX_BODY = 128 * 1024
PROBE = 'Reply with exactly {"action":"done","message":"ok"} and no other text.'
MARKER = "\nUser request: "

def load_host(path):
    spec = importlib.util.spec_from_file_location("private_galatea_host", path)
    if spec is None or spec.loader is None:
        raise ValueError("Cannot load the local Galatea host")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module

def step(payload, session, model):
    if not isinstance(payload, dict) or set(payload) != {"prompt", "model", "image"}:
        raise ValueError("Expected the documented Custom JSON template")
    if payload["model"] != model or payload["image"] != "":
        raise ValueError("Model mismatch or screen context is enabled")
    prompt = payload["prompt"]
    if not isinstance(prompt, str):
        raise ValueError("Expected a text prompt")
    if prompt == PROBE:
        # Exercise the configured local model, without changing the donor session.
        reply = session.infer([{"role": "user", "content": "Reply with ok."}])
        if not isinstance(reply, str) or not reply.strip():
            raise ValueError("Local model returned no probe text")
        return {"action": "done", "message": "ok"}
    head, separator, tail = prompt.partition(MARKER)
    # The selected profile is conversational only. Never forward the desktop
    # workspace, action instructions, previous steps, or screenshot.
    if not separator or not head.startswith(("You are a text assistant.", "You help with a Windows PC.")):
        raise ValueError("Only the text-only Airglide conversation contract is supported")
    words = tail.strip()
    if not 1 <= len(words) <= 4000:
        raise ValueError("Request must have 1 to 4000 characters")
    reply = session.turn(words)
    if not isinstance(reply, str) or not reply.strip() or len(reply) > 12000:
        raise ValueError("Invalid Galatea reply")
    # The donor returns prose, not trusted desktop actions.
    return {"action": "done", "message": reply}

class Server(HTTPServer):
    def __init__(self, port, session, model, token):
        if len(token) < 32 or not token.isascii() or not token.isalnum():
            raise ValueError("Use an ASCII alphanumeric token of at least 32 characters")
        self.session, self.model, self.token = session, model, token
        super().__init__(("127.0.0.1", port), Handler)

class Handler(BaseHTTPRequestHandler):
    def setup(self):
        super().setup()
        self.connection.settimeout(10)

    def log_message(self, *_):
        pass  # No conversation or credential logs.

    def do_POST(self):
        def respond(status, obj):
            data = json.dumps(obj).encode()
            self.send_response(status)
            self.send_header("Content-Type", "application/json")
            self.send_header("Cache-Control", "no-store")
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)
        if self.path != "/step":
            return respond(404, {"error": "Unknown endpoint"})
        if self.headers.get("Host") != f"127.0.0.1:{self.server.server_port}" or self.headers.get("Origin") is not None:
            return respond(403, {"error": "Local native clients only"})
        supplied = self.headers.get("Authorization", "")
        if not hmac.compare_digest(supplied.encode(), ("Bearer " + self.server.token).encode()):
            return respond(401, {"error": "Invalid local token"})
        if self.headers.get_content_type() != "application/json" or self.headers.get("Transfer-Encoding"):
            return respond(415, {"error": "Expected JSON with Content-Length"})
        try:
            size = int(self.headers.get("Content-Length", "0"))
            if not 0 < size <= MAX_BODY:
                return respond(413, {"error": "Invalid request size"})
            payload = json.loads(self.rfile.read(size))
            result = step(payload, self.server.session, self.server.model)
        except (ValueError, KeyError, TypeError, UnicodeError, socket.timeout):
            return respond(400, {"error": "Invalid request or unavailable pilot state"})
        except Exception:
            return respond(503, {"error": "Local Galatea inference unavailable"})
        return respond(200, {"reply": result})

def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--host", type=Path, required=True, help="Private existing Galatea host.py")
    p.add_argument("--state", type=Path, required=True)
    p.add_argument("--audit", type=Path, required=True)
    p.add_argument("--model", required=True)
    p.add_argument("--port", type=int, default=8765)
    p.add_argument("--ollama-port", type=int, default=11434)
    args = p.parse_args()
    token = os.environ.get("GALATEA_DESKTOP_TOKEN", "")
    if not args.state.is_file() or args.state.resolve() == args.audit.resolve():
        p.error("Supply a separate existing synthetic state file and audit path")
    module = load_host(args.host.resolve())
    session = module.Session(args.state, args.audit,
        lambda messages: module.ollama(args.ollama_port, args.model, messages, 42, 120))
    with Server(args.port, session, args.model, token) as server:
        print(f"Galatea text pilot on http://127.0.0.1:{server.server_port}/step", flush=True)
        server.serve_forever()

if __name__ == "__main__":
    main()
