using System;
using Fluorine;

namespace BlazorDemo
{
    // One person, shared by the Interactive Server app and the Interactive WebAssembly app.
    // Name is edited from the page. Greeting is computed from Name, so the page reads a
    // register and does not format the string itself.
    //
    // The computed reaction is queued, so it runs after Use returns. Greeting is given the
    // same text up front (R-COMP-2): the first paint is not an empty line.
    //
    // Use is called from the page, on the renderer turn, once the BlazorScheduler is attached.
    // The reactor is keepAlive false and this object holds it, so it lives with the person.
    public sealed class Person
    {
        public readonly Register<string> Name = new("Ada");
        public readonly Register<string> Greeting = new(Format("Ada"));
        Reactor? _reactor;

        public void Use(Scheduler scheduler)
        {
            if (scheduler == null)
                throw new ArgumentNullException(nameof(scheduler));
            if (_reactor != null)
                return;
            _reactor = new Reactor(scheduler, false);
            _reactor.Computed(Greeting, () => Format(Name.Value));
        }

        public static string Format(string name)
        {
            if (string.IsNullOrEmpty(name))
                return "Hello.";
            return "Hello, " + name + ".";
        }
    }
}
