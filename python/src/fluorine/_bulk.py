"""Shared helpers for bulk set/apply on reactive collections."""

from __future__ import annotations

from typing import Any

from .errors import ReactiveException
from .reactive_list import ChangeKind


def require_iterable(items: Any, what: str) -> list[Any]:
    if items is None:
        raise TypeError(f"{what} must not be None")
    try:
        return list(items)
    except TypeError as exc:
        raise TypeError(f"{what} must be iterable") from exc


def kind_of(change: Any) -> Any:
    kind = change.kind if hasattr(change, "kind") else change["kind"]
    if isinstance(kind, str):
        kind = ChangeKind(kind)
    return kind


def field(change: Any, name: str) -> Any:
    if hasattr(change, name):
        return getattr(change, name)
    return change[name]
