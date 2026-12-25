import { createServer } from "node:http";
import { createReadStream } from "node:fs";
import { stat } from "node:fs/promises";
import { extname, join, resolve, sep } from "node:path";
import { fileURLToPath } from "node:url";

// Serves the repository's js/ folder so /demo/main.js can import ../src/index.js.
const jsRoot = resolve(fileURLToPath(new URL("..", import.meta.url)));

const TYPES = new Map([
  [".html", "text/html; charset=utf-8"],
  [".js", "text/javascript; charset=utf-8"],
  [".mjs", "text/javascript; charset=utf-8"],
  [".css", "text/css; charset=utf-8"],
  [".json", "application/json; charset=utf-8"],
]);

const port = parsePort();

function parsePort() {
  const fromArg = process.argv[2];
  const raw = fromArg != null && fromArg !== "" ? fromArg : (process.env.PORT || "8080");
  if (!/^\d+$/.test(String(raw))) {
    console.error("Port must be an integer from 0 to 65535.");
    process.exit(1);
  }
  const value = Number(raw);
  if (value > 65535) {
    console.error("Port must be an integer from 0 to 65535.");
    process.exit(1);
  }
  return value;
}

/**
 * @param {string} pathname
 * @returns {{ redirect: string } | { error: number } | { file: string, trailingSlash: boolean }}
 */
function targetFor(pathname) {
  let pathOnly;
  try {
    pathOnly = decodeURIComponent(pathname);
  } catch {
    return { error: 400 };
  }
  if (pathOnly.includes("\0")) return { error: 400 };
  if (pathOnly === "/") return { redirect: "/demo/" };
  const relative = pathOnly.replace(/^[/\\]+/, "");
  const full = resolve(jsRoot, relative);
  if (full !== jsRoot && !full.startsWith(jsRoot + sep)) return { error: 403 };
  return { file: full, trailingSlash: pathOnly.endsWith("/") };
}

/**
 * @param {import("node:http").IncomingMessage} req
 * @param {import("node:http").ServerResponse} res
 */
async function handle(req, res) {
  const method = req.method ?? "GET";
  if (method !== "GET" && method !== "HEAD") {
    res.writeHead(405, {
      Allow: "GET, HEAD",
      "Content-Type": "text/plain; charset=utf-8",
    });
    if (method === "HEAD") res.end();
    else res.end("Method not allowed");
    return;
  }

  const url = new URL(req.url ?? "/", "http://127.0.0.1");
  const target = targetFor(url.pathname);
  if ("error" in target) {
    const message = target.error === 400 ? "Bad request" : "Forbidden";
    res.writeHead(target.error, { "Content-Type": "text/plain; charset=utf-8" });
    if (method === "HEAD") res.end();
    else res.end(message);
    return;
  }
  if ("redirect" in target) {
    res.writeHead(302, { Location: target.redirect });
    res.end();
    return;
  }

  let filePath = target.file;
  let info;
  try {
    info = await stat(filePath);
  } catch {
    sendText(res, method, 404, "Not found");
    return;
  }

  if (info.isDirectory()) {
    if (!target.trailingSlash) {
      const location = url.pathname.endsWith("/") ? url.pathname : `${url.pathname}/`;
      res.writeHead(302, { Location: location });
      res.end();
      return;
    }
    filePath = join(filePath, "index.html");
    try {
      info = await stat(filePath);
    } catch {
      sendText(res, method, 404, "Not found");
      return;
    }
  }

  if (!info.isFile()) {
    sendText(res, method, 404, "Not found");
    return;
  }

  const type = TYPES.get(extname(filePath).toLowerCase()) ?? "application/octet-stream";
  res.writeHead(200, {
    "Content-Type": type,
    "Content-Length": info.size,
    "Cache-Control": "no-cache",
    "X-Content-Type-Options": "nosniff",
  });
  if (method === "HEAD") {
    res.end();
    return;
  }
  const stream = createReadStream(filePath);
  stream.on("error", () => {
    res.destroy();
  });
  stream.pipe(res);
}

/**
 * @param {import("node:http").ServerResponse} res
 * @param {string} method
 * @param {number} status
 * @param {string} message
 */
function sendText(res, method, status, message) {
  res.writeHead(status, { "Content-Type": "text/plain; charset=utf-8" });
  if (method === "HEAD") res.end();
  else res.end(message);
}

const server = createServer((req, res) => {
  handle(req, res).catch((error) => {
    console.error(error);
    if (res.headersSent) {
      res.destroy();
      return;
    }
    res.writeHead(500, { "Content-Type": "text/plain; charset=utf-8" });
    res.end("Internal error");
  });
});

server.on("error", (error) => {
  if (error && error.code === "EADDRINUSE") {
    console.error(`Port ${port} is already in use.`);
  } else {
    console.error(error);
  }
  process.exit(1);
});

server.listen(port, "127.0.0.1", () => {
  const address = server.address();
  const actual = address && typeof address === "object" ? address.port : port;
  console.log(`http://127.0.0.1:${actual}/`);
});
