using System;
using System.Threading;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace Fluorine
{
    /// <summary>
    /// Renders <see cref="ChildContent"/> again when a register that content read changes.
    /// The page does not call <c>StateHasChanged</c> and does not subscribe by hand.
    /// </summary>
    /// <remarks>
    /// <para>Wrap the markup that reads registers. A read of <c>Register&lt;T&gt;.Value</c> inside the
    /// wrapper subscribes this component. A write that changes the value queues one render on the
    /// circuit's <see cref="BlazorScheduler"/>. Two-way binding is ordinary Razor:
    /// <c>@bind="model.Name.Value"</c> writes the register, and the wrapper renders again.</para>
    /// <para>Reads inside a child component's own render are not reads of this wrapper. Blazor renders
    /// that component after the wrapper's fragment returns, and recording has stopped by then. Wrap
    /// that markup in its own <c>Observe</c>, or read the register in the wrapper's content.</para>
    /// <para>Put a <see cref="BlazorScheduler"/> in dependency injection (<see cref="FluorineServiceCollectionExtensions.AddFluorine"/>)
    /// and attach it from a component before this wrapper is created. The wrapper takes the scheduler
    /// from injection. Disposing the wrapper stops its reaction. The registers keep their values.</para>
    /// </remarks>
    /// <example>
    /// <code>
    /// &lt;Observe&gt;
    ///     &lt;input @bind="Person.Name.Value" @bind:event="oninput" /&gt;
    ///     &lt;p&gt;@Person.Greeting.Value&lt;/p&gt;
    /// &lt;/Observe&gt;
    /// </code>
    /// </example>
    public sealed class Observe : ComponentBase, IDisposable
    {
        Reactor _reactor;
        Reaction _reaction;
        int _disposed;

        /// <summary>
        /// The scheduler this wrapper's reaction runs on. Injected. One per circuit, or one per
        /// WebAssembly application.
        /// </summary>
        [Inject]
        public BlazorScheduler Scheduler { get; set; }

        /// <summary>
        /// The markup to keep up to date. Registers read while this fragment runs become dependencies.
        /// </summary>
        [Parameter]
        public RenderFragment ChildContent { get; set; }

        /// <summary>
        /// Starts the reaction that renders <see cref="ChildContent"/> again after a register it read changes.
        /// </summary>
        /// <exception cref="ReactiveException"><see cref="Scheduler"/> is missing, or it cannot attach because
        /// no synchronisation context is current.</exception>
        protected override void OnInitialized()
        {
            if (Scheduler == null)
                throw new ReactiveException(
                    "Observe requires a BlazorScheduler. Register it with AddFluorine.");
            Scheduler.EnsureAttached();
            // The component owns the reactor. keepAlive false lets it be collected with the component
            // if a render is abandoned without Dispose. Dispose still stops it at once.
            _reactor = new Reactor(Scheduler, false);
            _reaction = _reactor.Add("observe", OnChanged);
        }

        /// <summary>
        /// Renders <see cref="ChildContent"/> while the reaction records, or joins a reaction that is
        /// already recording.
        /// </summary>
        /// <param name="builder">The builder supplied by the renderer.</param>
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            if (ChildContent == null)
                return;

            var current = Reaction.Current;
            if (current != null && current != _reaction)
            {
                // An ancestor wrapper is recording this whole render. Reads belong to it.
                // Starting a second reaction here would throw.
                ChildContent(builder);
                return;
            }

            if (_reaction == null)
            {
                ChildContent(builder);
                return;
            }

            // The fragment is the only thing this wrapper tracks. Record subscribes it whether
            // the render came from the host or from the refresh queued below. A nested
            // component renders after this returns, so its reads are not included.
            _reaction.Record(() =>
            {
                using (Scheduler.Enter())
                    ChildContent(builder);
            });
        }

        /// <summary>
        /// Stops the reaction. The registers it read keep their last values.
        /// </summary>
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            _reactor?.Dispose();
            _reactor = null;
            _reaction = null;
        }

        void OnChanged()
        {
            // This run reads nothing. Hold the subscriptions so they survive until the render
            // records again. The render is a later turn: Blazor renders child components after
            // the fragment returns, and those reads would subscribe this reaction if
            // StateHasChanged ran while this reaction was still current.
            _reaction?.HoldSubscriptions();
            Scheduler.Queue(StateHasChanged);
        }
    }
}
