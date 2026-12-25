import assert from "node:assert/strict";
import { spawn } from "node:child_process";
import { once } from "node:events";
import { randomBytes } from "node:crypto";
import { mkdtemp, readFile, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { createInterface } from "node:readline";
import tus from "tus-js-client";

const root = await mkdtemp(join(tmpdir(), "video-ingest-"));
const bytes = process.argv[2] ? await readFile(process.argv[2]) : randomBytes(2_000_003);
const chunkSize = Math.min(256 * 1024, Math.floor(bytes.length / 3));
assert.ok(chunkSize > 0);
const requests = [];

async function withServer(run) {
  const proc = spawn("dotnet", ["bin/Release/net10.0/Transfers.dll", "--urls", "http://127.0.0.1:0"], {
    cwd: "src/Transfers",
    env: { ...process.env, UploadRoot: root },
    stdio: ["ignore", "pipe", "inherit"]
  });
  const lines = createInterface({ input: proc.stdout });
  try {
    for await (const line of lines) {
      const match = line.match(/Now listening on: (http:\/\/127\.0\.0\.1:\d+)/);
      if (match) return await run(match[1]);
    }
    throw new Error("Kestrel did not start");
  } finally {
    if (proc.exitCode === null && proc.signalCode === null) {
      const exited = once(proc, "exit");
      proc.kill("SIGKILL");
      await exited;
    }
  }
}

function upload(origin, previousPath) {
  return new Promise((resolve, reject) => {
    const client = new tus.Upload(bytes, {
      endpoint: origin + "/tus",
      uploadUrl: previousPath ? origin + previousPath : null,
      metadata: { filename: "source.mp4", filetype: "video/mp4" },
      chunkSize,
      retryDelays: [],
      onBeforeRequest(req) {
        requests.push([req.getMethod(), req.getHeader("Upload-Offset")]);
      },
      onChunkComplete(_, accepted) {
        if (!previousPath && accepted === chunkSize) {
          client.abort().then(() => resolve(new URL(client.url).pathname), reject);
        }
      },
      onSuccess: () => resolve(new URL(client.url).pathname),
      onError: reject
    });
    client.start();
  });
}

try {
  const path = await withServer(async origin => {
    const path = await upload(origin);
    const id = path.split("/").pop();
    assert.equal((await fetch(origin + "/videos/" + id + "/source")).status, 404);
    return path;
  });

  requests.length = 0;
  await withServer(async origin => {
    const resumed = await upload(origin, path);
    assert.equal(resumed, path);
    assert.equal(requests[0][0], "HEAD");
    assert.deepEqual(requests[1], ["PATCH", String(chunkSize)]);
    assert.ok(!requests.some(([method]) => method === "POST"));
    const source = origin + "/videos/" + path.split("/").pop() + "/source";
    const response = await fetch(source);
    assert.equal(response.status, 200);
    assert.equal(response.headers.get("content-type"), "video/mp4");
    assert.deepEqual(Buffer.from(await response.arrayBuffer()), bytes);
    const part = await fetch(source, { headers: { Range: "bytes=1-2" } });
    assert.equal(part.status, 206);
    assert.deepEqual(Buffer.from(await part.arrayBuffer()), bytes.subarray(1, 3));
    console.log("Resumed after restart at byte", chunkSize, "and verified", bytes.length, "bytes plus a range request.");
  });
} finally {
  await rm(root, { force: true, recursive: true });
}
