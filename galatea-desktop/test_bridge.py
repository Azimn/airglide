import datetime as dt
import http.client
from http.server import BaseHTTPRequestHandler, HTTPServer
import json
import os
from pathlib import Path
import tempfile
import threading
import unittest
from bridge import Server, step, load_host, PROBE

MODEL = "test-local-model"
TOKEN = "a" * 40
PROMPT = "You help with a Windows PC. Return exactly one JSON object, no markdown.\nPrevious requests and answers: []\nUser request: Hello."

class FakeSession:
    def __init__(self):
        self.turns = []
        self.probes = []
    def turn(self, words):
        self.turns.append(words)
        return '{"action":"click","x":0.5,"y":0.5}'
    def infer(self, messages):
        self.probes.append(messages)
        return "ok"

def body(prompt=PROMPT, model=MODEL, image=""):
    return dict(prompt=prompt, model=model, image=image)

class Tests(unittest.TestCase):
    def setUp(self):
        self.session = FakeSession()
        self.server = Server(0, self.session, MODEL, TOKEN)
        self.thread = threading.Thread(target=self.server.serve_forever)
        self.thread.start()
        self.addCleanup(self.server.server_close)
        self.addCleanup(self.thread.join)
        self.addCleanup(self.server.shutdown)
    def request(self, payload, extra=None, path="/step"):
        headers = {"Authorization": "Bearer " + TOKEN, "Content-Type": "application/json"}
        headers.update(extra or {})
        conn = http.client.HTTPConnection("127.0.0.1", self.server.server_port, timeout=5)
        try:
            conn.request("POST", path, json.dumps(payload), headers)
            response = conn.getresponse()
            return response.status, json.loads(response.read())
        finally:
            conn.close()
    def test_native_text_only_contract_and_action_quarantine(self):
        status, result = self.request(body())
        self.assertEqual(status, 200)
        self.assertEqual(result["reply"]["action"], "done")
        self.assertEqual(result["reply"]["message"], '{"action":"click","x":0.5,"y":0.5}')
        self.assertEqual(self.session.turns, ["Hello."])
    def test_marker_in_user_text_preserved(self):
        step(body(PROMPT + "\nUser request: second line"), self.session, MODEL)
        self.assertEqual(self.session.turns, ["Hello.\nUser request: second line"])
    def test_plain_conversation_contract(self):
        status, _ = self.request(body("You are a text assistant. Return exactly one JSON object.\nUser request: Hi"))
        self.assertEqual(status, 200)
    def test_probe_checks_model_without_turn(self):
        self.assertEqual(self.request(body(PROBE))[0], 200)
        self.assertEqual(self.session.turns, [])
        self.assertEqual(len(self.session.probes), 1)
    def test_rejects_image_and_wrong_model(self):
        for payload in (body(image="a"), body(model="other"), body("unrecognized prompt")):
            self.assertEqual(self.request(payload)[0], 400)
        self.assertEqual(self.session.turns, [])
    def test_rejects_browser_origin_host_and_missing_token(self):
        for headers, status in (({"Origin": "http://example.test"},403),
                                ({"Host": "example.test"},403),
                                ({"Authorization": ""},401)):
            self.assertEqual(self.request(body(), headers)[0], status)
        self.assertEqual(self.session.turns, [])
    def test_rejects_non_json_and_wrong_path(self):
        self.assertEqual(self.request(body(), {"Content-Type":"text/plain"})[0],415)
        self.assertEqual(self.request(body(), path="/other")[0],404)
    def test_rejects_oversize(self):
        self.assertEqual(self.request(body("x"*140000))[0],413)
        self.assertEqual(self.session.turns, [])
    def test_backend_failure_no_action(self):
        def fail(_): raise OSError("private details")
        self.session.turn = fail
        status, reply = self.request(body())
        self.assertEqual(status, 503)
        self.assertNotIn("private details", str(reply))
        self.assertNotIn("reply", reply)

class RealDonor(unittest.TestCase):
    @unittest.skipUnless(os.environ.get("GALATEA_TEST_HOST"), "private donor not supplied")
    def test_actual_donor_correction_restart_and_rollback_over_http(self):
        host = load_host(Path(os.environ["GALATEA_TEST_HOST"]))
        observed = []
        class Receiver(BaseHTTPRequestHandler):
            def do_POST(self):
                observed.append((self.path, json.loads(self.rfile.read(int(self.headers["Content-Length"])))))
                self.send_response(200)
                self.end_headers()
                self.wfile.write(b'{"message":{"content":"mock renderer"}}')
            def log_message(self, *_): pass
        mock = HTTPServer(("127.0.0.1",0), Receiver)
        worker = threading.Thread(target=mock.serve_forever)
        worker.start()
        self.addCleanup(mock.server_close)
        self.addCleanup(worker.join)
        self.addCleanup(mock.shutdown)
        with tempfile.TemporaryDirectory() as tmp:
            state, audit = Path(tmp)/"state.json", Path(tmp)/"audit.jsonl"
            now = dt.datetime.now(dt.timezone.utc)
            def fixture(rev):
                return {"schema":1,"scope":"galatea-text-pilot","revision":rev,
                        "written_at":now.isoformat(),"valid_until":(now+dt.timedelta(hours=1)).isoformat(),
                        "decision":{"id":f"test:r{rev}","source":"synthetic","value":f"decision-{rev}"},
                        "mood":{"label":"focused"}}
            def make_session():
                return host.Session(state,audit,lambda messages:host.ollama(mock.server_port,MODEL,messages,42,5))
            def send(session):
                with Server(0,session,MODEL,TOKEN) as server:
                    thread=threading.Thread(target=server.serve_forever)
                    thread.start()
                    try:
                        conn=http.client.HTTPConnection("127.0.0.1",server.server_port,timeout=5)
                        try:
                            conn.request("POST","/step",json.dumps(body()),{"Authorization":"Bearer "+TOKEN,"Content-Type":"application/json"})
                            response=conn.getresponse()
                            return response.status,json.loads(response.read())
                        finally: conn.close()
                    finally:
                        server.shutdown()
                        thread.join()
            state.write_text(json.dumps(fixture(1)))
            session=make_session()
            self.assertEqual(send(session)[0],200)
            state.write_text(json.dumps(fixture(2)))
            self.assertEqual(send(session)[0],200)
            self.assertEqual(send(make_session())[0],200)
            state.write_text(json.dumps(fixture(1)))
            self.assertEqual(send(make_session())[0],400)
            self.assertEqual([path for path,_ in observed],["/api/chat"]*3)
            self.assertIn("decision-1",observed[0][1]["messages"][0]["content"])
            for _,packet in observed[1:]:
                self.assertIn("decision-2",packet["messages"][0]["content"])
                self.assertNotIn("decision-1",str(packet))
                self.assertEqual(packet["messages"][-1]["content"],"Hello.")
            self.assertNotIn("Hello.",audit.read_text())

if __name__ == "__main__":
    unittest.main()
