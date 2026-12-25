using System;

// Marks a partial property. The source generator writes a Register<T> for it
// and the get/set accessors, and marks that property [AutoNotify].
// Also marks a parameterless void method. AutoNotify adds each such method
// on the instance as a reaction on its reactor.
/// <summary>
/// Marks a member that Fluorine turns into reactive code: a partial property that gets a generated
/// register, or a method that becomes a reaction.
/// </summary>
/// <remarks>
/// <para>On a partial property, the source generator writes a <see cref="Register{T}"/> and the get and set
/// accessors, and marks the property <see cref="AutoNotifyAttribute"/>.</para>
/// <para>On a parameterless void instance method, <see cref="Reactor.AddReactiveMethods"/> adds the method
/// as a reaction. <see cref="AutoNotify"/> does this for itself in its constructor.</para>
/// </remarks>
/// <example>
/// <code>
/// public partial class Person : AutoNotify
/// {
///     [Reactive] public partial string Title { get; set; }
///     [Reactive] void LogTitle() =&gt; Console.WriteLine(Title);
/// }
/// </code>
/// </example>
///
namespace Fluorine
{
    [JetBrains.Annotations.MeansImplicitUse]
    [AttributeUsage(AttributeTargets.Property | AttributeTargets.Method, Inherited = false)]
    public sealed class ReactiveAttribute : Attribute
    {
    }
}

namespace JetBrains.Annotations
{
    [AttributeUsage(AttributeTargets.Class, Inherited = false)]
    internal sealed class MeansImplicitUseAttribute : Attribute
    {
    }
}