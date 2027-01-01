[← Overview](index.md) · [Topics](../index.md) · [Reactors, reactions and pausing →](reactors-and-reactions.md)

# 2. Registers, signals, and no-.value access

## Signal and Register

A `Signal` holds no value; `record_read()` subscribes the active recording reaction and `trigger_reactions()` queues its readers.

A `Register[T]` extends `Signal` with a stored value:

```python
from fluorine import Register

count: Register[int] = Register(0, name="count")
count.value = 1                  # stores and triggers readers
changed = count.set_value(1)     # False (equal)
changed, old = count.exchange(2) # (True, 1)
```

Default equality uses `==` with `NaN == NaN` treated as equal. Pass `equals=` for custom value equality.

## Accessing registers without `.value`

### Descriptors (`reactive_field`)

```python
from fluorine import ReactiveField, reactive, reactive_field

class Point:
    x: ReactiveField[int] = reactive_field(0)
    y: ReactiveField[int] = reactive_field(0)

    @reactive
    def log_sum(self) -> None:
        print(self.x + self.y)
```

### `ReactiveObject` and `unwrap`

Subclass `ReactiveObject` (or wrap an instance with `unwrap(obj)`) to unwrap plain `Register` attributes automatically while leaving reactive collections (which subclass `Register`) intact.

[← Overview](index.md) · [Topics](../index.md) · [Reactors, reactions and pausing →](reactors-and-reactions.md)
