using System;

namespace Fluorine;

static class TypeHelpers
{
    public static bool IsComparable(Type type)
    {
        if (type is null) return false;

        // Preferred generic interface
        if (typeof(IComparable<>).MakeGenericType(type).IsAssignableFrom(type)) return true;

        // Non-generic fallback
        if (typeof(IComparable).IsAssignableFrom(type)) return true;

        // Enums are comparable
        if (type.IsEnum) return true;

        // Nullable<T>
        var underlying = Nullable.GetUnderlyingType(type);
        return underlying != null && IsComparable(underlying);
    }
}