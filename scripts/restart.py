"""Stop Kestrel halfway through a transfer and resume it in a new process."""
import hashlib
import http.client
import json
import os
import subprocess
import tempfile
from contextlib import contextmanager
from pathlib import Path

APP = Path(__file__).resolve().parents[1] / "src/Transfers/bin/Release/net10.0/Transfers.dll"


@contextmanager
def serve(root):
    process = subprocess.Popen(
        ["dotnet", str(APP), "--urls", "http://127.0.0.1:0"],
        env={**os.environ, "UploadRoot": root, "Logging__LogLevel__Microsoft.AspNetCore": "Warning"},
        stdout=subprocess.PIPE, text=True)
    try:
        for line in process.stdout:
            if "Now listening on:" in line:
                port = int(line.rsplit(":", 1)[1])
                break
        else:
            raise RuntimeError("Server did not start")
        connection = http.client.HTTPConnection("127.0.0.1", port, timeout=30)
        try:
            yield connection
        finally:
            connection.close()
    finally:
        process.kill()
        process.wait(timeout=10)


def call(conn, method, path, body=b"", headers=None):
    conn.request(method, path, body, headers or {})
    response = conn.getresponse()
    content = response.read()
    if response.status >= 300:
        raise RuntimeError(response.status, content[:300])
    return content


def append(conn, path, offset, data):
    return json.loads(call(conn, "PATCH", path, data, {
        "Upload-Offset": str(offset),
        "Chunk-SHA256": hashlib.sha256(data).hexdigest(),
    }))


def demonstrate(root):
    data = os.urandom(2 * 1024 * 1024)
    with serve(root) as conn:
        manifest = {"length": len(data), "sha256": hashlib.sha256(data).hexdigest()}
        state = json.loads(call(conn, "POST", "/uploads", json.dumps(manifest),
                                {"Content-Type": "application/json"}))
        path = "/uploads/" + state["id"]
        append(conn, path, 0, data[:len(data) // 2])
        print("First chunk committed. Terminating Kestrel.")

    with serve(root) as conn:
        offset = json.loads(call(conn, "GET", path))["offset"]
        if offset != len(data) // 2:
            raise RuntimeError(f"Unexpected offset: {offset}")
        print(f"New process resumed at byte {offset}.")
        append(conn, path, offset, data[offset:])
        if call(conn, "GET", path + "/content") != data:
            raise RuntimeError("Downloaded bytes differ")
        print("Download matches the original file.")


if __name__ == "__main__":
    with tempfile.TemporaryDirectory() as root:
        demonstrate(root)
