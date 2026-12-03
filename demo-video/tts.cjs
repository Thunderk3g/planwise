/**
 * Speaks the feature tour narration with Sarvam text-to-speech: one WAV per line of
 * narration.json in demo-video/tts/en, and tts/durations.json (caption -> seconds), which
 * feature-tour.cjs reads so that every caption stays up for as long as its line takes.
 *
 *   SARVAM_API_KEY=... node demo-video/tts.cjs [--force id,id]
 *
 * A line that already has a WAV is kept unless it is forced, so delete tts/en/<id>.wav (or
 * force it) after changing its text. SARVAM_SPEAKER and SARVAM_PACE change the voice.
 */
const fs = require("fs");
const os = require("os");
const path = require("path");
const { execFileSync } = require("child_process");

const { lines } = require("./narration.json");
const dir = path.join(__dirname, "tts", "en");
const fi = process.argv.indexOf("--force");
const force = fi > 0 ? process.argv[fi + 1].split(",") : [];
const SPEAKER = process.env.SARVAM_SPEAKER || "shubh";
const PACE = Number(process.env.SARVAM_PACE || 1.0);
// Windows' own curl uses the system certificate store; a company proxy often blocks the
// certificate revocation check, so that check is best effort there.
const CURL = process.platform === "win32" ? ["C:\\Windows\\System32\\curl.exe", "--ssl-revoke-best-effort"] : ["curl"];

function speak(text) {
  const key = process.env.SARVAM_API_KEY;
  if (!key) throw new Error("SARVAM_API_KEY is not set");
  const body = path.join(os.tmpdir(), `planwise_tts_${process.pid}.json`);
  fs.writeFileSync(body, JSON.stringify({ text, target_language_code: "en-IN", speaker: SPEAKER, model: "bulbul:v3", pace: PACE, speech_sample_rate: 24000 }));
  try {
    const res = execFileSync(CURL[0], [...CURL.slice(1), "-sS", "-X", "POST", "https://api.sarvam.ai/text-to-speech",
      "-H", "api-subscription-key: " + key, "-H", "Content-Type: application/json", "--data-binary", "@" + body],
      { maxBuffer: 64 * 1024 * 1024 }).toString();
    const audio = JSON.parse(res).audios?.[0];
    if (!audio) throw new Error(res.slice(0, 300));
    return Buffer.from(audio, "base64");
  } finally {
    fs.unlinkSync(body);
  }
}

/** Length of a PCM WAV file in seconds, from its header. */
function wavSeconds(file) {
  const b = fs.readFileSync(file);
  let byteRate = 0;
  for (let p = 12; p + 8 <= b.length; ) {
    const id = b.toString("ascii", p, p + 4), size = b.readUInt32LE(p + 4);
    if (id === "fmt ") byteRate = b.readUInt32LE(p + 16);
    if (id === "data") return Math.min(size, b.length - p - 8) / byteRate;
    p += 8 + size + (size % 2);
  }
  throw new Error("not a WAV file: " + file);
}

fs.mkdirSync(dir, { recursive: true });
const durations = {};
for (const line of lines) {
  const out = path.join(dir, line.id + ".wav");
  if (!fs.existsSync(out) || force.includes(line.id)) {
    fs.writeFileSync(out, speak(line.en_tts || line.en));
    console.log("spoke", line.id);
  }
  durations[line.at] = Number(wavSeconds(out).toFixed(3));
}
fs.writeFileSync(path.join(__dirname, "tts", "durations.json"), JSON.stringify(durations, null, 1) + "\n");
const total = Object.values(durations).reduce((a, b) => a + b, 0);
console.log(`${lines.length} lines, ${total.toFixed(1)} s of narration`);
