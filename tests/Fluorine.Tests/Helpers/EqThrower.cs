using System;

namespace Fluorine;

sealed class EqThrower
{
    public override bool Equals(object obj)
    {
        throw new InvalidOperationException("equality threw");
    }

    public override int GetHashCode()
    {
        return 0;
    }
}