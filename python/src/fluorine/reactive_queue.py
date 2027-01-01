"""ReactiveQueue: double-ended reactive queue."""

from __future__ import annotations

import threading
from collections import deque
from collections.abc import Iterable, Iterator
from typing import Any, Generic, TypeVar

from .errors import ReactiveException
from .register import Register, Signal

T = TypeVar("T")


class ReactiveQueue(Register[tuple[T, ...]], Generic[T]):
    """A reactive double-ended queue with count, head, and tail subscriptions."""

    def __init__(self, items: Iterable[T] = (), *, name: str | None = None) -> None:
        self._deque: deque[T] = deque(items)
        self._col_lock = threading.RLock()
        self._count_signal = Signal()
        self._head_signal = Signal()
        self._tail_signal = Signal()
        super().__init__(tuple(self._deque), name=name)

    @property
    def value(self) -> tuple[T, ...]:
        self.record_read()
        with self._col_lock:
            return self._value

    @value.setter
    def value(self, _ignored: Any) -> None:
        raise ReactiveException("ReactiveQueue.value is read-only")

    @property
    def count(self) -> int:
        self._count_signal.record_read()
        with self._col_lock:
            return len(self._deque)

    def __len__(self) -> int:
        return self.count

    def __iter__(self) -> Iterator[T]:
        return iter(self.value)

    def push_back(self, item: T) -> None:
        to_trigger: list[Signal] = []
        with self._col_lock:
            was_empty = len(self._deque) == 0
            self._deque.append(item)
            self._value = tuple(self._deque)
            to_trigger.append(self._count_signal)
            to_trigger.append(self._tail_signal)
            if was_empty:
                to_trigger.append(self._head_signal)
        for sig in to_trigger:
            sig.trigger_reactions()
        self.trigger_reactions()

    def push_front(self, item: T) -> None:
        to_trigger: list[Signal] = []
        with self._col_lock:
            was_empty = len(self._deque) == 0
            self._deque.appendleft(item)
            self._value = tuple(self._deque)
            to_trigger.append(self._count_signal)
            to_trigger.append(self._head_signal)
            if was_empty:
                to_trigger.append(self._tail_signal)
        for sig in to_trigger:
            sig.trigger_reactions()
        self.trigger_reactions()

    def peek_front(self) -> T:
        self._head_signal.record_read()
        with self._col_lock:
            if not self._deque:
                raise IndexError("queue is empty")
            return self._deque[0]

    def peek_back(self) -> T:
        self._tail_signal.record_read()
        with self._col_lock:
            if not self._deque:
                raise IndexError("queue is empty")
            return self._deque[-1]

    def try_pop_front(self) -> tuple[bool, T | None]:
        self._head_signal.record_read()
        to_trigger: list[Signal] = []
        with self._col_lock:
            if not self._deque:
                return (False, None)
            item = self._deque.popleft()
            self._value = tuple(self._deque)
            to_trigger.append(self._count_signal)
            to_trigger.append(self._head_signal)
            if not self._deque:
                to_trigger.append(self._tail_signal)
        for sig in to_trigger:
            sig.trigger_reactions()
        self.trigger_reactions()
        return (True, item)

    def try_pop_back(self) -> tuple[bool, T | None]:
        self._tail_signal.record_read()
        to_trigger: list[Signal] = []
        with self._col_lock:
            if not self._deque:
                return (False, None)
            item = self._deque.pop()
            self._value = tuple(self._deque)
            to_trigger.append(self._count_signal)
            to_trigger.append(self._tail_signal)
            if not self._deque:
                to_trigger.append(self._head_signal)
        for sig in to_trigger:
            sig.trigger_reactions()
        self.trigger_reactions()
        return (True, item)

    def pop_front(self) -> T:
        ok, item = self.try_pop_front()
        if not ok:
            raise IndexError("pop from empty queue")
        return item  # type: ignore[return-value]

    def pop_back(self) -> T:
        ok, item = self.try_pop_back()
        if not ok:
            raise IndexError("pop from empty queue")
        return item  # type: ignore[return-value]

    def clear(self) -> None:
        with self._col_lock:
            if not self._deque:
                return
            self._deque.clear()
            self._value = ()
        self._count_signal.trigger_reactions()
        self._head_signal.trigger_reactions()
        self._tail_signal.trigger_reactions()
        self.trigger_reactions()

    def set_value(self, _new_value: Any) -> bool:
        raise TypeError('A reactive queue has no value. Add elements with push_front or push_back.')

    def exchange(self, _new_value: Any) -> tuple[bool, Any]:
        raise TypeError('A reactive queue has no value. Add elements with push_front or push_back.')
