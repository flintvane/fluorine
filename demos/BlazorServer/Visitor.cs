using System.Collections.Concurrent;
using System.Diagnostics;
using Fluorine;

namespace BlazorServer
{
    // State of one circuit (scoped). Its reactor runs on the circuit's scheduler, injected as plain Scheduler.
    public sealed class Visitor
    {
        static int _next;
        public readonly int Id = Interlocked.Increment(ref _next);
        public readonly Register<int> Clicks = new(0);
        public readonly Register<string> Probe = new("(not run yet)");
        readonly Scheduler _scheduler;
        readonly Reactor _reactor;
        readonly HashSet<int> _renderThreads = new();
        int _renders;

        public Visitor(Scheduler scheduler, SharedState shared, CircuitList list)
        {
            _scheduler = scheduler;
            _reactor = new Reactor(scheduler, false);
            // A per-circuit reaction that follows central data: runs as an item of this circuit's scheduler.
            _reactor.Computed(Probe, () =>
                $"name={shared.Name.Value}; clicks={Clicks.Value}; Scheduler.Current={Scheduler.Current}; " +
                $"Reaction.Current set: {Reaction.Current != null}; IsRecording: {Reaction.IsRecording}; " +
                $"thread {Environment.CurrentManagedThreadId}; SyncContext {SynchronizationContext.Current?.GetType().Name}");
            list.Add(Id, scheduler);
        }

        // Called from inside an AutoRender section: what a render sees.
        public string RenderProbe(string section)
        {
            _renders++;
            var thread = Environment.CurrentManagedThreadId;
            lock (_renderThreads) _renderThreads.Add(thread);
            // Synchronous render inside one of our items? Then CircuitScheduler.RunOne is on the stack.
            var insideItem = new StackTrace().ToString().Contains("CircuitScheduler.RunOne");
            var text = $"{section} render #{_renders}: Scheduler.Current={Scheduler.Current}; Reaction.Current set: {Reaction.Current != null}; " +
                       $"IsRecording: {Reaction.IsRecording}; inside a scheduler item: {insideItem}; thread {thread}; " +
                       $"threads seen by this circuit's renders: {_renderThreads.Count}";
            Console.WriteLine($"PROBE circuit {Id} ({_scheduler}): {text}");
            return text;
        }
    }

    // Demo only: lists the circuit schedulers and whether they are still running.
    public sealed class CircuitList
    {
        readonly ConcurrentDictionary<int, Scheduler> _all = new();
        public void Add(int id, Scheduler scheduler) => _all[id] = scheduler;

        public string Report() => string.Join("\n", _all.OrderBy(p => p.Key).Select(p =>
        {
            try
            {
                // Run waits for an item on the circuit's dispatcher; it throws once the scheduler has finished.
                var thread = p.Value.Run(() => Environment.CurrentManagedThreadId);
                return $"visitor {p.Key} {p.Value}: alive (item ran on thread {thread})";
            }
            catch (ReactiveException e)
            {
                return $"visitor {p.Key} {p.Value}: finished ({e.Message})";
            }
        }));
    }
}
