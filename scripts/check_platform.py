"""Read P-17 and its evidence through the configured core and MetaQuery contracts."""
import json
import os
from urllib.parse import urlsplit

from stand import request


def check(core, query_service, core_key, query_key):
    def read(base, path, key, body=None):
        code, result = request(base.rstrip("/") + path, key, body, timeout=15)
        if code != 200:
            raise RuntimeError(f"{urlsplit(base).hostname}{path} returned HTTP {code}")
        return result

    project = read(core, "/objects/P-17", core_key)
    params = {"language":"metaquery-v1", "expression":"for $d in related($project, 'protocol') return $d", "projectId":"P-17"}
    ids = read(query_service, "/query", query_key, params)
    if "D-9" not in ids:
        raise RuntimeError("MetaQuery did not find D-9 for P-17")
    evidence = read(core, "/objects/D-9", core_key)
    relations = read(core, "/objects/D-9/related", core_key)
    teacher = read(core, "/objects/T-3", core_key)
    expected = {"projectId":"P-17","sourceId":"D-9","teacherId":"T-3"}
    if (project["id"], project["kind"], evidence["id"], evidence["kind"], teacher["id"], teacher["kind"]) != (
        "P-17", "project", "D-9", "protocol", "T-3", "teacher"
    ) or expected not in relations or "T-3" not in evidence["text"]:
        raise RuntimeError("The objects or their evidence links differ from the P-17 fixture")
    return {"coreHost":urlsplit(core).hostname, "queryHost":urlsplit(query_service).hostname,
            "relation":expected, "projectVersion":project["version"], "sourceVersion":evidence["version"]}


if __name__ == "__main__":
    core = os.environ["PLATFORM_URL"]
    core_key = os.environ["PLATFORM_TOKEN"]
    result = check(core, os.environ.get("METAQUERY_URL") or core, core_key, os.environ.get("METAQUERY_TOKEN") or core_key)
    print(json.dumps(result, ensure_ascii=False, indent=2))
