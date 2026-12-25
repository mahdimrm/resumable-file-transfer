# Resumable video ingest with tus and ASP.NET Core

Upload a video, interrupt the transfer and continue from the last byte stored by the server. The browser uses [tus-js-client](https://github.com/tus/tus-js-client) and the .NET 10 API uses [tusdotnet](https://github.com/tusdotnet/tusdotnet). You can preview the original source and seek through it after upload.

## Why this matters for video on demand

An editor uploading a large source video over an unreliable connection can lose hours if a disconnect forces a restart. The [tus protocol](https://tus.io/protocols/resumable-upload) gives each upload a URL and lets the client ask which bytes the server already holds. [Cloudflare Stream](https://developers.cloudflare.com/stream/uploading-videos/resumable-uploads/) uses this approach for large video uploads.

This demo covers ingest and source preview. A VOD service would typically validate the media, transcode it to multiple bitrates, package it for streaming and distribute it through a CDN. Those steps are outside this demo.

## Try it locally

Install .NET 10 and Node.js 24. From the repository root, run the following.

```sh
npm ci
dotnet run --project src/Transfers --urls http://127.0.0.1:5080
```

Open [the upload page](http://127.0.0.1:5080). Choose an MP4 or WebM, pause, then resume. To test recovery across a refresh, select the same unchanged file again in the same browser. The client stores a reference to the upload in local storage. Use a large file or browser network throttling to make the pause easier to see.

## Follow an upload

| Request | What happens |
| --- | --- |
| `OPTIONS /tus` | Discover the protocol version, size limit and supported extensions. |
| `POST /tus` | Send the file length and optional metadata. Keep the upload URL returned in `Location`. |
| `PATCH /tus/{id}` | Append bytes with `Upload-Offset` and `application/offset+octet-stream`. A stale offset returns 409. |
| `HEAD /tus/{id}` | Read the server's committed offset before resuming. |
| `GET /videos/{id}/source` | Fetch the completed source, with HTTP range support for seeking. This route belongs to the application. |

The browser sends 4 MiB chunks. The [server](src/Transfers/Tus/TusEndpoints.cs) limits each file to 16 GiB. The [preview endpoint](src/Transfers/Tus/VideoSource.cs) checks completion and restricts playback MIME types to MP4 and WebM. Metadata is client-provided and cannot establish whether a file is valid media.

## Verify the behavior

```sh
dotnet test -c Release
npm test
npm run test:browser
```

- [Protocol tests](tests/Transfers.Tests/TusProtocolTests.cs) check discovery, version negotiation, size limits, stale offsets, and checksum retries.
- [Client restart test](scripts/tus-resume.mjs) stops after the first chunk, terminates Kestrel, and uses a new client to resume from disk. It verifies the complete download and a byte range. To use a small local video instead of test bytes, run `npm test -- path/to/clip.mp4`. This test harness loads the fixture into memory.
- [Browser tests](tests/browser/ingest.spec.mjs) require Google Chrome and FFmpeg. They generate a silent WebM test pattern, verify seeking, and check that pausing and resuming creates only one upload.

## Storage and compatibility

The demo is designed for one server process on localhost. Files persist under `UploadRoot/tus` and there is no automatic expiration. The default root is the project's `uploads` directory. Before exposing this publicly, add access control for uploads and previews, quotas, abandoned-file cleanup and media validation.

The existing [SHA-256 upload API](legacy.md) remains available at `/uploads` with its original storage layout, restart test and memory measurements. Its JSON requests and checksums are separate from tus. The tus disk store advertises SHA-1 for optional per-request checksums. The browser demo uses ordinary tus uploads and does not claim whole-file SHA-256 validation.
