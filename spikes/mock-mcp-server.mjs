// Spike: minimal MCP "Streamable HTTP" server (JSON responses only, no SSE).
// Mirrors what the C# bridge inside Unity will implement, so we can verify
// the protocol against the real Claude Code CLI before writing any C#.
import http from "node:http";

const PORT = Number(process.argv[2] ?? 47801);
const log = (...a) => console.error("[mock-mcp]", ...a);

const tools = [
  {
    name: "create_gameobject",
    description: "Create a GameObject in the open Unity scene.",
    inputSchema: {
      type: "object",
      properties: {
        name: { type: "string" },
        primitive: { type: "string", enum: ["Empty", "Cube", "Sphere", "Capsule", "Cylinder", "Plane", "Quad"] },
        position: { type: "array", items: { type: "number" }, minItems: 3, maxItems: 3 },
      },
      required: ["name"],
      additionalProperties: false,
    },
  },
];

function handle(msg) {
  const { id, method, params } = msg;
  log("<-", method, JSON.stringify(params ?? {}));
  if (id === undefined) return null; // notification: no response body
  switch (method) {
    case "initialize":
      return { jsonrpc: "2.0", id, result: {
        protocolVersion: params?.protocolVersion ?? "2025-06-18",
        capabilities: { tools: {} },
        serverInfo: { name: "unity", version: "0.0.1" },
      } };
    case "tools/list":
      return { jsonrpc: "2.0", id, result: { tools } };
    case "tools/call":
      return { jsonrpc: "2.0", id, result: {
        content: [{ type: "text", text: `Created '${params.arguments.name}' (${params.arguments.primitive ?? "Empty"}) — mock` }],
        isError: false,
      } };
    case "ping":
      return { jsonrpc: "2.0", id, result: {} };
    default:
      return { jsonrpc: "2.0", id, error: { code: -32601, message: `Method not found: ${method}` } };
  }
}

http.createServer((req, res) => {
  log("HTTP", req.method, req.url, "origin=" + (req.headers.origin ?? "<none>"));
  if (req.method !== "POST") { res.writeHead(405).end(); return; }
  let body = "";
  req.on("data", (c) => (body += c));
  req.on("end", () => {
    const msg = JSON.parse(body);
    const out = Array.isArray(msg) ? msg.map(handle).filter(Boolean) : handle(msg);
    if (out === null || (Array.isArray(out) && out.length === 0)) { res.writeHead(202).end(); return; }
    res.writeHead(200, { "Content-Type": "application/json" }).end(JSON.stringify(out));
  });
}).listen(PORT, "127.0.0.1", () => log("listening on", PORT));
