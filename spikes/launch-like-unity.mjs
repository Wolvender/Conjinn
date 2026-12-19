// Mirrors ClaudeProcess.BuildStartInfo for an npm .cmd shim on Windows.
import { spawn } from "node:child_process";
const [exe, mcp, sys] = process.argv.slice(2);
const q = (a) => (a.length > 0 && !/[ \t"&|<>^()]/.test(a)) ? a : `"${a.replace(/"/g, '\\"')}"`;
const args = ["-p","--output-format","stream-json","--verbose","--strict-mcp-config","--mcp-config",mcp,
  "--append-system-prompt-file",sys,"--tools","Read,Glob,Grep","--allowedTools","mcp__unity","--model","haiku","--no-session-persistence"];
const line = q(exe) + " " + args.map(q).join(" ");
const child = spawn("cmd.exe", ["/d","/s","/c", `"${line}"`], { windowsVerbatimArguments: true });
child.stdin.end("Use the unity tool to create a Sphere named Ball. Reply in one short sentence.");
let buf = "";
child.stdout.on("data", d => { buf += d; let i; while ((i = buf.indexOf("\n")) >= 0) { const l = buf.slice(0,i); buf = buf.slice(i+1); if (!l.trim()) continue;
  const e = JSON.parse(l);
  if (e.type === "system" && e.subtype === "init") console.log("INIT tools:", e.tools.join(","), "| unity:", e.mcp_servers.find(s=>s.name==="unity")?.status);
  if (e.type === "assistant") for (const b of e.message.content) { if (b.type==="text") console.log("TEXT:", b.text); if (b.type==="tool_use") console.log("TOOL_USE:", b.name, JSON.stringify(b.input)); }
  if (e.type === "result") console.log("RESULT:", e.subtype, "is_error="+e.is_error, "denials="+JSON.stringify(e.permission_denials)); } });
child.stderr.on("data", d => process.stderr.write("STDERR: " + d));
child.on("exit", c => console.log("EXIT", c));
