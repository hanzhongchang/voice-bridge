'use strict';
/**
 * Voice Bridge — a small local HTTP service that turns WAV speech into text
 * with the same local SenseVoice model the DeepSeek Harness voice-input plugin uses.
 *
 * Endpoints
 *   GET  /health                       service + model readiness
 *   POST /transcribe                   raw WAV body (audio/wav) or JSON {audioBase64, language}
 *   POST /v1/audio/transcriptions      OpenAI-compatible multipart upload (file=@x.wav)
 *
 * Everything binds to 127.0.0.1 only.
 */

const http = require('node:http');
const fs = require('node:fs');
const path = require('node:path');
const { Transcriber, normalizeLanguage } = require('./inference.cjs');

const ROOT = path.resolve(__dirname, '..');
const VERSION = '1.0.0';

const LOG_DIR = path.join(ROOT, 'logs');
const TRANSCRIPT_LOG = path.join(LOG_DIR, 'transcripts.jsonl');
const TRANSCRIPT_LOG_LIMIT = 4 * 1024 * 1024;

/** Model paths may be absolute or relative to the project root. */
function resolvePath(value, fallback) {
  const target = value || fallback;
  return path.isAbsolute(target) ? target : path.resolve(ROOT, target);
}

function loadConfig() {
  const file = path.join(ROOT, 'config.json');
  let raw = {};
  try { raw = JSON.parse(fs.readFileSync(file, 'utf8')); } catch (error) {
    if (error.code !== 'ENOENT') throw new Error(`Cannot read ${file}: ${error.message}`);
  }
  const server = raw.server || {};
  const models = path.join(ROOT, 'models');
  return {
    port: Number(server.port || 17391),
    host: '127.0.0.1',
    maxBodyBytes: Number(server.maxBodyBytes || 16 * 1024 * 1024),
    model: resolvePath(server.model, path.join(models, 'sensevoice-onnx', 'model.int8.onnx')),
    tokens: resolvePath(server.tokens, path.join(models, 'sensevoice-onnx', 'tokens.txt')),
    vad: resolvePath(server.vad, path.join(models, 'silero', 'silero_vad.onnx')),
    threads: Number(server.threads || 2),
    language: normalizeLanguage(server.language || 'auto'),
    warm: server.warm !== false,
    configFile: file,
  };
}

const config = loadConfig();
const transcriber = new Transcriber({
  model: config.model, tokens: config.tokens, vad: config.vad, threads: config.threads,
});

let warmError = null;
let warming = null;
function warmUp() {
  if (!warming) {
    warming = Promise.resolve().then(() => { transcriber.warm(); }).catch((error) => {
      warmError = error;
      log('model load failed: ' + error.message);
    });
  }
  return warming;
}

function log(message) {
  const line = `[${new Date().toISOString()}] ${message}\n`;
  process.stdout.write(line);
  try { fs.appendFileSync(path.join(LOG_DIR, 'server.log'), line); } catch { /* logs are optional */ }
}

/** Append one recognition record (or failure) to logs/transcripts.jsonl, rotating at 4 MB. */
function appendTranscript(entry) {
  try {
    fs.mkdirSync(LOG_DIR, { recursive: true });
    const info = fs.statSync(TRANSCRIPT_LOG, { throwIfNoEntry: false });
    if (info && info.size > TRANSCRIPT_LOG_LIMIT) fs.renameSync(TRANSCRIPT_LOG, TRANSCRIPT_LOG + '.1');
    fs.appendFileSync(TRANSCRIPT_LOG, JSON.stringify(entry) + '\n');
  } catch { /* recognition log is best effort */ }
}

/** Identify the caller so the transcript log separates hotkey, CLI and API use. */
function requestSource(req) {
  return String(req.headers['x-voice-bridge-source'] || 'api').trim().slice(0, 32) || 'api';
}

function json(res, status, data, headers = {}) {
  const body = Buffer.from(JSON.stringify(data));
  res.writeHead(status, {
    'content-type': 'application/json; charset=utf-8',
    'content-length': body.length,
    'access-control-allow-origin': '*',
    'access-control-allow-headers': '*',
    'access-control-allow-methods': 'GET, POST, OPTIONS',
    ...headers,
  });
  res.end(body);
}

function text(res, status, body) {
  const bytes = Buffer.from(body, 'utf8');
  res.writeHead(status, {
    'content-type': 'text/plain; charset=utf-8',
    'content-length': bytes.length,
    'access-control-allow-origin': '*',
  });
  res.end(bytes);
}

function readBody(req, limit) {
  return new Promise((resolve, reject) => {
    const chunks = [];
    let length = 0;
    req.on('data', (chunk) => {
      length += chunk.length;
      if (length > limit) {
        reject(Object.assign(new Error('Request body exceeds the limit'), { statusCode: 413 }));
        req.destroy();
        return;
      }
      chunks.push(chunk);
    });
    req.on('end', () => resolve(Buffer.concat(chunks)));
    req.on('error', reject);
  });
}

/** Extract one file part from a multipart/form-data body without dependencies. */
function multipartFile(body, contentType) {
  const match = /boundary=(?:"([^"]+)"|([^;]+))/i.exec(contentType || '');
  if (!match) throw Object.assign(new Error('Missing multipart boundary'), { statusCode: 400 });
  const boundary = (match[1] || match[2]).trim();
  const delimiter = Buffer.from('--' + boundary);
  let at = body.indexOf(delimiter);
  while (at !== -1) {
    let start = at + delimiter.length;
    if (body[start] === 0x2d && body[start + 1] === 0x2d) break; // closing delimiter
    if (body[start] === 0x0d && body[start + 1] === 0x0a) start += 2;
    const headerEnd = body.indexOf('\r\n\r\n', start);
    if (headerEnd === -1) break;
    const headers = body.toString('utf8', start, headerEnd);
    const contentStart = headerEnd + 4;
    const next = body.indexOf(delimiter, contentStart);
    if (next === -1) break;
    let contentEnd = next;
    if (body[contentEnd - 2] === 0x0d && body[contentEnd - 1] === 0x0a) contentEnd -= 2;
    if (/name="file"/i.test(headers) || /filename=/i.test(headers)) {
      return { data: body.subarray(contentStart, contentEnd), headers };
    }
    at = next;
  }
  throw Object.assign(new Error('Multipart body contains no file part'), { statusCode: 400 });
}

