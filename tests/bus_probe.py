"""Read one demo run independently from NATS JetStream and compare it to the API journal."""
import argparse
import asyncio
import json
import os
from pathlib import Path
import sys
import time

import nats
from nats.js.api import ConsumerConfig, DeliverPolicy

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))
from stand import request


async def check(api, broker, keys, run_id):
    status, trace = request(api + "/v1/runs/" + run_id + "/trace", keys["ALICE_TOKEN"])
    assert status == 200 and any(e["type"] == "ProposalApplied" for e in trace), "Expected an approved run"
    expected = {e["eventId"]: e for e in trace}
    received = {}
    nc = await nats.connect(broker, token=os.environ.get("NATS_TOKEN") or keys["PLATFORM_TOKEN"], connect_timeout=5)
    try:
        js = nc.jetstream()
        # The API may have just committed the decision. Wait for the worker to provision the stream.
        deadline = time.monotonic() + 30
        while True:
            try:
                await js.stream_info("METAGRAPH_EVENTS")
                break
            except nats.js.errors.NotFoundError:
                if time.monotonic() > deadline:
                    raise
                await asyncio.sleep(.25)
        subject = "metagraph.runs." + run_id
        sub = await js.pull_subscribe(subject, stream="METAGRAPH_EVENTS",
            config=ConsumerConfig(deliver_policy=DeliverPolicy.ALL, inactive_threshold=60))
        while received.keys() != expected.keys() and time.monotonic() < deadline:
            try:
                messages = await sub.fetch(batch=1, timeout=2)
            except nats.errors.TimeoutError:
                continue
            for msg in messages:
                e = json.loads(msg.data)
                assert e == expected[e["eventId"]], "Event envelope differs from API journal"
                assert msg.headers["traceparent"] == e["traceParent"]
                assert msg.headers["Nats-Msg-Id"] == e["eventId"]
                received[e["eventId"]] = e
                await msg.ack()
        assert received.keys() == expected.keys(), "Missing broker events"
        return {"stream":"METAGRAPH_EVENTS","subject":subject,"receivedEvents":len(received),
                "appliedEvent":next(e["eventId"] for e in received.values() if e["type"]=="ProposalApplied")}
    finally:
        await nc.close()


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--api", default="http://127.0.0.1:5280")
    parser.add_argument("--broker", default=os.environ.get("NATS_URL") or "nats://127.0.0.1:4422")
    parser.add_argument("--keys", default=Path(".data/keys.env"), type=Path)
    parser.add_argument("--run-id")
    args = parser.parse_args()
    keys = dict(line.split("=",1) for line in args.keys.read_text().splitlines())
    run_id = args.run_id
    if run_id is None:
        code, runs = request(args.api + "/v1/runs", keys["ALICE_TOKEN"])
        if code != 200:
            parser.exit(1, f"Cannot read run history (HTTP {code}).\n")
        for run in runs:
            if run.get("proposalId"):
                status, proposal = request(args.api + "/v1/proposals/" + run["proposalId"], keys["ALICE_TOKEN"])
                if status == 200 and proposal["status"] == "Applied":
                    run_id = run["scope"]["runId"]
                    break
        if run_id is None:
            parser.exit(1, "Approve a proposal first or specify --run-id.\n")
    print(json.dumps(asyncio.run(check(args.api,args.broker,keys,run_id)), indent=2))
