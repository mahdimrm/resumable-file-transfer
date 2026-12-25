const find = selector => document.querySelector(selector);
const drop = find("#drop");
const fileInput = find("#file");
const action = find("#action");
const statusLine = find("#status");
const video = find("video");
const maxSize = 16 * 1024 ** 3;
let active;
let paused = false;

function progress(sent, total) {
  find("progress").value = sent / total;
  find("#percent").textContent = Math.floor(sent * 100 / total) + "%";
  find("#bytes").textContent = [sent, total].map(n => (n / 1024 ** 2).toFixed(2)).join(" / ") + " MiB";
}

function setPaused(value, message) {
  paused = value;
  action.textContent = value ? "Resume" : "Pause";
  statusLine.textContent = message;
}

async function start(file) {
  if (!window.tus || !file || active) return;
  if (!["video/mp4", "video/webm"].includes(file.type) || !file.size || file.size > maxSize) {
    statusLine.textContent = "Choose a nonempty MP4 or WebM file up to 16 GiB.";
    return;
  }
  drop.hidden = true;
  find("#transfer").hidden = false;
  find("#name").textContent = file.name;
  progress(0, file.size);
  action.disabled = true;
  setPaused(false, "Checking for a previous upload…");

  active = new tus.Upload(file, {
    endpoint: new URL("/tus", location.origin).href,
    chunkSize: 4 * 1024 ** 2,
    retryDelays: [0, 1000, 3000, 5000],
    removeFingerprintOnSuccess: true,
    metadata: { filename: file.name, filetype: file.type },
    onProgress: progress,
    onError() { setPaused(true, "Transfer interrupted. Resume to retry or refresh to choose another file."); },
    onSuccess() {
      const id = new URL(active.url).pathname.split("/").pop();
      video.src = "/videos/" + encodeURIComponent(id) + "/source";
      video.hidden = false;
      action.textContent = "Upload another";
      statusLine.textContent = "Upload complete. Preview the original video.";
      active = null;
    }
  });

  try {
    const previous = await active.findPreviousUploads();
    const match = previous.find(item => item.uploadUrl && new URL(item.uploadUrl).origin === location.origin);
    if (match) active.resumeFromPreviousUpload(match);
    statusLine.textContent = match ? "Resuming from the server offset…" : "Uploading source video…";
  } catch {
    statusLine.textContent = "Browser storage unavailable. Keep this page open to resume.";
  }
  action.disabled = false;
  active.start();
}

action.addEventListener("click", async () => {
  if (!active) return location.reload();
  if (paused) {
    setPaused(false, "Resuming from the server offset…");
    active.start();
  } else {
    action.disabled = true;
    try {
      await active.abort();
      if (active) setPaused(true, "Paused. The server keeps the uploaded bytes.");
    } finally {
      action.disabled = false;
    }
  }
});
fileInput.addEventListener("change", () => start(fileInput.files[0]));
drop.addEventListener("dragover", event => { event.preventDefault(); drop.classList.add("active"); });
drop.addEventListener("dragleave", () => drop.classList.remove("active"));
drop.addEventListener("drop", event => {
  event.preventDefault();
  drop.classList.remove("active");
  start(event.dataTransfer.files[0]);
});
video.addEventListener("error", () => {
  statusLine.textContent = "Upload complete. This browser could not preview the source format.";
});
if (!window.tus) {
  fileInput.disabled = true;
  statusLine.textContent = "Client missing. Run npm ci in the repository root, then restart the server.";
}
