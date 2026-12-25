# Offset uploads with SHA-256

A single-node .NET 10 API for uploading a file in chunks. If the connection drops, the client asks the server for the last committed byte offset and resumes from there. The server verifies each chunk before accepting it and checks the complete file before serving downloads.

## Try a real restart

With the .NET 10 SDK and Python 3.11 or later installed, run these from the repository root.

```sh
dotnet test -c Release
python3 scripts/restart.py
```

The [restart demo](scripts/restart.py) sends half of a 2 MiB file, kills the server process, then starts another process against the same temporary directory. It reads the saved offset, uploads the other half, and compares the download byte for byte.

```text
First chunk committed. Terminating Kestrel.
New process resumed at byte 1048576.
Download matches the original file.
```

## HTTP protocol

Start the local server with `dotnet run --project src/Transfers --urls http://127.0.0.1:5080`. Use a separate storage directory per running server by setting `UploadRoot`. It defaults to `uploads/` inside the project.

| Request | What to send | Expected result |
| --- | --- | --- |
| `POST /uploads` | JSON with `length` in bytes and `sha256` in hex | 201 with upload ID and offset 0 |
| `PATCH /uploads/{id}` | Raw bytes, `Content-Length`, `Upload-Offset`, and hex `Chunk-SHA256` | 200 with the new offset |
| `GET /uploads/{id}` | Upload ID | 200 with the committed offset and completion flag |
| `GET /uploads/{id}/content` | Optional HTTP Range header | 200 or 206 for a verified file, otherwise 404 |

Uploads accept 1 byte to 16 GiB. Each chunk must contain 1 byte to 8 MiB. Send chunks in order for one file. Independent files can upload concurrently. A stale offset returns 409 and the current state. A digest mismatch returns 422 and leaves the committed offset unchanged. If the initial file digest was wrong, start a new upload.

## Why keep a manifest?

A file can grow before its incoming chunk has been fully read or verified. Using its size as the resume offset would silently accept partial data.

1. [UploadStore](src/Transfers/Storage/UploadStore.cs) checks the offset under a process-local lock and removes any uncommitted tail.
2. [ChunkWriter](src/Transfers/Storage/ChunkWriter.cs) copies through a pooled 64 KiB buffer and calculates SHA-256 incrementally.
3. After the data is flushed, the store writes a temporary manifest and renames it over the previous one. The final chunk also triggers a full-file verification pass. This costs an extra sequential read but avoids persisting incremental hash state.
4. Readers see either the previous committed state or the new one. The download route only opens completed files.

The [tests](tests/Transfers.Tests/UploadTests.cs) cover truncated writes, duplicate offsets, concurrent uploads, both digest checks, range downloads and invalid requests.

## Memory measurements

Run `python3 scripts/measure.py` on Linux after a Release build. Each row starts a fresh server, sends 4 MiB chunks and verifies every download. Allow at least 1 GiB of temporary disk space.

| Concurrent clients | File size per client | Peak server RSS |
| ---: | ---: | ---: |
| 1 | 64 MiB | 82.6 MiB |
| 1 | 1 GiB | 91.9 MiB |
| 4 | 256 MiB | 93.5 MiB |

These are single local observations with the .NET 10.0.401 SDK on Linux. The script reads the server process's `VmHWM` from `/proc`. That includes runtime and native memory and excludes the Python client. Results vary by host and runtime.

## Operating limits

Use this demo on localhost. It has no authentication, storage quota or expiration policy. A failed chunk can leave uncommitted bytes until the next retry. The striped locks coordinate a single server process and may serialize unrelated uploads. Multiple writers sharing the same directory would need coordination across processes. The recovery tests cover process termination, with no guarantee for power loss or disk failure.
