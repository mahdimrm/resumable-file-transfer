import { test, expect } from "@playwright/test";
import { execFileSync } from "node:child_process";

test("the browser can upload and seek in a video source", async ({ page }, testInfo) => {
  const file = testInfo.outputPath("clip.webm");
  execFileSync("ffmpeg", [
    "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=12",
    "-t", "2", "-an", "-c:v", "libvpx", "-y", file
  ]);
  await page.goto("/");
  await page.locator("#file").setInputFiles(file);
  const video = page.locator("video");
  await expect(video).toBeVisible();
  await expect.poll(() => video.evaluate(element => element.readyState)).toBeGreaterThan(0);
  await video.evaluate(element => { element.currentTime = 1; });
  await expect.poll(() => video.evaluate(element => element.seeking)).toBe(false);
  await expect(page.getByRole("status")).toContainText("Upload complete");
});

test("pause and resume keep the original upload URL", async ({ page }) => {
  let created = 0;
  let heads = 0;
  let release;
  const gate = new Promise(resolve => { release = resolve; });
  let hold = true;
  await page.route("**/tus/**", async route => {
    const method = route.request().method();
    if (method === "HEAD") heads++;
    if (method === "PATCH" && hold) {
      hold = false;
      await gate;
    }
    await route.continue();
  });
  page.on("request", req => {
    if (req.method() === "POST" && req.url().endsWith("/tus")) created++;
  });
  await page.goto("/");
  await page.locator("#file").setInputFiles({
    name: "pause.webm", mimeType: "video/webm", buffer: Buffer.alloc(512 * 1024)
  });
  await expect.poll(() => hold).toBe(false);
  await page.getByRole("button", { name: "Pause" }).click();
  await expect(page.getByRole("button", { name: "Resume" })).toBeVisible();
  release();
  await page.getByRole("button", { name: "Resume" }).click();
  await expect(page.getByRole("button", { name: "Upload another" })).toBeVisible();
  expect(created).toBe(1);
  expect(heads).toBeGreaterThan(0);
});
