#!/usr/bin/env node
'use strict';
/**
 * Translate a WAV recording to text through the local Voice Bridge service.
 *
 *   node cli/dictate.cjs recording.wav
 *   node cli/dictate.cjs recording.wav --json
 *   type recording.wav | node cli/dictate.cjs -
 *   node cli/dictate.cjs recording.wav --language zh --url http://127.0.0.1:17391
 */

const fs = require('node:fs');
const path = require('node:path');

function usage() {
  process.stderr.write([
    'Usage: dictate <file.wav|-> [--json] [--language auto|zh|en|ja|ko|yue] [--url http://127.0.0.1:17391]',
    'Reads a 16-bit PCM WAV recording (any sample rate / channel count) and prints the transcript.',
    '',
  ].join('\n'));
  process.exit(2);
}

function loadConfig() {
  try {
    return JSON.parse(fs.readFileSync(path.resolve(__dirname, '..', 'config.json'), 'utf8'));
  } catch {
    return {};
  }
}

async function main() {
  const args = process.argv.slice(2);
  if (args.length === 0 || args.includes('--help') || args.includes('-h')) usage();

  const config = loadConfig();
  const baseUrl = (args.includes('--url') ? args[args.indexOf('--url') + 1] : `http://127.0.0.1:${(config.server && config.server.port) || 17391}`);
  const asJson = args.includes('--json');
  const language = args.includes('--language') ? args[args.indexOf('--language') + 1] : undefined;
  const file = args.find((arg, index) => !arg.startsWith('--') && args[index - 1] !== '--url' && args[index - 1] !== '--language');
  if (!file) usage();

  const audio = fs.readFileSync(file === '-' ? 0 : file);
  if (audio.length === 0) throw new Error('Recording is empty');

  const query = new URLSearchParams();
  if (language) query.set('language', language);
  const response = await fetch(`${baseUrl}/transcribe?${query}`, {
    method: 'POST',
    headers: { 'content-type': 'audio/wav' },
    body: audio,
  });
  const text = await response.text();
  if (!response.ok) throw new Error(`Speech service error ${response.status}: ${text}`);
  if (asJson) { process.stdout.write(text + '\n'); return; }
  const parsed = JSON.parse(text);
  process.stdout.write(parsed.text + '\n');
}

main().catch((error) => {
  process.stderr.write(String(error && error.message || error) + '\n');
  process.exitCode = 1;
});
