using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading;

namespace Fluorine
{
    /// <summary>
    /// Marks a property of an <see cref="AutoNotify"/> class whose changes WPF should hear through
    /// <see cref="AutoNotify.PropertyChanged"/>.
    /// </summary>
    /// <remarks>
    /// A marked property stays marked in derived classes, including overrides. A property declared with
    /// <c>new</c> hides it and is marked only if it carries the attribute itself. See semantics-cs.md 11.2.
    /// </remarks>
    [AttributeUsage(AttributeTargets.Property)]
    public sealed class AutoNotifyAttribute : Attribute
    {
    }

    /// <summary>
    /// A model base class for WPF: it raises <see cref="PropertyChanged"/> when the getter of a property marked
    /// <see cref="AutoNotifyAttribute"/> starts returning a different value. The getters read registers as usual.
    /// </summary>
    /// <remarks>
    /// <para>The object is its own <see cref="Reactor"/>, on the scheduler of the thread that constructs it, so
    /// <see cref="Reactor.Add(Action)"/>, <see cref="Reactor.Computed{T}"/> and <see cref="Reactor.Dispose"/>
    /// work on it. For every marked property one reaction reads the getter, and <see cref="PropertyChanged"/>
    /// is raised on the thread of that scheduler. Construct the model on the dispatcher thread, after that
    /// thread has a scheduler, so WPF hears the events there.</para>
    /// <para>The property reactions are created when the first handler attaches to
    /// <see cref="PropertyChanged"/>, so objects nobody binds to cost no reactions. Methods marked
    /// <see cref="ReactiveAttribute"/> become reactions in the constructor. The scheduler does not keep the
    /// object alive, so once nothing references it, it can be collected without being disposed, even if a
    /// marked method has a side effect such as logging. Keep a reference to objects that must keep working.
    /// <see cref="Reactor.Dispose"/> is how to stop notifications early. See semantics-cs.md 11.1–11.6.</para>
    /// </remarks>
    /// <example>
    /// <code>
    /// public class Person : AutoNotify
    /// {
    ///     readonly Register&lt;string&gt; _first = new("Ada");
    ///     readonly Register&lt;string&gt; _last = new("Lovelace");
    ///
    ///     [AutoNotify] public string FirstName { get =&gt; _first.Value; set =&gt; _first.Value = value; }
    ///     [AutoNotify] public string LastName { get =&gt; _last.Value; set =&gt; _last.Value = value; }
    ///     [AutoNotify] public string FullName =&gt; FirstName + " " + LastName;
    /// }
    /// </code>
    /// </example>
    public class AutoNotify : Reactor, INotifyPropertyChanged
    {
        static readonly Dictionary<MethodInfo, Func<object, object>> Getters = new();

        PropertyChangedEventHandler _propertyChanged;
        int _wired;

        // Method reactions are armed here. Their first run is queued, so it happens
        // after the derived constructor. Property reactions stay lazy until
        // PropertyChanged has a subscriber (9.4).
        /// <summary>
        /// Creates the object as a reactor on <see cref="Scheduler.Current"/>, and adds its methods marked
        /// <see cref="ReactiveAttribute"/> as reactions.
        /// </summary>
        /// <remarks>
        /// The first runs are queued, so they happen after the constructor of the derived class has finished.
        /// The scheduler does not keep the object alive, so it can be collected without being disposed, even
        /// if a method marked <see cref="ReactiveAttribute"/> has a side effect such as logging. Keep a
        /// reference to objects that must keep working.
        /// See semantics-cs.md 11.1 and 11.4.
        /// </remarks>
        /// <exception cref="ReactiveException">The calling thread has no scheduler.</exception>
        public AutoNotify() : base(keepAlive: false)
        {
            AddReactiveMethods(this);
        }

        /// <summary>
        /// Raised with the property name when the getter of a marked property returns a value that differs from
        /// the last one, by <see cref="object.Equals(object, object)"/>.
        /// </summary>
        /// <remarks>
        /// It is raised on the thread of the object's scheduler. The value a getter has when observation begins
        /// raises no event; a change after a handler attaches is always notified. See semantics-cs.md 11.3 and 11.4.
        /// </remarks>
        public event PropertyChangedEventHandler PropertyChanged
        {
            add
            {
                lock (this)
                    _propertyChanged += value;
                Wire();
            }
            remove
            {
                lock (this)
                    _propertyChanged -= value;
            }
        }

        // 9.4: the reactions exist only once something listens.
        void Wire()
        {
            if (Interlocked.CompareExchange(ref _wired, 1, 0) != 0)
                return;

            var seen = new HashSet<string>();
            for (var type = GetType(); type != null && type != typeof(AutoNotify); type = type.BaseType)
            {
                var properties = type.GetProperties(
                    BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                foreach (var property in properties)
                {
                    if (property.GetIndexParameters().Length != 0)
                        continue;
                    if (!seen.Add(property.Name))
                        continue;
                    var method = property.GetGetMethod(true);
                    if (method == null || !IsMarked(property))
                        continue;
                    Arm(property.Name, CachedGetter(method));
                }
            }
        }

        // GetCustomAttributes does not walk an override back to the attribute on the base property.
        static bool IsMarked(PropertyInfo property)
        {
            var getter = property.GetGetMethod(true);
            if (getter == null)
                return false;
            var slot = getter.GetBaseDefinition();
            for (var type = property.DeclaringType; type != null && type != typeof(AutoNotify); type = type.BaseType)
            {
                var declared = DeclaredProperty(type, property.Name);
                if (declared == null)
                    continue;
                var declaredGetter = declared.GetGetMethod(true);
                if (declaredGetter == null || !declaredGetter.GetBaseDefinition().Equals(slot))
                    continue;
                if (declared.GetCustomAttributes(typeof(AutoNotifyAttribute), false).Length != 0)
                    return true;
            }
            return false;
        }

        static PropertyInfo DeclaredProperty(Type type, string name)
        {
            var properties = type.GetProperties(
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            foreach (var candidate in properties)
            {
                if (candidate.Name == name && candidate.GetIndexParameters().Length == 0)
                    return candidate;
            }
            return null;
        }

        void Arm(string name, Func<object, object> read)
        {
            object previous =  read(this);
            Add(name, () =>
            {
                var value = read(this);
                if (Equals(previous, value)) return;
                previous = value;
                PropertyChangedEventHandler handler;
                lock (this)
                    handler = _propertyChanged;
                using(Reaction.Pause())
                    handler?.Invoke(this, new PropertyChangedEventArgs(name));
            });
        }

        static Func<object, object> CachedGetter(MethodInfo method)
        {
            lock (Getters)
            {
                if (Getters.TryGetValue(method, out var getter))
                    return getter;
                getter = CompileGetter(method);
                Getters.Add(method, getter);
                return getter;
            }
        }

        // PropertyInfo.GetValue would wrap a getter exception in TargetInvocationException.
        // A direct call lets it reach the reaction as the getter threw it (cs 7.2, 7.3).
        static Func<object, object> CompileGetter(MethodInfo method)
        {
            var openType = typeof(Func<,>).MakeGenericType(method.DeclaringType, method.ReturnType);
            var open = Delegate.CreateDelegate(openType, method);
            var instance = Expression.Parameter(typeof(object), "instance");
            var call = Expression.Invoke(
                Expression.Constant(open),
                Expression.Convert(instance, method.DeclaringType));
            var body = Expression.Convert(call, typeof(object));
            return Expression.Lambda<Func<object, object>>(body, instance).Compile();
        }
    }
}
