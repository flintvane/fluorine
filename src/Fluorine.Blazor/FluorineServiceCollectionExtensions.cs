using System;
using Microsoft.Extensions.DependencyInjection;

namespace Fluorine
{
    /// <summary>
    /// Registers the scheduler that <see cref="AutoRender"/> and your own components use.
    /// </summary>
    public static class FluorineServiceCollectionExtensions
    {
        /// <summary>
        /// Adds one <see cref="PuddleScheduler"/> as a singleton, created when it is first resolved. For WebAssembly.
        /// </summary>
        /// <remarks>
        /// Components run outside the scheduler's items, so <see cref="Scheduler.Current"/> is null there. Inject
        /// <see cref="PuddleScheduler"/> and pass it to <c>new Reactor(scheduler)</c>.
        /// </remarks>
        /// <param name="services">The service collection of the host.</param>
        /// <returns><paramref name="services"/>, so calls can be chained.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="services"/> is null.</exception>
        public static IServiceCollection AddFluorine(this IServiceCollection services)
        {
            if (services == null)
                throw new ArgumentNullException(nameof(services));
            services.AddSingleton(_ => PuddleScheduler.CreateNew("blazor"));
            services.AddSingleton<IRenderScheduler>(sp => sp.GetRequiredService<PuddleScheduler>());
            return services;
        }

        /// <summary>
        /// Adds one scheduler per circuit, for Interactive Server. Inject it as <see cref="Scheduler"/>. It runs its
        /// items on the circuit's dispatcher and shuts down when the circuit ends.
        /// </summary>
        /// <remarks>
        /// It is created when a component first injects it (directly or through a scoped service), because it needs
        /// the circuit's dispatcher. Prerendering is not supported.
        /// </remarks>
        /// <param name="services">The service collection of the host.</param>
        /// <returns><paramref name="services"/>, so calls can be chained.</returns>
        public static IServiceCollection AddFluorineServer(this IServiceCollection services)
        {
            if (services == null)
                throw new ArgumentNullException(nameof(services));
            services.AddScoped(_ => new CircuitScheduler());
            services.AddScoped<Scheduler>(sp => sp.GetRequiredService<CircuitScheduler>());
            services.AddScoped<IRenderScheduler>(sp => sp.GetRequiredService<CircuitScheduler>());
            return services;
        }
    }
}
