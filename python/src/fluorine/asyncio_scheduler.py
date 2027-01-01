"""Optional asyncio event-loop scheduler."""

from __future__ import annotations

import asyncio
import concurrent.futures
import threading
from collections.abc import Callable
from typing import TypeVar

from . import ambient
from .errors import ReactiveException
from .scheduler import Scheduler, _QueuedItem

T = TypeVar("T")


class AsyncioScheduler(Scheduler):
    """A Scheduler that runs turns on a Python asyncio event loop.

    Due items are posted with loop.call_soon_threadsafe and delayed items with
    loop.call_later (marshalled onto the loop thread). Batches are bounded by
    max_batch_items and max_batch_seconds, yielding back to the event loop
    between batches.
    """

    def __init__(
        self,
        loop: asyncio.AbstractEventLoop | None = None,
        *,
        name: str | None = None,
        max_batch_seconds: float = 0.008,
        max_batch_items: int = 64,
    ) -> None:
        self._loop: asyncio.AbstractEventLoop = (
            loop if loop is not None else asyncio.get_running_loop()
        )
        self._loop_thread_id: int | None = None
        self._asyncio_handle: asyncio.Handle | asyncio.TimerHandle | None = None
        self._asyncio_due: float | None = None
        super().__init__(
            name=name,
            clock=None,
            max_batch_seconds=max_batch_seconds,
            max_batch_items=max_batch_items,
        )

    def _should_use_thread(self) -> bool:
        return False

    @property
    def loop(self) -> asyncio.AbstractEventLoop:
        return self._loop

    def _notify_work(self) -> None:
        """Caller holds self._lock."""
        if self._finished:
            return
        try:
            self._loop.call_soon_threadsafe(self._schedule_on_loop, False)
        except RuntimeError:
            # Event loop is already closed
            pass

    def _schedule_on_loop(self, force_yield: bool) -> None:
        self._loop_thread_id = threading.get_ident()
        with self._lock:
            if self._finished:
                return
            if self._finishing:
                self._cancel_asyncio_handle()
                self._asyncio_handle = self._loop.call_soon(self._asyncio_turn)
                return
            if not self._heap:
                self._cancel_asyncio_handle()
                return
            next_due = self._heap[0].due
            now = self.now()
            delay = max(0.0, next_due - now)
            if delay == 0.0 and not force_yield:
                if self._asyncio_handle is not None and self._asyncio_due is None:
                    return
                self._cancel_asyncio_handle()
                self._asyncio_due = None
                self._asyncio_handle = self._loop.call_soon(self._asyncio_turn)
            else:
                target = now + delay
                if (
                    self._asyncio_handle is not None
                    and self._asyncio_due is not None
                    and self._asyncio_due <= target
                ):
                    return
                self._cancel_asyncio_handle()
                self._asyncio_due = target
                self._asyncio_handle = self._loop.call_later(delay, self._asyncio_turn)

    def _cancel_asyncio_handle(self) -> None:
        if self._asyncio_handle is not None:
            self._asyncio_handle.cancel()
            self._asyncio_handle = None
            self._asyncio_due = None

    def _asyncio_turn(self) -> None:
        self._loop_thread_id = threading.get_ident()
        with self._lock:
            self._asyncio_handle = None
            self._asyncio_due = None
        done = self._run_batch(yield_with_timer=False)
        if not done:
            with self._lock:
                has_more_due = bool(self._heap) and self._heap[0].due <= self.now()
            self._schedule_on_loop(force_yield=has_more_due)

    def run(self, action: Callable[[], T] | None) -> T | None:
        """Run action on this scheduler's event loop.

        - Inside the same scheduler turn: runs inline.
        - From another thread: submits to the event loop and blocks for the result.
        - From the event loop thread inside another scheduler: raises ReactiveException.
        """
        if action is None:
            return None
        if not callable(action):
            raise TypeError("run expects a callable")
        if self._finishing:
            raise ReactiveException("Scheduler is shutting down")

        current = ambient.current_scheduler.get()
        if current is self:
            return action()

        on_loop_thread = False
        try:
            running = asyncio.get_running_loop()
            on_loop_thread = running is self._loop
        except RuntimeError:
            on_loop_thread = self._loop_thread_id == threading.get_ident()

        if on_loop_thread:
            if current is not None and current is not self:
                raise ReactiveException(
                    "Cannot synchronously run on an AsyncioScheduler while another scheduler is current"
                )
            tok = ambient.current_scheduler.set(self)
            try:
                return action()
            finally:
                ambient.current_scheduler.reset(tok)

        fut: concurrent.futures.Future[T] = concurrent.futures.Future()

        def _wrapper() -> None:
            try:
                res = action()
            except BaseException as exc:  # noqa: BLE001
                if not fut.done():
                    fut.set_exception(exc)
            else:
                if not fut.done():
                    fut.set_result(res)

        with self._lock:
            if self._finishing:
                raise ReactiveException("Scheduler is shutting down")
            seq = self._next_sequence
            self._next_sequence += 1
            item = _QueuedItem(due=self.now(), sequence=seq, action=_wrapper)
            self._heap_push(item)
            self._notify_work()

        return fut.result()

    async def run_async(self, action: Callable[[], T]) -> T:
        """Await execution of action on this scheduler's event loop."""
        if not callable(action):
            raise TypeError("run_async expects a callable")
        if self._finishing:
            raise ReactiveException("Scheduler is shutting down")

        fut: asyncio.Future[T] = self._loop.create_future()

        def _wrapper() -> None:
            try:
                res = action()
            except BaseException as exc:  # noqa: BLE001
                if not fut.done():
                    fut.set_exception(exc)
            else:
                if not fut.done():
                    fut.set_result(res)

        self.queue(_wrapper)
        return await fut

    async def wait_finished_async(self) -> None:
        """Await completion of shutdown on the event loop."""
        while not self._finished:
            await asyncio.sleep(0)
