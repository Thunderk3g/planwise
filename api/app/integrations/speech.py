"""Speech-to-text: one function from a short piece of audio to the text heard in it.

Planwise cuts every recording into pieces under 30 seconds, so each provider only has to
handle a short WAV file. To add a provider, add a row to SPEECH_PROVIDERS and a branch in
`transcribe`.
"""

from __future__ import annotations

import json
import time
from dataclasses import dataclass

import httpx2

from app.integrations import http
from app.integrations.http import ProviderError


@dataclass(frozen=True)
class SpeechProvider:
    label: str
    url: str
    default_model: str
    hint: str


SPEECH_PROVIDERS: dict[str, SpeechProvider] = {
    "sarvam": SpeechProvider(
        "Sarvam",
        "https://api.sarvam.ai/speech-to-text",
        "saaras:v4",
        "Handles Nepali, Hindi, English and other Indian languages.",
    ),
    "openai": SpeechProvider(
        "OpenAI",
        "https://api.openai.com/v1/audio/transcriptions",
        "",
        "Enter the transcription model name from your OpenAI account.",
    ),
    "groq": SpeechProvider(
        "Groq",
        "https://api.groq.com/openai/v1/audio/transcriptions",
        "",
        "Enter the transcription model name from your Groq account.",
    ),
}

# What a person picks for a meeting -> the language code sent to the provider.
LANGUAGES = {
    "ne-IN": "Nepali",
    "hi-IN": "Hindi",
    "en-IN": "English",
    "unknown": "Mixed, or not sure",
}

RETRY_STATUS = frozenset({429, 500, 502, 503, 504})
ATTEMPTS = 3


def _send(
    provider: str, model: str, key: str, audio: bytes, language: str, terms: list[str], mode: str
) -> httpx2.Response:
    spec = SPEECH_PROVIDERS[provider]
    files = {"file": ("piece.wav", audio, "audio/wav")}
    if provider == "sarvam":
        data = {"model": model, "language_code": language, "mode": mode}
        if terms and model == "saaras:v4":
            data["keyterms"] = json.dumps(terms[:50], ensure_ascii=False)
        headers = {"api-subscription-key": key}
    else:
        data = {"model": model, "response_format": "json"}
        if language != "unknown":
            data["language"] = language.split("-")[0]
        headers = {"Authorization": f"Bearer {key}"}
    with http.client(120.0) as client:
        return client.post(spec.url, headers=headers, data=data, files=files)


def transcribe(
    provider: str,
    model: str,
    key: str,
    audio: bytes,
    *,
    language: str = "unknown",
    terms: list[str] | None = None,
    mode: str = "transcribe",
    pause: float = 2.0,
) -> str:
    """The text heard in one piece of audio. Raises ProviderError."""
    if provider not in SPEECH_PROVIDERS:
        raise ProviderError("bad_request", "Unknown speech-to-text service.")
    last: ProviderError | None = None
    for attempt in range(ATTEMPTS):
        try:
            response = _send(provider, model, key, audio, language, terms or [], mode)
        except httpx2.HTTPError as exc:
            last = http.connection_error(exc)
            if not last.retryable:
                raise last from exc
        else:
            if response.status_code == 200:
                body = response.json()
                return str(body.get("transcript") or body.get("text") or "").strip()
            last = http.error_for_status(response.status_code, http.vendor_detail(response), key)
            if response.status_code not in RETRY_STATUS:
                raise last
        if attempt < ATTEMPTS - 1:
            time.sleep(pause * (attempt + 1))
    assert last is not None
    raise last
