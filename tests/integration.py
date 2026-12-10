"""Black-box acceptance suite. Each test owns two HTTP services and fresh SQLite files."""
import concurrent.futures
from datetime import datetime, timezone
import json
import os
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import socket
import sys
import tempfile
import time
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))
from stand import Stand, request
from check_platform import check as check_core_contract


def free_port():
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        return sock.getsockname()[1]


class Acceptance(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory()
        self.addCleanup(self.tmp.cleanup)
        self.stand = Stand(Path(self.tmp.name), free_port(), free_port())
        self.stand.start()
        self.addCleanup(self.stand.stop)
        self.agent = "project-editor"

    def call(self, path, body=None, user="ALICE", method=None, status=200):
        code, result = request(self.stand.api + "/v1" + path, self.stand.keys[user+"_TOKEN"], body, method)
        self.assertEqual(code, status, result)
        return result

    def execute(self, user="ALICE"):
        return self.call("/agents/"+self.agent+"/runs", {"sessionId":"session-1","taskId":"task-1",
            "prompt":"Найди руководителя проекта P-17 по протоколу и предложи заполнить карточку."}, user=user)

    def propose(self, user="ALICE"):
        run = self.execute(user)
        self.assertEqual(run["status"], "Completed", run)
        self.assertEqual(run["scope"]["userId"], user.lower())
        return run["proposalId"]

    def decide(self, pid, action, **opts):
        return self.call("/proposals/"+pid+"/decision", {"action":action}, **opts)

    def test_catalog_restart_and_auth(self):
        self.assertEqual(request(self.stand.api+"/v1/agents")[0], 401)
        settings = self.call("/agents/project-editor")["settings"]
        self.call("/agents", {**settings, "provider":"invalid"}, status=400)
        a = self.call("/agents", {**settings,"allowedUsers":[]}, status=201)
        path = "/agents/"+a["id"]
        self.call(path, user="BOB", status=404)
        self.call(path, {**settings,"name":"Вторая версия"}, method="PUT")
        self.stand.stop()
        self.stand.start()
        self.assertEqual(self.call(path)["version"],2)
        self.call(path, method="DELETE", status=204)
        self.call(path, status=404)

    def test_reject_and_isolation(self):
        pid = self.propose()
        self.call("/runs/"+pid,user="BOB",status=404)
        self.assertEqual([r["scope"]["runId"] for r in self.call("/runs")], [pid])
        self.assertEqual(self.call("/runs", user="BOB"), [])
        self.decide(pid,"approve",user="BOB",status=404)
        self.assertEqual(self.decide(pid,"reject")["status"],"Rejected")
        self.decide(pid,"approve",status=409)
        self.assertIsNone(self.call("/objects/P-17")["supervisorId"])
        self.assertTrue(self.call("/agents/project-editor/memory?sessionId=session-1&taskId=task-1"))
        self.assertFalse(self.call("/agents/project-editor/memory?sessionId=session-1&taskId=task-1",user="BOB"))

    def test_approve_race_conflict_memory_bus(self):
        one, two = self.propose(), self.propose()
        p = self.call("/proposals/"+one)
        self.assertEqual((p["sourceId"],p["teacherId"],p["expectedVersion"]),("D-9","T-3",1))
        self.assertIsNone(self.call("/objects/P-17")["supervisorId"])
        with concurrent.futures.ThreadPoolExecutor(max_workers=4) as pool:
            decisions = list(pool.map(lambda _: self.decide(one,"approve"),range(4)))
        self.assertEqual({d["appliedVersion"] for d in decisions},{2})
        self.assertEqual(self.call("/objects/P-17")["supervisorId"],"T-3")
        self.assertEqual(self.decide(two,"approve",status=409)["code"],"version_conflict")
        self.assertEqual(self.call("/proposals/"+two)["status"],"Conflict")
        self.stand.stop()
        self.stand.start()
        self.assertEqual(self.decide(one,"approve")["appliedVersion"],2)
        after_restart = self.call("/agents/project-editor/runs", {"sessionId":"new","taskId":"new",
            "prompt":"Кто руководит P-17 и каков источник?", "mode":"recall"})
        self.assertEqual(after_restart["contextRecords"], 1)
        self.assertEqual(after_restart["status"], "Completed")
        self.assertEqual(after_restart["answer"]["contextSources"], ["D-9"])
        self.assertIn("T-3", after_restart["answer"]["text"])
        self.assertIsNone(after_restart["proposalId"])
        settings = self.call("/agents/project-editor")["settings"]
        self.call("/agents/project-editor", {**settings, "memoryLimit": 1}, method="PUT")
        # The preceding recall also saved a newer episode and working record in this session.
        restricted = self.call("/agents/project-editor/runs", {"sessionId":"new","taskId":"new",
            "prompt":"Кто руководит P-17 и каков источник?", "mode":"recall"})
        self.assertEqual((restricted["status"], restricted["answer"]["contextSources"]), ("Completed", ["D-9"]))
        path = "/agents/project-editor/memory?sessionId=another&taskId=another&q=P-17"
        facts = self.call(path)
        self.assertEqual([(f["kind"],f["origin"]["runId"],f["author"]) for f in facts],[("semantic",one,"alice")])
        self.assertFalse(self.call(path,user="BOB"))
        trace = self.call("/runs/"+one+"/trace")
        self.assertEqual(sum(e["type"]=="ProposalApplied" for e in trace),1)
        self.assertTrue(trace[0]["traceId"])
        self.assertEqual(len({e["traceId"] for e in trace}), 1)
        tools = [e["details"]["name"] for e in trace if e["type"]=="ToolCalled"]
        self.assertEqual(tools,["GetObject","QueryProtocols","GetFragment","CreateProposal"])
        for _ in range(40):
            _, events = request(self.stand.platform+"/v1/events?runId="+one,self.stand.keys["PLATFORM_TOKEN"])
            if len(events) == len(trace):
                break
            time.sleep(.1)
        self.assertEqual({e["eventId"] for e in trace},{e["eventId"] for e in events})

    def test_permission_revoked_and_bad_output(self):
        pid = self.propose("BOB")
        path = "/agents/"+self.agent
        settings = self.call(path)["settings"]
        self.call(path,{**settings,"tools":["GetObject"],"allowedUsers":[]},method="PUT")
        self.decide(pid,"approve",user="BOB",status=403)
        run = self.execute()
        self.assertEqual(run["status"],"Failed")
        self.assertIsNotNone(run["error"])
        trace = self.call("/runs/"+run["scope"]["runId"]+"/trace")
        self.assertFalse(any(e["type"]=="ProposalCreated" for e in trace))

    def test_platform_contract(self):
        base, token = self.stand.platform+"/v1", self.stand.keys["PLATFORM_TOKEN"]
        self.assertEqual(check_core_contract(base, base, token, token)["sourceVersion"], 1)
        self.assertEqual(request(base+"/objects/D-9",self.stand.keys["ALICE_TOKEN"])[0],401)
        self.assertEqual(request(base+"/query",token,{"language":"v2","expression":"x","projectId":"P-17"})[0],400)
        self.assertEqual(request(base+"/objects/D-9/related",token)[1][0]["teacherId"],"T-3")
        scope = {"agentId":"agent","userId":"alice","runId":"run","sessionId":"s","taskId":"t"}
        cmd = {"name":"review-card","projectId":"P-17","origin":scope}
        self.assertEqual(request(base+"/processes",token,cmd),request(base+"/processes",token,cmd))
        self.assertEqual(request(base+"/processes",token,{**cmd,"name":"other"})[0],422)

    def test_model_deadline_and_error_trace(self):
        class SlowOllama(BaseHTTPRequestHandler):
            def do_POST(self):
                time.sleep(3)
                self.close_connection = True
            def log_message(self, *_):
                pass
        server = ThreadingHTTPServer(("127.0.0.1", 0), SlowOllama)
        threading.Thread(target=server.serve_forever, daemon=True).start()
        self.addCleanup(server.server_close)
        self.addCleanup(server.shutdown)
        self.stand.stop()
        self.stand.settings.update(OLLAMA_URL=f"http://127.0.0.1:{server.server_port}",RunTimeoutSeconds="1")
        self.stand.start()
        path = "/agents/"+self.agent
        settings = self.call(path)["settings"]
        self.call(path,{**settings,"provider":"local","model":"slow"},method="PUT")
        run = self.execute()
        self.assertEqual((run["status"],run["error"]),("Failed","timeout"))
        trace = self.call("/runs/"+run["scope"]["runId"]+"/trace")
        self.assertEqual(trace[-1]["type"],"AgentRunFailed")
        failure = next(e for e in trace if e["type"] == "ModelFailed")
        self.assertGreater(failure["details"]["elapsedMs"], 0)

    @unittest.skipUnless(os.environ.get("LIVE_PROVIDER"),"set LIVE_PROVIDER=local, cloud or qwen")
    def test_live_provider(self):
        provider = os.environ["LIVE_PROVIDER"]
        path = "/agents/"+self.agent
        settings = self.call(path)["settings"]
        self.call(path,{**settings,"provider":provider,"model":os.environ["LIVE_MODEL"],
            "tools":["GetObject","QueryProtocols","GetFragment","CreateProposal"]},method="PUT")
        run = self.execute()
        trace = self.call("/runs/"+run["scope"]["runId"]+"/trace")
        self.assertEqual(run["status"],"Completed",run)
        called = [e["details"]["name"] for e in trace if e["type"] == "ToolCalled"]
        self.assertTrue({"QueryProtocols","GetFragment","CreateProposal"}.issubset(called), called)
        self.assertTrue(any(e["type"] == "ModelResponded" and e["details"]["provider"] == provider for e in trace))
        pending = self.call("/proposals/" + run["proposalId"])
        self.assertEqual((pending["projectId"], pending["teacherId"], pending["sourceId"], pending["status"]),
                         ("P-17", "T-3", "D-9", "Pending"))
        self.assertIsNone(self.call("/objects/P-17")["supervisorId"])
        self.assertEqual(self.decide(run["proposalId"],"approve")["appliedVersion"],2)
        self.stand.stop()
        self.stand.start()
        recall = self.call(path+"/runs", {"sessionId":"next", "taskId":"recall", "mode":"recall",
            "prompt":"Кто руководит проектом P-17? Укажи ID преподавателя и ID протокола."})
        self.assertEqual(recall["status"], "Completed", recall)
        self.assertEqual(recall["answer"]["contextSources"], ["D-9"])
        self.assertIn("T-3", recall["answer"]["text"])
        self.assertIn("D-9", recall["answer"]["text"])
        if output := os.environ.get("LIVE_RECEIPT"):
            replies = [e["details"] for e in trace if e["type"] == "ModelResponded"]
            receipt = {"verifiedAtUtc":datetime.now(timezone.utc).isoformat(timespec="seconds"),
                       "responses":[{k:r.get(k) for k in ("elapsedMs","inputTokens","outputTokens")} for r in replies],
                       "provider":provider, "model":run["model"], "runId":run["scope"]["runId"],
                       "traceId":trace[0]["traceId"], "toolCalls":called, "elapsedMs":run["elapsedMs"],
                       "projectId":pending["projectId"], "teacherId":pending["teacherId"], "sourceId":pending["sourceId"],
                       "appliedVersion":self.call("/objects/P-17")["version"], "recallRunId":recall["scope"]["runId"],
                       "recallSources":recall["answer"]["contextSources"], "verifiedAfterRestart":True}
            Path(output).write_text(json.dumps(receipt, ensure_ascii=False, indent=2) + "\n")


if __name__ == "__main__":
    unittest.main(verbosity=2)
