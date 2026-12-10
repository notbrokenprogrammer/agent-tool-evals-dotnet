"""Verify two independent application event flows through the same gateway and RabbitMQ."""
import json
import os
from pathlib import Path
import sys
import time
from uuid import UUID

import pika

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "scripts"))
from stand import request


def run():
    base = "https://localhost:8443/api"
    token = dict(line.split("=", 1) for line in Path(".data/keys.env").read_text().splitlines())["ALICE_TOKEN"]
    agent = base + "/llm-agents/v1"
    def call(url, body=None, method=None, key=None):
        code, result = request(url, key, body, method, timeout=20)
        assert code == 200, (url, code)
        return result
    credentials = pika.PlainCredentials("reports_demo", os.environ["BROKER_PASSWORD"])
    connection = pika.BlockingConnection(pika.ConnectionParameters("127.0.0.1", 45672, credentials=credentials))
    try:
        channel = connection.channel()
        exchange = "metagraph.events.v1"
        channel.exchange_declare(exchange=exchange, exchange_type="fanout", durable=True)
        queue = channel.queue_declare(queue="", exclusive=True).method.queue
        channel.queue_bind(queue=queue, exchange=exchange)

        report_url = base + "/reports/definitions/c1785ff7-9e11-4417-a130-874ce103bdaa"
        report = call(report_url)
        saved = call(report_url, {"title":"Проверка общей шины", "author":"integration-test",
                     "expectedRevision":report["revision"]}, "PUT")
        deadline = time.monotonic() + 45
        while True:
            code, bi = request(base + "/bi/events/" + saved["eventId"], timeout=10)
            if code == 200: break
            assert code == 404 and time.monotonic() < deadline, "BI did not confirm the report event"
            time.sleep(.25)
        assert bi["eventId"] == saved["eventId"] and bi["result"] == "applied", bi

        result = call(agent + "/agents/project-editor/runs", {
            "sessionId":"gateway", "taskId":"p17", "prompt":"Найди руководителя проекта P-17 по протоколу."}, key=token)
        assert result["status"] == "Completed"
        pid = result["proposalId"]
        approved = call(agent + "/proposals/" + pid + "/decision", {"action":"approve"}, key=token)
        assert approved["status"] == "Applied" and approved["appliedVersion"] == 2
        rid = result["scope"]["runId"]
        events = call(agent + "/runs/" + rid + "/trace", key=token)
        expected = {e["eventId"]:e for e in events}
        received = set()
        deadline = time.monotonic() + 45
        while received != expected.keys():
            assert time.monotonic() < deadline, "Missing events from RabbitMQ"
            method, _, data = channel.basic_get(queue)
            if method is None:
                time.sleep(.1)
                continue
            envelope = json.loads(data)
            assert "urn:message:Metagraph:TraceEvent" in envelope["messageType"]
            message = envelope["message"]
            event = expected[message["eventId"]]
            assert message["type"] == event["type"]
            assert message["origin"] == event["origin"] and message["traceId"] == event["traceId"]
            assert message["schemaVersion"] == event["schemaVersion"] and message.get("details") == event.get("details")
            assert UUID(envelope["messageId"]).hex == event["eventId"] and UUID(envelope["correlationId"]).hex == rid
            assert envelope["headers"]["traceparent"] == event["traceParent"]
            received.add(event["eventId"])
            channel.basic_ack(method.delivery_tag)
        return {"gatewayRoute":"/api/llm-agents/", "broker":"RabbitMQ", "transport":"MassTransit",
                "exchange":exchange, "receivedAgentEvents":len(received), "agentRunId":rid,
                "traceId":events[0]["traceId"], "appliedVersion":approved["appliedVersion"],
                "biReceipt":bi["eventId"], "biResult":bi["result"], "modelProfile":result["provider"]}
    finally:
        connection.close()


if __name__ == "__main__":
    receipt = run()
    print(json.dumps(receipt, ensure_ascii=False, indent=2))
