using System;
using System.Threading;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace Fluorine
{
    /// <summary>
    /// Renders <see cref="ChildContent"/> again when a register that content read changes. The page does not
    /// call <c>StateHasChanged</c> and does not subscribe by hand.
    /// </summary>
    /// <remarks>
    /// <para>The wrapper owns one reaction. Whenever Blazor builds the render tree, the fragment runs as that
    /// reaction's recorded run, through <see cref="PuddleScheduler.Execute"/>, so the registers it reads become the
    /// reaction's dependencies and the fragment runs once per render. When one of them changes, the reaction runs
    /// again on the scheduler. That run reads nothing, which makes the reaction let go of its registers, and only
    /// asks Blazor for a new render. The new render records the registers it reads that time.</para>
    /// <para>The new render is posted to the thread pool rather than started inside the reaction, because Blazor
    /// can render synchronously inside <c>StateHasChanged</c>, and the render must not run inside a scheduler item.</para>
    /// <para>Only reads made by the fragment itself count. A child component reads its own registers when Blazor
    /// renders it, so wrap its markup in its own <c>Observe</c>.</para>
    /// <para>Register the scheduler with <see cref="FluorineServiceCollectionExtensions.AddFluorine"/>.</para>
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
        RenderTreeBuilder _builder;
        bool _rendering;

        /// <summary>The scheduler that runs this wrapper's reaction. Injected.</summary>
        [Inject]
        public PuddleScheduler Scheduler { get; set; }

        /// <summary>The markup to keep up to date. Registers read while it is built become dependencies.</summary>
        [Parameter]
        public RenderFragment ChildContent { get; set; }

        /// <summary>Creates the reaction. Its first run is queued, so it runs after this call returns.</summary>
        protected override void OnInitialized()
        {
            _reactor = new Reactor(Scheduler, false);
            _reaction = _reactor.Add("observe", () =>
            {
                if (_rendering) ChildContent?.Invoke(_builder);   // run by Execute: Blazor's render, recorded
                else Refresh();                                   // run by a trigger: reads nothing
            });
        }

        /// <inheritdoc/>
        protected override void BuildRenderTree(RenderTreeBuilder builder)
        {
            _builder = builder;
            _rendering = true;
            try
            {
                Scheduler.Execute(_reaction);
            }
            finally
            {
                _rendering = false;
                _builder = null;
            }
        }

        /// <summary>Stops the reaction. The registers keep their values.</summary>
        public void Dispose() => _reactor?.Dispose();

        // Runs on the scheduler as a reaction. It reads no register, so the reaction drops its dependencies.
        // Blazor renders inside StateHasChanged on WebAssembly, and that render calls Execute, which cannot
        // start while this item runs. So the render is posted to the browser's loop, after this item.
        void Refresh() => ThreadPool.UnsafeQueueUserWorkItem(_ => _ = InvokeAsync(StateHasChanged), null);
    }
}
