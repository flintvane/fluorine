using System;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;

namespace Fluorine
{
    /// <summary>
    /// Renders <see cref="ChildContent"/> again when a register that content read changes. The page does not
    /// call <c>StateHasChanged</c> and does not subscribe by hand.
    /// </summary>
    /// <remarks>
    /// <para>Blazor builds the real render tree outside any reaction, so the wrapper cannot record that render.
    /// Instead its reaction builds <see cref="ChildContent"/> once into a throwaway builder, which records the
    /// registers it reads, and then queues a real render. The fragment therefore runs twice per change.</para>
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

        /// <summary>The scheduler that runs this wrapper's reaction. Injected.</summary>
        [Inject]
        public PooledScheduler Scheduler { get; set; }

        /// <summary>The markup to keep up to date. Registers read while it is built become dependencies.</summary>
        [Parameter]
        public RenderFragment ChildContent { get; set; }

        /// <summary>Starts the reaction. Its first run is queued, so it runs after this call returns.</summary>
        protected override void OnInitialized()
        {
            _reactor = new Reactor(Scheduler, false);
            _reactor.Add("observe", Record);
        }

        /// <inheritdoc/>
        protected override void BuildRenderTree(RenderTreeBuilder builder) => ChildContent?.Invoke(builder);

        /// <summary>Stops the reaction. The registers keep their values.</summary>
        public void Dispose() => _reactor?.Dispose();

        // Runs on the scheduler as a reaction: the reads of the dry run are recorded.
        void Record()
        {
            using (var dryRun = new RenderTreeBuilder())
                ChildContent?.Invoke(dryRun);
            // A later item, so the reads of the real render (and of child components) are not recorded here.
            Scheduler.Queue(() => _ = InvokeAsync(StateHasChanged));
        }
    }
}
