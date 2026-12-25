using System;
using System.Threading;

namespace Fluorine;

public sealed class Hold(ManualResetEvent release) : IDisposable
{
    int _done;

    public void Release()
    {
        if (Interlocked.Exchange(ref _done, 1) != 0)
            return;
        release.Set();
    }

    public void Dispose()
    {
        Release();
    }
}