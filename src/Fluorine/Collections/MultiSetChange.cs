namespace Fluorine;

public readonly struct MultiSetChange<TKey, TValue>(ChangeKind kind, TKey key, TValue value)
{
    public ChangeKind Kind { get; } = kind;
    public TKey Key { get; } = key;

    /// <summary>The added value, or the removed value.</summary>
    public TValue Value { get; } = value;
}
