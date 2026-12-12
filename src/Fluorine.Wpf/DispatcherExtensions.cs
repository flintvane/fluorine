using System;
using System.Windows.Threading;

namespace Fluorine;

public static class DispatcherExtensions
{
    public static void Queue(this Dispatcher dispatcher, Action action)
    {
        dispatcher.InvokeAsync(
            ()=>Reactive.SafeInvoke(
                () => dispatcher.BeginInvoke(action)));
    }
}