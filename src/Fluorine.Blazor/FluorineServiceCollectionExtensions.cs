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
        /// Adds one <see cref="PuddleScheduler"/> as a singleton, created when it is first resolved.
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
            return services.AddSingleton(_ => PuddleScheduler.CreateNew("blazor"));
        }
    }
}
