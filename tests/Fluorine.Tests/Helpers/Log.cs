using System;
using System.Collections.Generic;

namespace Fluorine;

public sealed class Log : IDisposable
{
    readonly List<Exception> _items = [];

    public Log()
    {
        Reactive.UnhandledException += On;
    }

    void On(Exception exception)
    {
        lock (_items)
            _items.Add(exception);
    }

    public int Count
    {
        get
        {
            lock (_items)
                return _items.Count;
        }
    }

    public void Clear()
    {
        lock (_items)
            _items.Clear();
    }

    public Exception[] Snapshot()
    {
        lock (_items)
            return [.. _items];
    }

    public void Dispose()
    {
        Reactive.UnhandledException -= On;
    }
}