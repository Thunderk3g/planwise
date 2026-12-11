/**
 * Lays the English narration over the recorded feature tour.
 *
 *   node demo-video/narrate.cjs
 *
 * Reads planwise-feature-tour.mp4, planwise-feature-tour.marks.json (when each caption
 * appeared, written by feature-tour.cjs), narration.json and tts/en/<id>.wav (tts.cjs).
 * Writes planwise-feature-tour-English.mp4 with the voice and a subtitle track, and the
 * same subtitles as planwise-feature-tour-English.srt. Needs ffmpeg and ffprobe.
 */
const fs = require("fs");
const path = require("path");
const { execFileSync } = require("child_process");

const here = (name) => path.join(__dirname, name);
const LEAD = 0.35; // seconds between a caption appearing and its line starting; as in feature-tour.cjs
const video = here("planwise-feature-tour.mp4");
const base = here("planwise-feature-tour-English");
const marks = JSON.parse(fs.readFileSync(here("planwise-feature-tour.marks.json"), "utf8"));
const durations = JSON.parse(fs.readFileSync(here("tts/durations.json"), "utf8"));
const { lines } = require("./narration.json");

const ff = (args) => execFileSync("ffmpeg", ["-y", "-v", "error", ...args], { stdio: ["ignore", "inherit", "inherit"] });
const length = Number(execFileSync("ffprobe", ["-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", video]).toString().trim());

const spoken = [];
for (const line of lines) {
  const mark = marks.find((m) => m.at === line.at);
  const wav = here(`tts/en/${line.id}.wav`);
  if (!mark || !fs.existsSync(wav)) {
    console.warn(`skipped "${line.at}": ${mark ? "no audio" : "its caption is not in the recording"}`);
    continue;
  }
  const start = mark.t + LEAD;
  spoken.push({ wav, start, end: start + durations[line.at], text: line.en });
}
if (!spoken.length) throw new Error("no narration lines match the recording");

const stamp = (t) => {
  const ms = Math.round(t * 1000);
  const pad = (n, width = 2) => String(n).padStart(width, "0");
  return `${pad(Math.floor(ms / 3600000))}:${pad(Math.floor(ms / 60000) % 60)}:${pad(Math.floor(ms / 1000) % 60)},${pad(ms % 1000, 3)}`;
};
fs.writeFileSync(base + ".srt", spoken.map((l, i) => `${i + 1}\n${stamp(l.start)} --> ${stamp(l.end)}\n${l.text}\n`).join("\n"));

// One audio track: every line delayed to its start time, then mixed and cut to the video's length.
const graph =
  spoken.map((l, i) => `[${i}:a]aresample=48000,adelay=${Math.round(l.start * 1000)}:all=1[a${i}]`).join(";") +
  ";" + spoken.map((_, i) => `[a${i}]`).join("") +
  `amix=inputs=${spoken.length}:normalize=0:dropout_transition=0,apad=whole_dur=${length.toFixed(3)},atrim=duration=${length.toFixed(3)}[a]`;
const graphFile = here("tts/narration.filter");
fs.writeFileSync(graphFile, graph);
const track = here("tts/narration.wav");
ff([...spoken.flatMap((l) => ["-i", l.wav]), "-filter_complex_script", graphFile, "-map", "[a]", "-ar", "48000", "-ac", "2", track]);
ff(["-i", video, "-i", track, "-i", base + ".srt", "-map", "0:v", "-map", "1:a", "-map", "2:s", "-c:v", "copy", "-c:a", "aac", "-b:a", "160k",
  "-c:s", "mov_text", "-metadata:s:a:0", "language=eng", "-metadata:s:s:0", "language=eng", "-movflags", "+faststart", base + ".mp4"]);
console.log(`${base}.mp4  ${length.toFixed(1)} s, ${spoken.length} lines`);
