"""Console client for the P-17 scenario. Select --decision to apply or reject."""
import argparse
from pathlib import Path
from stand import request

if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--url",default="http://127.0.0.1:5280")
    parser.add_argument("--keys",type=Path,default=Path(".data/keys.env"))
    parser.add_argument("--decision",choices=["approve","reject"],default="approve")
    parser.add_argument("--provider",choices=["demo","local","cloud","qwen"],default="demo")
    parser.add_argument("--model")
    args = parser.parse_args()
    secrets = dict(line.split("=",1) for line in args.keys.read_text().splitlines())
    def api(route,body=None,method=None):
        status, data = request(args.url+"/v1"+route,secrets["ALICE_TOKEN"],body,method)
        if status >= 300:
            raise SystemExit(f"{status}: {data}")
        return data
    before = api("/objects/P-17")
    if before["supervisorId"]:
        raise SystemExit("Карточка уже заполнена. Для повторного показа запустите стенд с новой папкой данных.")
    agent = api("/agents/project-editor")
    if args.provider != agent["settings"]["provider"] or args.model:
        settings = dict(agent["settings"],provider=args.provider,
                        model=args.model or {"demo":"scripted-v1","local":"qwen3:4b-instruct-2507-q4_K_M","cloud":"gpt-oss:120b","qwen":"qwen3.8-flash"}[args.provider])
        api("/agents/project-editor",settings,"PUT")
    run = api("/agents/project-editor/runs",{"sessionId":"defense","taskId":"check-p17",
        "prompt":"Найди руководителя проекта P-17 по протоколу и предложи заполнить карточку."})
    if run["status"] != "Completed":
        raise SystemExit(f"Запуск {run['scope']['runId']}: {run['error']}")
    path = "/proposals/"+run["proposalId"]
    proposal = api(path)
    print("До решения:",api("/objects/P-17"))
    print("Предложение:",proposal["teacherId"],"по",proposal["sourceId"],"—",proposal["reason"])
    print("Решение:",api(path+"/decision",{"action":args.decision})["status"])
    print("После решения:",api("/objects/P-17"))
    print("Трасса:",run["scope"]["runId"],"→",[e["type"] for e in api("/runs/"+run["scope"]["runId"]+"/trace")])
