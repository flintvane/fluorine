"""Library-wide entry points for error reporting and shutdown."""

from __future__ import annotations

import inspect
import logging
from collections.abc import Callable
from typing import Any

from . import ambient
from .registry import snapshot_schedulers

_logger = logging.getLogger("fluorine")


class Reactive:
    """Library-wide error reporting and global scheduler shutdown."""

    unhandled_exception: Callable[[BaseException], None] | None = None
    """Called for every exception with no caller (reactions and queued actions).

    When None, exceptions are logged as warnings via logging.getLogger("fluorine").
    If the handler itself raises, both exceptions are logged and the scheduler continues.
    """

    @staticmethod
    def report(error: BaseException | None) -> None:
        """Report error through Reactive.unhandled_exception."""
        if error is None:
            return
        try:
            handler = Reactive.unhandled_exception
            if handler is None:
                _logger.warning("Fluorine warning: %r", error)
            else:
                handler(error)
        except Exception as handler_error:  # noqa: BLE001
            _logger.warning("Fluorine warning: %r", error)
            _logger.warning("Fluorine warning: handler threw: %r", handler_error)

    @staticmethod
    def shutdown() -> None:
        """Request shutdown of every scheduler and wait for all other threaded schedulers.

        The scheduler whose turn is currently running (if any) finishes when its turn
        returns; shutdown() does not deadlock waiting for it. FakeClock schedulers
        finish when their clock is next flushed or drained.
        """
        current = ambient.current_scheduler.get()
        all_schedulers = snapshot_schedulers()
        for scheduler in all_schedulers:
            scheduler.shutdown()
        for scheduler in all_schedulers:
            if scheduler is current:
                continue
            if scheduler._uses_thread:
                scheduler.wait_finished()


def safe_invoke(action: Callable[[], Any] | None) -> None:
    """Run user work and report any exception through Reactive.report."""
    if action is None:
        return
    try:
        result = action()
        if inspect.iscoroutine(result):
            # A coroutine returned by a synchronous reaction is not part of the run;
            # close it cleanly so Python does not emit an unawaited-coroutine warning.
            result.close()
    except Exception as error:  # noqa: BLE001
        Reactive.report(error)
