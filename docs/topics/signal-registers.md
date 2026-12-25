[← Pausing: reads that do not subscribe](pausing.md) · [Topics](../index.md) · [Derived values, self-writes and cycles →](derived-values.md)

# 11. Signal registers and shadow registers

`Register` without a type argument is a register without a value: a pure signal.

## The two calls

```csharp
var changed = new Register();

changed.RecordRead();        // inside a reaction: subscribe to this signal
changed.TriggerReactions();  // trigger every reaction that read it
```

- `RecordRead()` subscribes the running reaction, unless recording is paused.
- `TriggerReactions()` triggers all connected reactions.

Both can be called from any thread. `Register<T>` derives from `Register`, so these calls exist on every register. `TriggerReactions()` on a `Register<T>` triggers its readers without changing the value and regardless of equality.

## Shadow registers

Some controls hold their data themselves, such as a text box. A shadow register sits next to the control and makes it readable by reactions:

```csharp
class TrackedTextBox
{
    readonly TextBox box;
    readonly Register textChanged = new Register();

    public TrackedTextBox(TextBox box)
    {
        this.box = box;
        box.TextChanged += (s, e) => textChanged.TriggerReactions();
    }

    public string Text
    {
        get { textChanged.RecordRead(); return box.Text; }
    }
}
```

A reaction that reads `Text` depends on the text box, and runs again whenever the user types:

```csharp
reactor.Add(() => okButton.Enabled = searchBox.Text.Length > 0);
```

This is the purpose of the manual trigger. Objects whose state changes inside them provide registers for that state instead.

To bind a model to WinForms text, visibility and enabled state, `FormsReactor` is the dedicated helper ([Binding a model to WinForms](winforms-binding.md)).

Collections of members, entries or slots are registers with a value-less base too; they are covered in the Collections section, which starts with [Reactive sets](reactive-sets.md).

[← Pausing: reads that do not subscribe](pausing.md) · [Topics](../index.md) · [Derived values, self-writes and cycles →](derived-values.md)
