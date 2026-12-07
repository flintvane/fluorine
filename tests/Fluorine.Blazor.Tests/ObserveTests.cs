using System;
using System.Threading.Tasks;
using BlazorDemo;
using Fluorine;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.RenderTree;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Fluorine.Blazor.Tests
{
    public class ObserveTests
    {
        [Fact]
        public async Task BoundNameUpdatesTheComputedGreeting()
        {
            await using (var host = await RenderHost.Start())
            {
                var person = new Person();
                var view = new GreetingView { Person = person, Scheduler = host.Scheduler };
                await host.Render(view);
                await host.WaitUntil(() => view.GreetingShown == "Hello, Ada.");

                person.Name.Value = "Grace";
                await host.WaitUntil(() => view.GreetingShown == "Hello, Grace.");
                Assert.Null(host.Failure);
            }
        }

        [Fact]
        public async Task SharedPersonMatchesThePageFormat()
        {
            await using (var host = await RenderHost.Start())
            {
                var person = new Person();
                var view = new GreetingView { Person = person, Scheduler = host.Scheduler };
                await host.Render(view);
                await host.WaitUntil(() => view.GreetingShown == Person.Format("Ada"));
                person.Name.Value = "";
                await host.WaitUntil(() => view.GreetingShown == "Hello.");
            }
        }

        [Fact]
        public async Task ARegisterTheFragmentDoesNotReadDoesNotRenderAgain()
        {
            await using (var host = await RenderHost.Start())
            {
                var person = new Person();
                var extra = new Register<string>("hidden");
                var view = new GreetingView { Person = person, Extra = extra, Scheduler = host.Scheduler };
                await host.Render(view);
                // The host render records the reads. The reaction's own first run is queued
                // and renders once more. Wait for that before checking that an unread
                // register does not render again.
                await host.WaitUntil(() => view.Renders >= 2);
                var seen = view.Renders;

                extra.Value = "shown";
                await Task.Delay(200);
                Assert.Equal(seen, view.Renders);

                view.ShowExtra = true;
                await host.Renderer.Dispatcher.InvokeAsync(view.RequestRender);
                await host.WaitUntil(() => view.Renders > seen);
                var afterBranch = view.Renders;
                extra.Value = "again";
                await host.WaitUntil(() => view.Renders > afterBranch);
                Assert.Equal("again", view.ExtraShown);
            }
        }

        public sealed class GreetingView : ComponentBase
        {
            [Parameter] public Person Person { get; set; }
            [Parameter] public Register<string> Extra { get; set; }
            [Parameter] public bool ShowExtra { get; set; }

            public string GreetingShown;
            public string ExtraShown;
            public int Renders;

            public void RequestRender()
            {
                StateHasChanged();
            }

            [Inject] public BlazorScheduler Scheduler { get; set; }

            protected override void OnInitialized()
            {
                Scheduler.EnsureAttached();
                Person.Use(Scheduler);
            }

            protected override void BuildRenderTree(RenderTreeBuilder builder)
            {
                builder.OpenComponent<Observe>(0);
                builder.AddAttribute(1, nameof(Observe.ChildContent), (RenderFragment)RenderInside);
                builder.CloseComponent();
            }

            void RenderInside(RenderTreeBuilder builder)
            {
                Renders++;
                GreetingShown = Person.Greeting.Value;
                if (ShowExtra && Extra != null)
                    ExtraShown = Extra.Value;
                builder.AddMarkupContent(0, GreetingShown);
            }
        }

        sealed class RenderHost : IAsyncDisposable, IServiceProvider
        {
            public TestRenderer Renderer;
            public BlazorScheduler Scheduler;
            public Exception Failure;

            public static async Task<RenderHost> Start()
            {
                var host = new RenderHost();
                Reactive.UnhandledException += host.OnUnhandled;
                host.Renderer = new TestRenderer(host);
                await host.Renderer.Dispatcher.InvokeAsync(() =>
                {
                    host.Scheduler = new BlazorScheduler();
                    host.Scheduler.EnsureAttached();
                });
                return host;
            }

            void OnUnhandled(Exception exception)
            {
                Failure = exception;
            }

            public Task Render(GreetingView view)
            {
                return Renderer.Dispatcher.InvokeAsync(async () =>
                {
                    var id = Renderer.Assign(view);
                    await Renderer.Show(id);
                });
            }

            public async Task WaitUntil(Func<bool> done)
            {
                var start = Environment.TickCount64;
                while (!done())
                {
                    if (Failure != null)
                        throw new Exception("render failed", Failure);
                    if (Environment.TickCount64 - start > 3000)
                        throw new TimeoutException("The component did not update.");
                    await Task.Delay(10);
                }
            }

            public object GetService(Type serviceType)
            {
                if (serviceType == typeof(BlazorScheduler))
                    return Scheduler;
                if (serviceType == typeof(IServiceProvider))
                    return this;
                return null;
            }

            public async ValueTask DisposeAsync()
            {
                Reactive.UnhandledException -= OnUnhandled;
                if (Scheduler == null)
                    return;
                await Renderer.Dispatcher.InvokeAsync(() => Scheduler.Dispose());
            }
        }

        sealed class TestRenderer : Renderer
        {
            readonly RenderHost _host;

            public TestRenderer(RenderHost host)
                : base(host, NullLoggerFactory.Instance)
            {
                _host = host;
            }

            public override Dispatcher Dispatcher { get; } = Dispatcher.CreateDefault();

            public int Assign(IComponent component)
            {
                return AssignRootComponentId(component);
            }

            public Task Show(int componentId)
            {
                return RenderRootComponentAsync(componentId, ParameterView.Empty);
            }

            protected override void HandleException(Exception exception)
            {
                _host.Failure = exception;
            }

            protected override Task UpdateDisplayAsync(in RenderBatch renderBatch)
            {
                return Task.CompletedTask;
            }
        }
    }
}
