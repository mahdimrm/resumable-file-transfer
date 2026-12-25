import { copyFile, mkdir } from "node:fs/promises";

const vendor = "src/Transfers/wwwroot/vendor";
await mkdir(vendor, { recursive: true });
await copyFile("node_modules/tus-js-client/dist/tus.js", vendor + "/tus.js");
await copyFile("node_modules/tus-js-client/LICENSE", vendor + "/tus.LICENSE.txt");
