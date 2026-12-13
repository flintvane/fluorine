using System.Threading;
using Fluorine;

namespace BlazorWasm
{
    // Name is edited from the page. Greeting is computed from Name on the PooledScheduler, so the page only
    // reads registers. Probe is computed in the same way and records what a reaction can see on this runtime.
    public sealed class Person
    {
        public readonly Register<string> Name = new("Ada");
        public readonly Register<string> Greeting = new(Format("Ada"));
        public readonly Register<string> Probe = new("(not run yet)");
        readonly Reactor _reactor;

        public Person(PooledScheduler scheduler)
        {
            // Component code runs outside the scheduler's items, so Scheduler.Current is null here.
            _reactor = new Reactor(scheduler, false);
            _reactor.Computed(Greeting, () => Format(Name.Value));
            _reactor.Computed(Probe, () =>
                $"name={Name.Value}; Scheduler.Current is the pooled scheduler: {Scheduler.Current == scheduler}; " +
                $"Reaction.Current set: {Reaction.Current != null}; IsRecording: {Reaction.IsRecording}; thread {Environment.CurrentManagedThreadId}");
        }

        public static string Format(string name) => string.IsNullOrEmpty(name) ? "Hello." : "Hello, " + name + ".";
    }
}
