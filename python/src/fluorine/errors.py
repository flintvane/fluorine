"""Fluorine exception types."""

from __future__ import annotations


class ReactiveException(Exception):
    """A mistake in how Fluorine is used, such as creating a reactor with no scheduler.

    Thrown directly to the caller and never logged through Reactive.unhandled_exception.
    Exceptions raised by user code keep their own types.
    """