async function handleTranscribe(req, res, url, audioOverride) {
  let audio = audioOverride;
  let language = url.searchParams.get('language');
  let format = url.searchParams.get('format') || (req.headers.accept === 'text/plain' ? 'text' : 'json');

  if (!audio) {
    const contentType = String(req.headers['content-type'] || '');
    const body = await readBody(req, config.maxBodyBytes);
    if (contentType.includes('application/json')) {
      let parsed;
      try { parsed = JSON.parse(body.toString('utf8')); } catch { throw Object.assign(new Error('Invalid JSON body'), { statusCode: 400 }); }
      const encoded = parsed.audioBase64 || parsed.audio;
      if (typeof encoded !== 'string' || !encoded) throw Object.assign(new Error('JSON body requires audioBase64'), { statusCode: 400 });
      audio = Buffer.from(encoded, 'base64');
      if (parsed.language) language = parsed.language;
      if (parsed.format) format = parsed.format;
    } else if (contentType.includes('multipart/form-data')) {
      const part = multipartFile(body, contentType);
      audio = part.data;
      const langMatch = /name="language"\r\n\r\n([^\r]*)/i.exec(body.toString('latin1'));
      if (langMatch && !language) language = langMatch[1].trim();
    } else {
      audio = body;
    }
  }
  if (!audio || audio.length === 0) throw Object.assign(new Error('No audio received'), { statusCode: 400 });

  const effectiveLanguage = normalizeLanguage(language === null || language === undefined ? config.language : language);
  const result = await transcriber.transcribe(audio, effectiveLanguage);
  appendTranscript({
    ts: new Date().toISOString(), source: requestSource(req), language: effectiveLanguage,
    text: result.text, audioSeconds: result.audioSeconds, inferenceSeconds: result.inferenceSeconds,
    sourceRate: result.sourceRate, channels: result.channels, bytes: audio.length,
  });
  if (format === 'text' || format === 'plain') return text(res, 200, result.text);
  if (format === 'verbose_json') return json(res, 200, { task: 'transcribe', language: effectiveLanguage, duration: result.audioSeconds, ...result });
  return json(res, 200, { text: result.text, ...result });
}

const server = http.createServer((req, res) => {
  const started = Date.now();
  const url = new URL(req.url, 'http://127.0.0.1');
  res.on('finish', () => {
    if (url.pathname !== '/health') log(`${req.method} ${url.pathname} -> ${res.statusCode} ${Date.now() - started}ms`);
  });

  Promise.resolve().then(async () => {
    if (req.method === 'OPTIONS') {
      res.writeHead(204, {
        'access-control-allow-origin': '*',
        'access-control-allow-headers': '*',
        'access-control-allow-methods': 'GET, POST, OPTIONS',
      });
      return res.end();
    }
    if (req.method === 'GET' && (url.pathname === '/' || url.pathname === '/health')) {
      const ready = transcriber.loaded;
      return json(res, 200, {
        ok: true, service: 'voice-bridge', version: VERSION, ready,
        model: path.basename(config.model), loadMs: transcriber.loadMs || null,
        error: warmError ? warmError.message : null,
        endpoints: {
          health: 'GET /health',
          transcribe: 'POST /transcribe (audio/wav body, ?language=auto|zh|en|ja|ko|yue&format=json|text)',
          openai: 'POST /v1/audio/transcriptions (multipart form-data: file, model, language)',
        },
      });
    }
    if (req.method === 'POST' && url.pathname === '/transcribe') {
      return await handleTranscribe(req, res, url);
    }
    if (req.method === 'POST' && url.pathname === '/v1/audio/transcriptions') {
      return await handleTranscribe(req, res, url);
    }
    return json(res, 404, { error: 'not_found' });
  }).catch((error) => {
    const status = error.statusCode || 400;
    log(`ERROR ${req.method} ${url.pathname}: ${error.message}`);
    appendTranscript({ ts: new Date().toISOString(), source: requestSource(req), error: error.message, status });
    if (!res.headersSent) json(res, status, { error: error.message });
    else res.end();
  });
});

server.requestTimeout = 120000;
server.headersTimeout = 30000;

server.listen(config.port, config.host, () => {
  log(`voice-bridge ${VERSION} listening on http://${config.host}:${config.port} (model ${config.model})`);
  try {
    fs.writeFileSync(path.join(ROOT, 'server.pid'), String(process.pid));
  } catch { /* pid file is best effort */ }
  if (config.warm) warmUp();
});

function shutdown() {
  log('shutting down');
  try { fs.rmSync(path.join(ROOT, 'server.pid'), { force: true }); } catch { /* ignore */ }
  server.close(() => process.exit(0));
  setTimeout(() => process.exit(0), 1500).unref();
}
process.on('SIGINT', shutdown);
process.on('SIGTERM', shutdown);
process.on('uncaughtException', (error) => log('uncaught: ' + (error && error.stack || error)));
process.on('unhandledRejection', (error) => log('unhandled: ' + (error && error.stack || error)));
