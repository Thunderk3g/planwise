"""AI text: one function from a system prompt and a user message to text (or JSON).

Two wire formats cover the five services: Claude through Anthropic's own SDK, and the chat
format that OpenAI, Gemini, Grok and Sarvam all accept. No tools are ever offered to the
model: text goes in, text comes out, and Planwise decides what to do with it.
"""

from __future__ import annotations

import json
import re
import time
from dataclasses import dataclass
from typing import Any

import anthropic
import httpx2

from app.integrations import http
from app.integrations.http import MESSAGES, ProviderError

MAX_OUTPUT_TOKENS = 16000
CLAUDE_RETRIES = 2


@dataclass(frozen=True)
class AiProvider:
    label: str
    host: str
    default_model: str
    token_field: str = "max_tokens"  # noqa: S105 - a request field name, not a secret
    # Whether to ask for the service's "JSON mode". Sarvam's model answers without thinking
    # in that mode and leaves parts out (measured on 2026-12-04), so there the schema goes
    # in the prompt only and the answer is checked like any other.
    json_mode: bool = True


AI_PROVIDERS: dict[str, AiProvider] = {
    "anthropic": AiProvider("Claude (Anthropic)", "https://api.anthropic.com", "claude-opus-5-5"),
    "openai": AiProvider("OpenAI", "https://api.openai.com/v1", "", "max_completion_tokens"),
    "gemini": AiProvider(
        "Gemini (Google)", "https://generativelanguage.googleapis.com/v1beta/openai", ""
    ),
    "xai": AiProvider("Grok (xAI)", "https://api.x.ai/v1", ""),
    "sarvam": AiProvider("Sarvam", "https://api.sarvam.ai/v1", "sarvam-105b", json_mode=False),
}


@dataclass(frozen=True)
class Reply:
    text: str
    input_tokens: int = 0
    output_tokens: int = 0


def _claude(model: str, key: str, system: str, user: str, schema: dict[str, Any] | None) -> Reply:
    # Planwise's own client: no redirects, and the extra certificate authorities in deploy/ca.
    client = anthropic.Anthropic(
        api_key=key, timeout=300.0, max_retries=CLAUDE_RETRIES, http_client=http.client(300.0)
    )
    request: dict[str, Any] = {
        "model": model,
        "max_tokens": MAX_OUTPUT_TOKENS,
        "system": system,
        "messages": [{"role": "user", "content": user}],
    }
    if schema is not None:
        request["output_config"] = {"format": {"type": "json_schema", "schema": schema}}
    try:
        response = client.messages.create(**request)
    except (anthropic.AuthenticationError, anthropic.PermissionDeniedError) as exc:
        raise ProviderError("key_rejected", MESSAGES["key_rejected"]) from exc
    except anthropic.NotFoundError as exc:
        raise ProviderError("bad_model", MESSAGES["bad_model"]) from exc
    except anthropic.RateLimitError as exc:
        raise ProviderError("rate_limited", MESSAGES["rate_limited"]) from exc
    except anthropic.APIStatusError as exc:
        raise http.error_for_status(exc.status_code, exc.message, key) from exc
    except anthropic.APIConnectionError as exc:
        raise http.connection_error(exc) from exc
    finally:
        client.close()
    if response.stop_reason == "refusal":
        raise ProviderError("refused", MESSAGES["refused"])
    if response.stop_reason == "max_tokens":
        raise ProviderError("too_long", MESSAGES["too_long"])
    text = "".join(block.text for block in response.content if block.type == "text")
    return Reply(text, response.usage.input_tokens, response.usage.output_tokens)


def _chat(
    provider: str, model: str, key: str, system: str, user: str, want_json: bool, pause: float
) -> Reply:
    spec = AI_PROVIDERS[provider]
    body: dict[str, Any] = {
        "model": model,
        "messages": [{"role": "system", "content": system}, {"role": "user", "content": user}],
        spec.token_field: MAX_OUTPUT_TOKENS,
    }
    if want_json and spec.json_mode:
        body["response_format"] = {"type": "json_object"}
    last: ProviderError | None = None
    for attempt in range(3):
        try:
            with http.client(300.0) as client:
                response = client.post(
                    f"{spec.host}/chat/completions",
                    headers={"Authorization": f"Bearer {key}"},
                    json=body,
                )
        except httpx2.HTTPError as exc:
            last = http.connection_error(exc)
            if not last.retryable:
                raise last from exc
        else:
            if response.status_code == 200:
                return _chat_reply(response.json())
            last = http.error_for_status(response.status_code, http.vendor_detail(response), key)
            if not last.retryable:
                raise last
        if attempt < 2:
            time.sleep(pause * (attempt + 1))
    assert last is not None
    raise last


def _chat_reply(body: dict[str, Any]) -> Reply:
    try:
        choice = body["choices"][0]
        text = choice["message"]["content"] or ""
    except (KeyError, IndexError, TypeError) as exc:
        raise ProviderError("bad_output", MESSAGES["bad_output"]) from exc
    if choice.get("finish_reason") == "length":
        raise ProviderError("too_long", MESSAGES["too_long"])
    if not isinstance(text, str):  # some services return a list of parts
        text = "".join(str(part.get("text", "")) for part in text if isinstance(part, dict))
    usage = body.get("usage") or {}
    return Reply(
        text, int(usage.get("prompt_tokens") or 0), int(usage.get("completion_tokens") or 0)
    )


def complete(
    provider: str,
    model: str,
    key: str,
    system: str,
    user: str,
    *,
    schema: dict[str, Any] | None = None,
    pause: float = 3.0,
) -> Reply:
    """Plain text when `schema` is None; otherwise text that should be JSON for that schema
    (always check it with `parse_json`: only Claude enforces the schema itself)."""
    if provider not in AI_PROVIDERS:
        raise ProviderError("bad_request", "Unknown AI service.")
    if provider == "anthropic":
        return _claude(model, key, system, user, schema)
    if schema is not None:
        system = (
            f"{system}\n\nAnswer with one JSON object and nothing else. It must match this "
            f"JSON Schema:\n{json.dumps(schema, ensure_ascii=False)}"
        )
    return _chat(provider, model, key, system, user, schema is not None, pause)


_FENCE_RE = re.compile(r"^```[a-zA-Z]*\s*|\s*```$")


def parse_json(text: str) -> dict[str, Any]:
    """The JSON object in a model's answer, tolerating code fences and stray text around it."""
    cleaned = _FENCE_RE.sub("", text.strip())
    try:
        value = json.loads(cleaned)
    except ValueError:
        start, end = cleaned.find("{"), cleaned.rfind("}")
        if start < 0 or end <= start:
            raise ProviderError("bad_output", MESSAGES["bad_output"]) from None
        try:
            value = json.loads(cleaned[start : end + 1])
        except ValueError:
            raise ProviderError("bad_output", MESSAGES["bad_output"]) from None
    if not isinstance(value, dict):
        raise ProviderError("bad_output", MESSAGES["bad_output"])
    return value
