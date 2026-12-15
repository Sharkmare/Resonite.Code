// The client half of the Language Server Protocol's base layer: starts `resonite-code lsp`, frames messages
// with Content-Length headers, matches responses to requests and hands notifications to a listener.
// It uses nothing of VS Code, so the grammar test runner can drive it against the real server.
"use strict";

const childProcess = require("child_process");
const fs = require("fs");
const path = require("path");

const HEADER_END = "\r\n\r\n";
const LENGTH_HEADER = /Content-Length:\s*(\d+)/i;

// The command that starts the server: the configured path, else the server install.py published into the
// package, else resonite-code on PATH. A .dll runs through dotnet.
function serverCommand(configuredPath, packageFolder) {
  const bundled = path.join(packageFolder, "server", "resonite-code.dll");
  const chosen = configuredPath || (fs.existsSync(bundled) ? bundled : "resonite-code");
  return chosen.toLowerCase().endsWith(".dll")
    ? { command: "dotnet", args: [chosen, "lsp"] }
    : { command: chosen, args: ["lsp"] };
}

class LspConnection {
  constructor(command, args, onNotification, onLog) {
    this.pending = new Map();
    this.nextId = 0;
    this.buffer = Buffer.alloc(0);
    this.onNotification = onNotification || (() => {});
    this.process = childProcess.spawn(command, args, { stdio: ["pipe", "pipe", "pipe"] });
    this.exited = new Promise((resolve) => this.process.on("exit", (code) => resolve(code)));
    this.process.stdout.on("data", (chunk) => this.receive(chunk));
    this.process.stderr.on("data", (chunk) => (onLog || (() => {}))(chunk.toString("utf8")));
    this.process.on("error", (error) => this.failAll(error));
    this.process.on("exit", (code) => this.failAll(new Error(`resonite-code lsp exited with ${code}`)));
  }

  request(method, params) {
    const id = ++this.nextId;
    this.send({ jsonrpc: "2.0", id, method, params });
    return new Promise((resolve, reject) => this.pending.set(id, { resolve, reject, method }));
  }

  notify(method, params) {
    this.send({ jsonrpc: "2.0", method, params });
  }

  async stop() {
    try {
      await this.request("shutdown", null);
      this.notify("exit", null);
    } catch (error) {
      this.process.kill();
    }
    return this.exited;
  }

  send(message) {
    const body = Buffer.from(JSON.stringify(message), "utf8");
    this.process.stdin.write(`Content-Length: ${body.length}${HEADER_END}`);
    this.process.stdin.write(body);
  }

  receive(chunk) {
    this.buffer = Buffer.concat([this.buffer, chunk]);
    while (true) {
      const headerEnd = this.buffer.indexOf(HEADER_END);
      if (headerEnd < 0) return;
      const match = LENGTH_HEADER.exec(this.buffer.subarray(0, headerEnd).toString("ascii"));
      if (!match) throw new Error("a message without Content-Length");
      const bodyStart = headerEnd + HEADER_END.length;
      const bodyEnd = bodyStart + Number(match[1]);
      if (this.buffer.length < bodyEnd) return;
      const message = JSON.parse(this.buffer.subarray(bodyStart, bodyEnd).toString("utf8"));
      this.buffer = this.buffer.subarray(bodyEnd);
      this.dispatch(message);
    }
  }

  dispatch(message) {
    if (message.id !== undefined && message.method === undefined) {
      const waiting = this.pending.get(message.id);
      if (!waiting) return;
      this.pending.delete(message.id);
      if (message.error) waiting.reject(new Error(`${waiting.method}: ${message.error.message}`));
      else waiting.resolve(message.result);
      return;
    }
    if (message.method !== undefined && message.id === undefined) this.onNotification(message.method, message.params);
  }

  failAll(error) {
    for (const waiting of this.pending.values()) waiting.reject(error);
    this.pending.clear();
  }
}

module.exports = { LspConnection, serverCommand };
