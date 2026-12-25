using System.Collections.Generic;

namespace Fluorine;

public sealed class Order
{
    readonly List<string> _items = [];

    public void Add(string item)
    {
        lock (_items)
            _items.Add(item);
    }

    public string[] Snapshot()
    {
        lock (_items)
            return [.. _items];
    }
}