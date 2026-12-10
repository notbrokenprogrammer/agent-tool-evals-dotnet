"""Local two-process stand. Keys and databases stay in the supplied data directory."""
import argparse
import json
import os
from pathlib import Path
from urllib.parse import urlparse
import secrets
import socket
import subprocess
import time
import urllib.error
import urllib.request

ROOT = Path(__file__).resolve().parents[1]
APP = ROOT / "src/Metagraph"
DLL = APP / "bin/Debug/net10.0/Metagraph.dll"


def credentials(directory):
    directory.mkdir(parents=True, exist_ok=True)
    path = directory / "keys.env"
    if not path.exists():
        with os.fdopen(
            os.open(path, os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o600), "w"
        ) as stream:
            for name in ("ALICE_TOKEN", "BOB_TOKEN", "PLATFORM_TOKEN"):
                stream.write(f"{name}={secrets.token_urlsafe(32)}\n")
    return dict(line.split("=", 1) for line in path.read_text().splitlines())


def request(url, token=None, body=None, method=None, timeout=180):
    headers = {"Content-Type": "application/json"}
    if token:
        headers["Authorization"] = "Bearer " + token
    req = urllib.request.Request(url, data=json.dumps(body).encode() if body is not None else None,
                                 headers=headers, method=method)
    try:
        with urllib.request.urlopen(req, timeout=timeout) as response:
            data = response.read()
            return response.status, json.loads(data) if data else None
    except urllib.error.HTTPError as exc:
        data = exc.read()
        return exc.code, json.loads(data) if data else None


class Stand:
    def __init__(self, directory, api_port=5280, platform_port=5281, **settings):
        self.directory = directory.resolve()
        self.keys = credentials(self.directory)
        self.api = f"http://127.0.0.1:{api_port}"
        self.platform = f"http://127.0.0.1:{platform_port}"
        self.settings = settings
        self.processes = []

    def start(self):
        try:
            for role, url in (("platform", self.platform), ("api", self.api)):
                address = urlparse(url)
                with socket.socket() as probe:
                    probe.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
                    probe.bind((address.hostname, address.port))
                env = {**os.environ, **self.keys, **self.settings, "PLATFORM_URL": self.platform + "/v1",
                       "SERVICE_ROLE": role, "DB_PATH": str(self.directory / (role+".sqlite")), "ASPNETCORE_URLS": url}
                with (self.directory / (role+".log")).open("a") as log:
                    proc = subprocess.Popen(["dotnet", str(DLL)], cwd=APP, env=env, stdout=log, stderr=log)
                self.processes.append(proc)
                for _ in range(150):
                    if proc.poll() is not None:
                        raise RuntimeError(f"{role} exited. See {log.name}")
                    try:
                        if request(url + "/health", timeout=1)[0] == 200:
                            break
                    except (OSError, TimeoutError):
                        pass
                    time.sleep(0.1)
                else:
                    raise RuntimeError(f"{role} did not start")
        except BaseException:
            self.stop()
            raise

    def stop(self):
        for proc in reversed(self.processes):
            proc.terminate()
            try:
                proc.wait(6)
            except subprocess.TimeoutExpired:
                proc.kill()
                proc.wait()
        self.processes.clear()


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--data", type=Path, default=ROOT/".data")
    parser.add_argument("--keys-only", action="store_true")
    args = parser.parse_args()
    stand = Stand(args.data)
    if args.keys_only:
        print(stand.directory / "keys.env")
    else:
        subprocess.run(["dotnet", "build", str(APP)], check=True)
        stand.start()
        print(f"Консоль {stand.api} • Токен Alice в {stand.directory}/keys.env", flush=True)
        try:
            while all(p.poll() is None for p in stand.processes):
                time.sleep(1)
            raise SystemExit("Один из сервисов завершился. Подробности в журналах стенда.")
        except KeyboardInterrupt:
            pass
        finally:
            stand.stop()
