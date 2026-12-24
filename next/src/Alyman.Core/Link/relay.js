// Carries one JSON line at a time between Claude (stdin/stdout) and the ALYMAN that runs on this PC (a named pipe).
// It decides nothing and keeps nothing. While ALYMAN is closed it answers from offline.json. Written by ALYMAN.
'use strict';
const fs = require('fs');
const net = require('net');
const path = require('path');

const PIPE = process.env.ALYMAN_PIPE || '\\\\.\\pipe\\alyman-mcp';
const RETRY_MS = 3000; // ALYMAN may be restarting itself after an update
const offline = JSON.parse(fs.readFileSync(path.join(__dirname, 'offline.json'), 'utf8'));
const open = new Map(); // request id -> { stop }
let ending = false;

function out(line) { process.stdout.write(line + '\n'); }
function result(id, raw) { out('{"jsonrpc":"2.0","id":' + JSON.stringify(id) + ',"result":' + raw + '}'); }
function dress(m, raw) { // the newest revision names itself on every request and wants a few fields more
  const modern = m.params && m.params._meta && m.params._meta['io.modelcontextprotocol/protocolVersion'];
  return modern ? offline.modern + raw.slice(1) : raw;
}

function alone(m, why) {
  if (m.method === 'initialize') {
    const asked = m.params && m.params.protocolVersion;
    result(m.id, offline.initialize.replace('%V%', offline.versions.includes(asked) ? asked : offline.versions[0]));
  } else if (m.method === 'tools/list') result(m.id, dress(m, offline.tools));
  else if (m.method === 'tools/call') result(m.id, dress(m, offline[why]));
  else if (m.method === 'ping') result(m.id, '{}');
  else out('{"jsonrpc":"2.0","id":' + JSON.stringify(m.id) + ',"error":{"code":-32601,"message":"Method not found"}}');
}

function ask(line, m) {
  const key = JSON.stringify(m.id);
  const until = Date.now() + (m.method === 'tools/call' ? RETRY_MS : 0);
  let done = false, socket = null, timer = null;
  const finish = (answer) => {
    if (done) return;
    done = true;
    clearTimeout(timer);
    open.delete(key);
    if (socket) socket.destroy();
    if (answer) answer();
    if (ending && open.size === 0) process.exit(0);
  };
  open.set(key, { stop: () => finish(null) });
  const connect = () => {
    let connected = false;
    const parts = [];
    socket = net.connect(PIPE);
    socket.on('connect', () => { connected = true; socket.write(line + '\n'); });
    socket.on('data', (d) => {
      parts.push(d);
      if (d.includes(10)) finish(() => out(Buffer.concat(parts).toString('utf8').split('\n')[0].trimEnd()));
    });
    socket.on('error', () => { /* 'close' follows */ });
    socket.on('close', () => {
      if (done) return;
      if (!connected && Date.now() < until) { timer = setTimeout(connect, 300); return; }
      finish(() => alone(m, connected ? 'cut' : 'closed'));
    });
  };
  connect();
}

function take(line) {
  let m;
  try { m = JSON.parse(line); } catch { return; }
  if (!m || typeof m !== 'object' || typeof m.method !== 'string') return;
  if (m.method === 'notifications/cancelled') {
    const r = open.get(JSON.stringify(m.params && m.params.requestId));
    if (r) r.stop();
    return;
  }
  if (m.id === undefined || m.id === null) return; // other notifications ask for nothing
  ask(JSON.stringify(m), m);
}

let rest = '';
process.stdin.setEncoding('utf8');
process.stdin.on('data', (d) => {
  rest += d;
  for (let i; (i = rest.indexOf('\n')) >= 0; rest = rest.slice(i + 1)) { const l = rest.slice(0, i).trim(); if (l) take(l); }
});
process.stdin.on('end', () => {
  if (rest.trim()) take(rest.trim());
  ending = true;
  if (open.size === 0) process.exit(0);
  setTimeout(() => process.exit(0), 2000);
});
process.stdout.on('error', () => process.exit(0));
