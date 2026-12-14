'use strict';
/**
 * SenseVoice local inference, ported from DSH's
 * @deepseek-ai/dsh-experimental-speech-to-text-sensevoice provider.
 *
 * The heavy native work happens inside sherpa-onnx-node (CPU/ONNX Runtime).
 * This module only decodes WAV input, runs Silero VAD segmentation and
 * serializes calls into the recognizer (it is not re-entrant).
 */

const fs = require('node:fs');
const path = require('node:path');

const TARGET_RATE = 16000;
const WINDOW = 512;

/** Languages accepted by SenseVoice. */
const LANGUAGES = new Set(['auto', 'zh', 'en', 'ja', 'ko', 'yue']);

function normalizeLanguage(value) {
  const lang = String(value || '').trim().toLowerCase();
  return LANGUAGES.has(lang) ? lang : 'auto';
}

/**
 * Minimal RIFF/WAVE decoder supporting PCM 8/16/24/32-bit, IEEE float32,
 * any channel count, and linear resampling to 16 kHz mono.
 * @param {Buffer} buffer complete WAV file bytes
 * @returns {{ samples: Float32Array, sampleRate: number, sourceRate: number, channels: number }}
 */
function decodeWav(buffer) {
  if (buffer.length < 44) throw new Error('WAV is too short');
  if (buffer.toString('ascii', 0, 4) !== 'RIFF' || buffer.toString('ascii', 8, 12) !== 'WAVE') {
    throw new Error('Not a RIFF/WAVE file');
  }
  let fmt = null;
  let data = null;
  let offset = 12;
  while (offset + 8 <= buffer.length) {
    const id = buffer.toString('ascii', offset, offset + 4);
    const size = buffer.readUInt32LE(offset + 4);
    const start = offset + 8;
    if (start + size > buffer.length) break;
    if (id === 'fmt ') {
      fmt = {
        format: buffer.readUInt16LE(start),
        channels: buffer.readUInt16LE(start + 2),
        sampleRate: buffer.readUInt32LE(start + 4),
        bits: buffer.readUInt16LE(start + 14),
      };
    } else if (id === 'data') {
      data = buffer.subarray(start, start + size);
    }
    offset = start + size + (size & 1);
  }
  if (!fmt || !data) throw new Error('WAV is missing fmt or data chunk');
  if (!fmt.channels || !fmt.sampleRate) throw new Error('WAV has invalid format header');
  if (data.length === 0) throw new Error('WAV contains no audio');

  const frames = Math.floor(data.length / (fmt.channels * (fmt.bits / 8)));
  const mono = new Float32Array(frames);
  const view = new DataView(data.buffer, data.byteOffset, data.byteLength);

  for (let i = 0; i < frames; i++) {
    let sum = 0;
    for (let c = 0; c < fmt.channels; c++) {
      const at = (i * fmt.channels + c) * (fmt.bits / 8);
      let value;
      if (fmt.format === 3 && fmt.bits === 32) value = view.getFloat32(at, true);
      else if (fmt.bits === 16) value = view.getInt16(at, true) / 32768;
      else if (fmt.bits === 8) value = (view.getUint8(at) - 128) / 128;
      else if (fmt.bits === 24) value = ((view.getUint8(at) | (view.getUint8(at + 1) << 8) | (view.getInt8(at + 2) << 16)) << 8) / 2147483648;
      else if (fmt.bits === 32) value = view.getInt32(at, true) / 2147483648;
      else throw new Error('Unsupported WAV bit depth: ' + fmt.bits);
      sum += value;
    }
    mono[i] = sum / fmt.channels;
  }

  const samples = fmt.sampleRate === TARGET_RATE ? mono : resampleLinear(mono, fmt.sampleRate, TARGET_RATE);
  return { samples, sampleRate: TARGET_RATE, sourceRate: fmt.sampleRate, channels: fmt.channels };
}

/** Linear resampling; adequate for 8/22.05/44.1/48 kHz capture input. */
function resampleLinear(input, from, to) {
  if (from === to) return input;
  const length = Math.max(1, Math.round((input.length * to) / from));
  const output = new Float32Array(length);
  const ratio = from / to;
  for (let i = 0; i < length; i++) {
    const at = i * ratio;
    const lo = Math.floor(at);
    const hi = Math.min(lo + 1, input.length - 1);
    const frac = at - lo;
    output[i] = input[lo] * (1 - frac) + input[hi] * frac;
  }
  return output;
}

/** Join VAD segments without inserting spaces between CJK characters. */
function joinTexts(texts) {
  let out = '';
  for (const raw of texts) {
    const text = String(raw || '').trim();
    if (!text) continue;
    if (!out) { out = text; continue; }
    const left = out.charCodeAt(out.length - 1);
    const right = text.charCodeAt(0);
    const cjk = (code) => (code >= 0x3000 && code <= 0x9fff) || (code >= 0xff00 && code <= 0xffef);
    out += cjk(left) && cjk(right) ? text : ' ' + text;
  }
  return out.trim();
}

