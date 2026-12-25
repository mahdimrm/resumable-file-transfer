import { defineConfig } from "@playwright/test";

const baseURL = "http://127.0.0.1:5187";
export default defineConfig({
  testDir: "./tests/browser",
  use: { baseURL, channel: "chrome" },
  webServer: {
    command: "dotnet run --no-build -c Release --project src/Transfers --urls " + baseURL,
    url: baseURL,
    env: { UploadRoot: process.cwd() + "/test-results/uploads" }
  }
});
