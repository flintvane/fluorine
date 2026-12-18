using System;
using System.Collections.Generic;

namespace Fluorine;

/// <summary>
/// The no scheduler has a public Queue() method which will attempt to immediatelly execute the action.
/// If that is not possible it ends up on a queue which is processed as soon as another message is added.
/// This scheduler is not semantically 100%
/// </summary>
public sealed class NoScheduler : Scheduler
{
    private readonly Queue<Action> queue = new Queue<Action>();
    public static NoScheduler Create(string name) => new(name);

    private NoScheduler(string name) => Name = name;
    public string Name { get; set; }
    public override string ToString() => Name;

    private static NoScheduler Instance;

    protected override void Install()
    {
        if (Instance != null)
            throw new ReactiveException("Cannot set up no scheduler multiple times");
        Instance = this;
        All.Add(this);
    }

    protected override void Uninstall()
    {
        Instance = null;
        base.Uninstall();
    }

    internal override void ModifyQueuePos(Reaction reaction, Timing newTiming = default)
    {
        // TODO - this is transitional. It does not respect the runIn method
        if (reaction != null)
            Queue(() => Run(reaction));
    }

    public override void Shutdown()
    {
        RequestShutdown();
        if (!running)
            CompleteShutdown();
    }

    public override void Queue(Action action)
    {
        queue.Enqueue(action);
        if (!running)
            Run();
    }

    private bool running;

    public void Run()
    {
        running = true;
        while (queue.Count > 0)
        {
            SwapCurrent(this);
            var action = queue.Dequeue();
            RunWhenNotShuttingDown(action);
            SwapCurrent(null);
        }
        running = false;

        if (IsFinishing)
            CompleteShutdown();
    }
}