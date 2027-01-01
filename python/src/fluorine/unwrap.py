"""No-.value access via descriptors, ReactiveObject, and unwrap()."""

from __future__ import annotations

from collections.abc import Callable
from typing import Any, Generic, TypeVar, overload

from .register import Register

T = TypeVar("T")


def _is_plain_register(value: Any) -> bool:
    """True only for plain Register instances, not collection subclasses."""
    return type(value) is Register


class ReactiveField(Generic[T]):
    """Descriptor that backs a class attribute with a per-instance Register."""

    def __init__(
        self,
        initial: T = None,  # type: ignore[assignment]
        *,
        factory: Callable[[], T] | None = None,
        name: str | None = None,
        equals: Callable[[T, T], bool] | None = None,
    ) -> None:
        self._initial = initial
        self._factory = factory
        self._explicit_name = name
        self._equals = equals
        self._attr_name: str = ""
        self._storage_key: str = ""

    def __set_name__(self, owner: type[Any], name: str) -> None:
        self._attr_name = name
        self._storage_key = f"_fluorine_reg_{name}"

    def _get_register(self, instance: Any) -> Register[T]:
        reg = instance.__dict__.get(self._storage_key)
        if reg is None:
            init_val = self._factory() if self._factory is not None else self._initial
            reg = Register(
                init_val,
                name=self._explicit_name or self._attr_name or None,
                equals=self._equals,
            )
            instance.__dict__[self._storage_key] = reg
        return reg

    @overload
    def __get__(self, instance: None, owner: type[Any]) -> ReactiveField[T]: ...

    @overload
    def __get__(self, instance: Any, owner: type[Any]) -> T: ...

    def __get__(self, instance: Any, owner: type[Any]) -> Any:
        if instance is None:
            return self
        return self._get_register(instance).value

    def __set__(self, instance: Any, value: T) -> None:
        self._get_register(instance).value = value

    def get_register(self, instance: Any) -> Register[T]:
        """Return the underlying Register for instance."""
        return self._get_register(instance)


def reactive_field(
    initial: T = None,  # type: ignore[assignment]
    *,
    factory: Callable[[], T] | None = None,
    name: str | None = None,
    equals: Callable[[T, T], bool] | None = None,
) -> ReactiveField[T]:
    """Declare a descriptor-backed reactive field on any Python class."""
    return ReactiveField(initial, factory=factory, name=name, equals=equals)


class ReactiveObject:
    """Base class whose plain Register attributes read and write without .value.

    Reactive collections (which subclass Register) are returned as themselves,
    not unwrapped to their snapshot.
    """

    def __getattribute__(self, name: str) -> Any:
        value = object.__getattribute__(self, name)
        if _is_plain_register(value):
            return value.value
        return value

    def __setattr__(self, name: str, value: Any) -> None:
        try:
            current = object.__getattribute__(self, name)
        except AttributeError:
            object.__setattr__(self, name, value)
            return
        if _is_plain_register(current) and not _is_plain_register(value):
            current.value = value
            return
        object.__setattr__(self, name, value)


class _UnwrapProxy:
    """Proxy returned by unwrap()."""

    __slots__ = ("_target",)

    def __init__(self, target: Any) -> None:
        object.__setattr__(self, "_target", target)

    def __getattr__(self, name: str) -> Any:
        target = object.__getattribute__(self, "_target")
        value = getattr(target, name)
        if _is_plain_register(value):
            return value.value
        return value

    def __setattr__(self, name: str, value: Any) -> None:
        target = object.__getattribute__(self, "_target")
        try:
            current = getattr(target, name)
        except AttributeError:
            setattr(target, name, value)
            return
        if _is_plain_register(current) and not _is_plain_register(value):
            current.value = value
            return
        setattr(target, name, value)

    def __repr__(self) -> str:
        return repr(object.__getattribute__(self, "_target"))


def unwrap(obj: Any) -> Any:
    """Wrap obj so its plain Register attributes read and write without .value.

    Properties that are not a plain Register (including reactive collections) are
    returned as they are.
    """
    if obj is None or isinstance(obj, (bool, int, float, str, bytes)):
        raise TypeError("unwrap expects an object")
    return _UnwrapProxy(obj)
