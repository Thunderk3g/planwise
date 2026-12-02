"""Rank keys (architecture.md 8): Python order equals Postgres ORDER BY rank COLLATE "C"."""

from __future__ import annotations

import random

import pytest
from sqlalchemy import text
from sqlalchemy.orm import Session

from app.core.rank import key_between, keys_after, validate_key


def test_reference_examples() -> None:
    assert key_between(None, None) == "a0"
    assert key_between("a0", None) == "a1"
    assert key_between(None, "a0") == "Zz"
    assert key_between("a0", "a1") == "a0V"
    assert key_between("a1", "a2") == "a1V"
    assert key_between("a0V", "a1") == "a0l"
    assert key_between("Zz", "a0") == "ZzV"
    assert key_between("a0", "a0V") == "a0G"
    assert key_between("b125", "b129") == "b127"
    assert key_between("az", None) == "b00"
    with pytest.raises(ValueError):
        key_between("a1", "a0")
    with pytest.raises(ValueError):
        validate_key("a00")


def test_random_insertions_keep_a_total_order() -> None:
    rng = random.Random(42)
    keys = keys_after(None, 5)
    for _ in range(500):
        i = rng.randrange(len(keys) + 1)
        before = keys[i - 1] if i > 0 else None
        after = keys[i] if i < len(keys) else None
        new = key_between(before, after)
        validate_key(new)
        keys.insert(i, new)
    assert keys == sorted(keys)
    assert len(set(keys)) == len(keys)


def test_python_order_matches_postgres(db: Session) -> None:
    rng = random.Random(7)
    keys = keys_after(None, 3)
    for _ in range(300):
        i = rng.randrange(len(keys) + 1)
        keys.insert(i, key_between(keys[i - 1] if i else None, keys[i] if i < len(keys) else None))
    shuffled = keys[:]
    rng.shuffle(shuffled)
    rows = db.execute(
        text('SELECT k FROM unnest(CAST(:keys AS text[])) AS k ORDER BY k COLLATE "C"'),
        {"keys": shuffled},
    ).scalars()
    assert list(rows) == sorted(keys)
