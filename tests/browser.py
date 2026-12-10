"""Verify the defense flow in a browser against two fresh services."""
import argparse
from datetime import datetime, timezone
import json
import os
from pathlib import Path
from tempfile import TemporaryDirectory

from playwright.sync_api import expect, sync_playwright

from integration import Stand, free_port
from stand import request


def check(page, stand):
    errors = []
    page.on("pageerror", lambda error: errors.append(str(error)))
    page.goto(stand.api)
    expect(page.locator("#health-dot")).to_have_class("light ok")

    def login():
        page.locator("#token").fill(stand.keys["ALICE_TOKEN"])
        page.locator("#connect").click()
        expect(page.locator("#run")).to_be_enabled()

    login()
    page.locator("#run").click()
    expect(page.locator("#source")).to_contain_text("T-3")
    expect(page.locator("#supervisor")).to_have_text("Пока не указан")
    page.locator("#reject").click()
    expect(page.locator("#proposal-state")).to_have_text("Отклонено")
    expect(page.locator("#version")).to_have_text("1")

    page.locator("#composer summary").click()
    page.locator("#run").click()
    expect(page.locator("#approve")).to_be_visible()
    page.locator("#logout").click()
    login()
    page.get_by_role("button", name="Журнал запусков").click()
    page.locator("#open-proposal").click()
    page.locator("#approve").click()
    expect(page.locator("#proposal-state")).to_have_text("Применено")
    expect(page.locator("#version")).to_have_text("2")
    expect(page.locator("#supervisor")).to_contain_text("T-3")
    stand.stop()
    stand.start()
    page.locator("[data-page=history]").click()
    expect(page.locator("#events")).to_contain_text("Изменение записано")
    page.locator("[data-page=memory]").click()
    page.locator("#new-session").click()
    expect(page.locator("#memory-count")).to_have_text("1")
    page.locator("#recall").click()
    expect(page.locator("#recall-answer")).to_contain_text("T-3")
    expect(page.locator("#recall-answer")).to_contain_text("D-9")

    page.set_viewport_size({"width": 390, "height": 844})
    for tab in ("review", "history", "memory"):
        page.locator(f"[data-page={tab}]").click()
        expect(page.locator("#" + tab)).to_be_visible()
        assert page.evaluate("document.documentElement.scrollWidth <= innerWidth"), tab
    assert not errors, errors


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--provider", choices=["demo", "local", "cloud"], default="demo")
    parser.add_argument("--model")
    parser.add_argument("--receipt", type=Path, help="Write observed results from this fresh stand")
    args = parser.parse_args()
    if args.provider != "demo" and not args.model:
        parser.error("--model is required for a live provider")
    with TemporaryDirectory() as directory, sync_playwright() as playwright:
        stand = Stand(Path(directory), free_port(), free_port())
        stand.start()
        try:
            token = stand.keys["ALICE_TOKEN"]
            def get(route):
                status, value = request(stand.api + "/v1" + route, token)
                assert status == 200, status
                return value
            if args.provider != "demo":
                route = "/agents/project-editor"
                config = {**get(route)["settings"], "provider":args.provider, "model":args.model,
                          "tools":["GetObject","QueryProtocols","GetFragment","CreateProposal"]}
                assert request(stand.api + "/v1" + route, token, config, "PUT")[0] == 200
                expect.set_options(timeout=150000)
            with playwright.chromium.launch(executable_path=os.getenv("BROWSER_PATH")) as browser:
                check(browser.new_page(viewport={"width": 1440, "height": 900}), stand)
            if args.receipt:
                milestones = []
                for run in reversed(get("/runs")):
                    rid = run["scope"]["runId"]
                    trace = get("/runs/" + rid + "/trace")
                    outcome = (get("/proposals/" + run["proposalId"])["status"] if run["proposalId"] else "Recall")
                    milestones.append({"outcome":outcome, "runId":rid, "model":run["model"],
                        "elapsedMs":run["elapsedMs"], "traceId":trace[0]["traceId"],
                        "tools":[e["details"]["name"] for e in trace if e["type"] == "ToolCalled"],
                        "sources":run["answer"]["contextSources"]})
                assert [m["outcome"] for m in milestones] == ["Rejected", "Applied", "Recall"]
                receipt = {"time":datetime.now(timezone.utc).isoformat(), "provider":args.provider,
                    "runs":milestones, "cardAfterRestart":get("/objects/P-17"),
                    "browserWidths":[1440,390], "servicesRestartedBeforeRecall":True}
                args.receipt.write_text(json.dumps(receipt, ensure_ascii=False, indent=2) + "\n")
            print("Browser checks passed on desktop and mobile sizes.")
        finally:
            stand.stop()
