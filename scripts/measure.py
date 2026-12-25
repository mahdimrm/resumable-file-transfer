"""Measure server peak RSS on Linux, using a fresh Kestrel process for each workload."""
import concurrent.futures
import hashlib
import http.client
import json
import os
from pathlib import Path
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]
APP = ROOT / "src/Transfers/bin/Release/net10.0/Transfers.dll"
CHUNK = bytes(range(256)) * 16384  # 4 MiB
DIGEST = hashlib.sha256(CHUNK).hexdigest()


def request(conn, method, path, body=b"", headers=None):
    conn.request(method, path, body, headers or {})
    response = conn.getresponse()
    content = response.read()
    if response.status >= 300:
        raise RuntimeError(response.status, content[:300])
    return json.loads(content)


def transfer(port, count, checksum):
    conn = http.client.HTTPConnection("127.0.0.1", port, timeout=120)
    state = request(conn, "POST", "/uploads", json.dumps({
        "length": len(CHUNK) * count, "sha256": checksum
    }), {"Content-Type": "application/json"})
    path = "/uploads/" + state["id"]
    for i in range(count):
        result = request(conn, "PATCH", path, CHUNK, {
            "Chunk-SHA256": DIGEST, "Upload-Offset": str(i * len(CHUNK))
        })
    if not result["complete"]:
        raise RuntimeError(result)
    conn.request("GET", path + "/content")
    response = conn.getresponse()
    if response.status != 200 or hashlib.file_digest(response, "sha256").hexdigest() != checksum:
        raise RuntimeError("Downloaded bytes differ")
    conn.close()


def measure(mib, clients):
    count = mib // 4
    expected = hashlib.sha256()
    for _ in range(count):
        expected.update(CHUNK)
    with tempfile.TemporaryDirectory() as root:
        proc = subprocess.Popen(
            ["dotnet", str(APP), "--urls", "http://127.0.0.1:0"],
            env={**os.environ, "UploadRoot": root, "Logging__LogLevel__Microsoft.AspNetCore": "Warning"},
            stdout=subprocess.PIPE, text=True)
        try:
            for line in proc.stdout:
                if "Now listening on:" in line:
                    port = int(line.rsplit(":", 1)[1])
                    break
            else:
                raise RuntimeError("Kestrel did not start")
            with concurrent.futures.ThreadPoolExecutor(max_workers=clients) as workers:
                jobs = [workers.submit(transfer, port, count, expected.hexdigest()) for _ in range(clients)]
                for job in jobs:
                    job.result()
            status = Path(f"/proc/{proc.pid}/status").read_text()
            peak = next(int(line.split()[1]) for line in status.splitlines() if line.startswith("VmHWM:"))
            print(f"{clients} x {mib} MiB verified, server peak RSS {peak / 1024:.1f} MiB", flush=True)
        finally:
            proc.terminate()
            proc.wait(timeout=15)


if __name__ == "__main__":
    for workload in [(64, 1), (1024, 1), (256, 4)]:
        measure(*workload)
