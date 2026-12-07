using System;
using Microsoft.Extensions.DependencyInjection;

namespace Fluorine
{
    /// <summary>
    /// Registers <see cref="BlazorScheduler"/> with dependency injection.
    /// </summary>
    public static class FluorineServiceCollectionExtensions
    {
        /// <summary>
        /// Adds a scoped <see cref="BlazorScheduler"/>: a <see cref="WasmScheduler"/> in the browser
        /// (single-threaded WebAssembly), otherwise a <see cref="BlazorScheduler"/>.
        /// </summary>
        /// <remarks>
        /// <para>Scoped matches both interactive hosts. On Interactive Server a scope is one circuit, so each
        /// circuit has its own scheduler. On Interactive WebAssembly the application scope is the scope the
        /// components use. The scheduler attaches when a component first resolves it on the renderer
        /// synchronisation context, not when the host is built.</para>
        /// <para>Disposing the scope shuts that scheduler down. <see cref="Reactive.Shutdown"/> shuts every
        /// scheduler in the process down, including schedulers of other circuits.</para>
        /// </remarks>
        /// <param name="services">The service collection of the host.</param>
        /// <returns><paramref name="services"/>, so calls can be chained.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="services"/> is null.</exception>
        /// <example>
        /// <code>
        /// builder.Services.AddFluorine();
        /// </code>
        /// </example>
        public static IServiceCollection AddFluorine(this IServiceCollection services)
        {
            if (services == null)
                throw new ArgumentNullException(nameof(services));
            // Single-threaded WebAssembly has no synchronisation context. WasmScheduler is bound to the
            // browser thread and posts through the thread pool instead.
            if (OperatingSystem.IsBrowser())
                services.AddScoped<BlazorScheduler, WasmScheduler>();
            else
                services.AddScoped<BlazorScheduler>();
            return services;
        }
    }
}
