using Fluorine;

namespace BlazorServer
{
    // Central data that every circuit follows. A singleton with its own ThreadScheduler: it belongs to no circuit.
    // Pages write Name and Tags from their own circuit; Greeting is computed on the shared thread.
    public sealed class SharedState : IDisposable
    {
        public readonly Register<string> Name = new("Ada");
        public readonly Register<string> Greeting = new(Format("Ada"));
        public readonly ReactiveSortedSet<string> Tags = new(["blazor", "fluorine", "server"]);
        readonly ThreadScheduler _scheduler = ThreadScheduler.CreateNew("shared");
        readonly Reactor _reactor;

        public SharedState()
        {
            _reactor = new Reactor(_scheduler);
            _reactor.Computed(Greeting, () => Format(Name.Value));
        }

        public void Dispose() => _scheduler.Shutdown();

        static string Format(string name) => string.IsNullOrEmpty(name) ? "Hello." : "Hello, " + name + ".";
    }
}
