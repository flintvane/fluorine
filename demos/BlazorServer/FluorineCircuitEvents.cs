using System;
using System.Threading;
using System.Threading.Tasks;
using Fluorine;
using Microsoft.AspNetCore.Components.Server.Circuits;

namespace BlazorServer
{
    // Interactive Server runs each circuit turn on a thread-pool thread. The scheduler is not
    // installed on that thread. Enter makes Scheduler.Current return it for the turn, including
    // across an await, so a handler can call new Reactor() the way a WPF window can after
    // DispatcherScheduler.AttachToCurrent. WebAssembly does not need this: EnsureAttached
    // installs the scheduler on the browser thread.
    public sealed class FluorineCircuitEvents : CircuitHandler
    {
        readonly BlazorScheduler _scheduler;

        public FluorineCircuitEvents(BlazorScheduler scheduler)
        {
            _scheduler = scheduler;
        }

        public override Func<CircuitInboundActivityContext, Task> CreateInboundActivityHandler(
            Func<CircuitInboundActivityContext, Task> next)
        {
            return async context =>
            {
                if (SynchronizationContext.Current == null)
                {
                    await next(context).ConfigureAwait(true);
                    return;
                }

                _scheduler.EnsureAttached();
                using (_scheduler.Enter())
                    await next(context).ConfigureAwait(true);
            };
        }
    }
}