class Transcriber {
  /**
   * @param {object} options
   * @param {string} options.model int8/fp32 SenseVoice ONNX path
   * @param {string} options.tokens tokens.txt path
   * @param {string} options.vad silero_vad.onnx path
   * @param {number} [options.threads]
   * @param {number} [options.segmentSeconds]
   * @param {number} [options.vadThreshold]
   * @param {number} [options.minSilenceSeconds]
   * @param {number} [options.minSpeechSeconds]
   * @param {number} [options.onsetPaddingSeconds]
   */
  constructor(options) {
    this.options = Object.assign({
      threads: 2,
      segmentSeconds: 30,
      vadThreshold: 0.5,
      minSilenceSeconds: 0.5,
      minSpeechSeconds: 0.25,
      onsetPaddingSeconds: 0.3,
    }, options);
    this.recognizer = null;
    this.vad = null;
    this.queue = Promise.resolve();
  }

  get loaded() { return this.recognizer !== null; }

  /** Load the native models once; safe to call repeatedly. */
  warm() {
    if (this.recognizer) return this;
    const sherpa = require('sherpa-onnx-node');
    const o = this.options;
    for (const file of [o.model, o.tokens, o.vad]) {
      if (!fs.existsSync(file)) throw new Error('Speech model file is missing: ' + file);
    }
    this.config = {
      featConfig: { sampleRate: TARGET_RATE, featureDim: 80 },
      modelConfig: {
        senseVoice: { model: o.model, language: 'auto', useInverseTextNormalization: 1 },
        tokens: o.tokens, numThreads: o.threads, provider: 'cpu', debug: 0,
      },
    };
    const started = performance.now();
    this.recognizer = new sherpa.OfflineRecognizer(this.config);
    this.vad = new sherpa.Vad({
      sileroVad: {
        model: o.vad, threshold: o.vadThreshold, minSilenceDuration: o.minSilenceSeconds,
        minSpeechDuration: o.minSpeechSeconds, maxSpeechDuration: o.segmentSeconds, windowSize: WINDOW,
      },
      sampleRate: TARGET_RATE, numThreads: o.threads, provider: 'cpu', debug: 0,
    }, o.segmentSeconds + o.minSilenceSeconds + 1);
    this.loadMs = Math.round(performance.now() - started);
    return this;
  }

  /**
   * Transcribe one complete WAV recording. Calls are serialized.
   * @param {Buffer} wav
   * @param {string} [language]
   * @returns {Promise<{text: string, audioSeconds: number, inferenceSeconds: number, sourceRate: number, channels: number}>}
   */
  transcribe(wav, language) {
    const run = () => this.run(wav, normalizeLanguage(language));
    const result = this.queue.then(run, run);
    this.queue = result.then(() => undefined, () => undefined);
    return result;
  }

  run(wav, language) {
    this.warm();
    const decoded = decodeWav(wav);
    const audioSeconds = decoded.samples.length / TARGET_RATE;
    const started = performance.now();
    const o = this.options;

    this.config.modelConfig.senseVoice.language = language;
    this.recognizer.setConfig(this.config);
    this.vad.reset();

    const texts = [];
    let first = true;
    const onsetPadding = Math.round(o.onsetPaddingSeconds * TARGET_RATE);
    const drain = () => {
      while (!this.vad.isEmpty()) {
        const segment = this.vad.front(false);
        let speech = segment.samples;
        if (first) {
          // Silero reports the first segment's start a few frames late; restore the dropped onset.
          first = false;
          const from = Math.max(0, segment.start - onsetPadding);
          if (from < segment.start) {
            const restored = new Float32Array(segment.start - from + speech.length);
            restored.set(decoded.samples.subarray(from, segment.start));
            restored.set(speech, segment.start - from);
            speech = restored;
          }
        }
        const stream = this.recognizer.createStream();
        stream.acceptWaveform({ sampleRate: TARGET_RATE, samples: speech });
        this.recognizer.decode(stream);
        texts.push(this.recognizer.getResult(stream).text);
        this.vad.pop();
      }
    };

    const samples = decoded.samples;
    for (let i = 0; i < samples.length; i += WINDOW) {
      this.vad.acceptWaveform(samples.subarray(i, i + WINDOW));
      drain();
    }
    this.vad.flush();
    drain();

    return {
      text: joinTexts(texts),
      audioSeconds: Number(audioSeconds.toFixed(3)),
      inferenceSeconds: Number(((performance.now() - started) / 1000).toFixed(3)),
      sourceRate: decoded.sourceRate,
      channels: decoded.channels,
    };
  }
}

module.exports = { Transcriber, decodeWav, normalizeLanguage, LANGUAGES, TARGET_RATE };
