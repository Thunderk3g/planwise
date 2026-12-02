"""Fractional-index keys for card order (architecture.md 8, B1, D3).

A port of the reference "fractional-indexing" algorithm (David Greenspan's
"Implementing Fractional Indexing", as published in rocicorp/fractional-indexing),
with base-62 digits. Keys sort with plain byte comparison, which is what Postgres does
for `rank text COLLATE "C"` and what Python does for `str`.
"""

from __future__ import annotations

BASE_62_DIGITS = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz"
_SMALLEST_INTEGER = "A" + BASE_62_DIGITS[0] * 26


def _midpoint(a: str, b: str | None, digits: str) -> str:
    zero = digits[0]
    if b is not None and a >= b:
        raise ValueError(f"{a} >= {b}")
    if a[-1:] == zero or (b is not None and b[-1:] == zero):
        raise ValueError("trailing zero")
    if b:
        n = 0
        while n < len(b) and (a[n] if n < len(a) else zero) == b[n]:
            n += 1
        if n > 0:
            return b[:n] + _midpoint(a[n:], b[n:], digits)
    digit_a = digits.index(a[0]) if a else 0
    digit_b = digits.index(b[0]) if b is not None else len(digits)
    if digit_b - digit_a > 1:
        return digits[(digit_a + digit_b + 1) // 2]  # JavaScript's Math.round(0.5 * (a + b))
    if b is not None and len(b) > 1:
        return b[:1]
    return digits[digit_a] + _midpoint(a[1:], None, digits)


def _integer_length(head: str) -> int:
    if "a" <= head <= "z":
        return ord(head) - ord("a") + 2
    if "A" <= head <= "Z":
        return ord("Z") - ord(head) + 2
    raise ValueError(f"invalid order key head: {head}")


def _integer_part(key: str) -> str:
    length = _integer_length(key[0])
    if length > len(key):
        raise ValueError(f"invalid order key: {key}")
    return key[:length]


def validate_key(key: str, digits: str = BASE_62_DIGITS) -> None:
    if key == _SMALLEST_INTEGER:
        raise ValueError(f"invalid order key: {key}")
    integer = _integer_part(key)
    fraction = key[len(integer) :]
    if fraction[-1:] == digits[0]:
        raise ValueError(f"invalid order key: {key}")
    if any(ch not in digits for ch in key[1:]):
        raise ValueError(f"invalid order key: {key}")


def _increment_integer(x: str, digits: str) -> str | None:
    head, digs = x[0], list(x[1:])
    carry = True
    for i in range(len(digs) - 1, -1, -1):
        if not carry:
            break
        d = digits.index(digs[i]) + 1
        if d == len(digits):
            digs[i] = digits[0]
        else:
            digs[i] = digits[d]
            carry = False
    if carry:
        if head == "Z":
            return "a" + digits[0]
        if head == "z":
            return None
        new_head = chr(ord(head) + 1)
        if new_head > "a":
            digs.append(digits[0])
        else:
            digs.pop()
        return new_head + "".join(digs)
    return head + "".join(digs)


def _decrement_integer(x: str, digits: str) -> str | None:
    head, digs = x[0], list(x[1:])
    borrow = True
    for i in range(len(digs) - 1, -1, -1):
        if not borrow:
            break
        d = digits.index(digs[i]) - 1
        if d == -1:
            digs[i] = digits[-1]
        else:
            digs[i] = digits[d]
            borrow = False
    if borrow:
        if head == "a":
            return "Z" + digits[-1]
        if head == "A":
            return None
        new_head = chr(ord(head) - 1)
        if new_head < "Z":
            digs.append(digits[-1])
        else:
            digs.pop()
        return new_head + "".join(digs)
    return head + "".join(digs)


def key_between(a: str | None, b: str | None, digits: str = BASE_62_DIGITS) -> str:
    """A key strictly between a and b (either may be None for "start"/"end")."""
    if a is not None:
        validate_key(a, digits)
    if b is not None:
        validate_key(b, digits)
    if a is not None and b is not None and a >= b:
        raise ValueError(f"{a} >= {b}")
    if a is None:
        if b is None:
            return "a" + digits[0]
        ib = _integer_part(b)
        fb = b[len(ib) :]
        if ib == _SMALLEST_INTEGER:
            return ib + _midpoint("", fb, digits)
        if ib < b:
            return ib
        result = _decrement_integer(ib, digits)
        if result is None:
            raise ValueError("cannot decrement any more")
        return result
    if b is None:
        ia = _integer_part(a)
        fa = a[len(ia) :]
        incremented = _increment_integer(ia, digits)
        return ia + _midpoint(fa, None, digits) if incremented is None else incremented
    ia = _integer_part(a)
    fa = a[len(ia) :]
    ib = _integer_part(b)
    fb = b[len(ib) :]
    if ia == ib:
        return ia + _midpoint(fa, fb, digits)
    incremented = _increment_integer(ia, digits)
    if incremented is None:
        raise ValueError("cannot increment any more")
    if incremented < b:
        return incremented
    return ia + _midpoint(fa, None, digits)


def keys_after(a: str | None, count: int) -> list[str]:
    """`count` increasing keys after `a` (used to rebalance a project's ranks)."""
    keys = []
    current = a
    for _ in range(count):
        current = key_between(current, None)
        keys.append(current)
    return keys
