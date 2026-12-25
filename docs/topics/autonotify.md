[← The WPF scheduler](wpf-scheduler.md) · [Topics](../index.md) · [Showing a reactive set in WPF →](observable-collections.md)

# 2. AutoNotify: notifying WPF

WPF bindings listen to `INotifyPropertyChanged`. `AutoNotify` is a model base class that raises `PropertyChanged` when a marked getter starts returning a different value. It lives in the `Fluorine` project. The getter reads registers in the usual way, so the notification is just another reaction: it runs on the scheduler where the object was created.

## A model

Derive from `AutoNotify`. The short way to write a stored property is `[Reactive]` on a partial property: the [source generator](reactive-attribute.md) adds the register and the accessors, and marks the property `[AutoNotify]`. A value that is computed from other properties is a getter marked `[AutoNotify]`:

```csharp
public partial class Person : AutoNotify
{
    [Reactive] public partial string FirstName { get; set; }
    [Reactive] public partial string LastName { get; set; }

    [AutoNotify]
    public string FullName
    {
        get { return FirstName + " " + LastName; }
    }

    public Person()
    {
        FirstName = "Ada";
        LastName = "Lovelace";
    }
}
```

Without the generator, write the register and the accessors yourself. The setter stores the value as it is given, so `null` stays `null` and `""` stays `""`:

```csharp
readonly Register<string> _firstName = new Register<string>("Ada");

[AutoNotify]
public string FirstName
{
    get { return _firstName.Value; }
    set { _firstName.Value = value; }
}
```

Construct the object on the dispatcher thread, after that thread has a `DispatcherScheduler` from `Fluorine.Wpf`. `AutoNotify()` creates the object's reactor on `Scheduler.Current`, or on `Scheduler.Default` when the thread has no scheduler. In this implementation `AutoNotify` itself derives from `Reactor`, so the object is the reactor: you can call `Add`, `Computed` and `Dispose` on it.

A constructor throws `ReactiveException` only when the thread has no scheduler and `Scheduler.Default` is `null`, as `new Reactor()` does. The exception is not logged.

## How notification works

For every marked property, one reaction is added to that reactor. It reads the getter. The first run records the dependencies and the value, and raises nothing: `INotifyPropertyChanged` notifies only on change. A later run raises `PropertyChanged` with the property name when the getter returns a value that differs by `object.Equals`, and stores the new value.

The reaction runs on the reactor's scheduler, so `PropertyChanged` is raised on that thread. WPF bindings must hear it on the dispatcher thread. Create the model there: for example in `App.OnStartup` after `DispatcherScheduler.AttachToCurrent()`, or inside `Run` on the scheduler that `DispatcherScheduler.CreateNew` returns.

The first run is queued, so it happens after the derived constructor has finished. Property reactions are also created only when the first handler attaches to `PropertyChanged`. Objects that nobody binds to cost no property reactions. Methods marked `[Reactive]` are different: they are added in the constructor; see [The Reactive attribute](reactive-attribute.md).

## Inheritance

A marked property stays marked in derived classes, including overrides. A property declared with `new` hides it and is marked only if it carries `[AutoNotify]` itself.

## Lifetime

`Dispose()` disposes the reactor and its reactions. Afterwards the object raises no further notifications. Disposing twice is fine.

```csharp
person.Dispose();
```

The object's reactor is created with `keepAlive: false`, so an `AutoNotify` object that nothing references any more can be collected without being disposed ([Reactors and lifetimes](reactors.md)). An object that nobody references is collected even if a `[Reactive]` method has a side effect, such as logging, so keep a reference to objects that must keep working. `Dispose` is how to stop notifications early.

## Binding in XAML

Set the object as `DataContext`. The bindings are ordinary WPF bindings:

```xml
<TextBox Text="{Binding FirstName, UpdateSourceTrigger=PropertyChanged}"/>
<TextBlock Text="{Binding FullName, Mode=OneWay}"/>
```

`UpdateSourceTrigger=PropertyChanged` writes the setter on each keystroke. A write from any thread still queues the notification on the model's scheduler, so another window that shares the same object can follow along ([PersonEditor](person-editor.md)).

The same object can be bound from WinForms without `PropertyChanged`: a `FormsReactor` reaction that reads the getter subscribes to the registers directly ([Binding a model to WinForms](winforms-binding.md)).

[← The WPF scheduler](wpf-scheduler.md) · [Topics](../index.md) · [Showing a reactive set in WPF →](observable-collections.md)
