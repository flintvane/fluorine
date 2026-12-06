using System;
using System.Collections.Generic;
using System.Reflection;
using System.Globalization;
using System.Windows.Data;

namespace Fluorine
{
    /// <summary>
    /// A WPF <see cref="IValueConverter"/> that turns a reactive set or dictionary into an
    /// <c>ObservableCollection</c> a <c>ListBox</c> or <c>ItemsControl</c> can bind to, and keeps that
    /// collection in step with the source.
    /// </summary>
    /// <remarks>
    /// <para>It lives in <c>Fluorine.Wpf</c>; the namespace is <c>Fluorine</c> and the XAML mapping uses
    /// <c>assembly=Fluorine.Wpf</c>. Declare it once in the resources and bind the reactive collection itself,
    /// as a get-only property. It accepts <see cref="ReactiveHashedSet{T}"/>, <see cref="ReactiveSortedSet{T}"/>,
    /// <see cref="ReactiveHashedDictionary{TKey, TValue}"/> and <see cref="ReactiveSortedDictionary{TKey, TValue}"/>;
    /// any other type throws <see cref="InvalidOperationException"/>.</para>
    /// <para>The collection is built on the thread that runs <c>Convert</c>, which for a binding is the
    /// dispatcher thread, and creates its own reactor there. Only that reaction writes to it, so an outside
    /// <c>Add</c> or <c>Clear</c> on the collection throws <see cref="InvalidOperationException"/>. The reaction
    /// starts when the first <c>CollectionChanged</c> handler attaches and stops when the last one leaves; each
    /// run applies the net changes since the previous run. Hashed collections have no order: an added item is
    /// appended and a removed item is replaced by the last one. Sorted collections keep their comparer order.</para>
    /// <para>For a dictionary, the <c>ConverterParameter</c> selects keys, values or pairs; see
    /// <see cref="DictionaryViewMode"/>. Each call to <c>Convert</c> builds a new collection.</para>
    /// </remarks>
    /// <example>
    /// <code>
    /// &lt;Window xmlns:fluorine="clr-namespace:Fluorine;assembly=Fluorine.Wpf"&gt;
    ///     &lt;Window.Resources&gt;
    ///         &lt;fluorine:ObservableCollectionConverter x:Key="ToObservableCollection"/&gt;
    ///     &lt;/Window.Resources&gt;
    ///     &lt;ListBox ItemsSource="{Binding Tags, Converter={StaticResource ToObservableCollection}}"/&gt;
    /// &lt;/Window&gt;
    /// </code>
    /// </example>
    public class ObservableCollectionConverter : IValueConverter
    {
        /// <summary>
        /// Builds the observable collection for a reactive set or dictionary. WPF calls it when the binding
        /// is evaluated.
        /// </summary>
        /// <remarks>
        /// A null <paramref name="value"/> gives null. The type is taken from the runtime type of
        /// <paramref name="value"/>. For a set, <paramref name="parameter"/> is ignored; for a dictionary it
        /// is a <see cref="DictionaryViewMode"/> or its name, compared without regard to case, and null means
        /// <see cref="DictionaryViewMode.Pairs"/>. <paramref name="targetType"/> and <paramref name="culture"/>
        /// are not used. Call it on the thread that should own the collection, normally the dispatcher thread.
        /// </remarks>
        /// <param name="value">A <see cref="ReactiveHashedSet{T}"/>, <see cref="ReactiveSortedSet{T}"/>,
        /// <see cref="ReactiveHashedDictionary{TKey, TValue}"/> or <see cref="ReactiveSortedDictionary{TKey, TValue}"/>,
        /// or null.</param>
        /// <param name="targetType">Not used.</param>
        /// <param name="parameter">For a dictionary, the <see cref="DictionaryViewMode"/> or its name; otherwise ignored.</param>
        /// <param name="culture">Not used.</param>
        /// <returns>An <c>ObservableReactiveSet</c>, <c>ObservableReactiveSortedSet</c>,
        /// <c>ObservableReactiveDictionary</c> or <c>ObservableReactiveSortedDictionary</c> view that follows the source,
        /// or null when <paramref name="value"/> is null.</returns>
        /// <exception cref="InvalidOperationException"><paramref name="value"/> is not one of the supported reactive
        /// sets or dictionaries.</exception>
        /// <exception cref="ArgumentException">For a dictionary, <paramref name="parameter"/> is a string that does not
        /// name a <see cref="DictionaryViewMode"/>.</exception>
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value == null) return null;
            var type = value.GetType();
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ReactiveHashedSet<>))
            {
                Type t = type.GetGenericArguments()[0];
                Type properType = typeof(ObservableReactiveSet<>).MakeGenericType(t);
                return Activator.CreateInstance(properType, value);
            }
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ReactiveSortedSet<>))
            {
                Type t = type.GetGenericArguments()[0];
                Type properType = typeof(ObservableReactiveSortedSet<>).MakeGenericType(t);
                return Activator.CreateInstance(properType, value);
            }
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ReactiveHashedDictionary<,>))
                return CreateGeneric(nameof(ForDictionary), type, value, parameter);
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ReactiveSortedDictionary<,>))
                return CreateGeneric(nameof(ForSortedDictionary), type, value, parameter);
            throw new InvalidOperationException($"Cannot cast {type} to an observable collection");
        }

        // A dictionary view shows pairs unless the ConverterParameter says Keys or
        // Values, given as a DictionaryViewMode or as its name.
        static DictionaryViewMode Mode(object parameter) => parameter switch
        {
            null => DictionaryViewMode.Pairs,
            DictionaryViewMode mode => mode,
            _ => (DictionaryViewMode)Enum.Parse(typeof(DictionaryViewMode), parameter.ToString(), true)
        };

        static object CreateGeneric(string factory, Type type, object value, object parameter) =>
            typeof(ObservableCollectionConverter)
                .GetMethod(factory, BindingFlags.NonPublic | BindingFlags.Static)
                .MakeGenericMethod(type.GetGenericArguments())
                .Invoke(null, [value, Mode(parameter)]);

        static object ForDictionary<TKey, TValue>(ReactiveHashedDictionary<TKey, TValue> dictionary, DictionaryViewMode mode) => mode switch
        {
            DictionaryViewMode.Keys => new ObservableReactiveDictionary<TKey, TValue, TKey>(dictionary, (k, _) => k, false),
            DictionaryViewMode.Values => new ObservableReactiveDictionary<TKey, TValue, TValue>(dictionary, (_, v) => v, true),
            _ => new ObservableReactiveDictionary<TKey, TValue, KeyValuePair<TKey, TValue>>(dictionary, (k, v) => new KeyValuePair<TKey, TValue>(k, v), true)
        };

        static object ForSortedDictionary<TKey, TValue>(ReactiveSortedDictionary<TKey, TValue> dictionary, DictionaryViewMode mode) => mode switch
        {
            DictionaryViewMode.Keys => new ObservableReactiveSortedDictionary<TKey, TValue, TKey>(dictionary, (k, _) => k, false),
            DictionaryViewMode.Values => new ObservableReactiveSortedDictionary<TKey, TValue, TValue>(dictionary, (_, v) => v, true),
            _ => new ObservableReactiveSortedDictionary<TKey, TValue, KeyValuePair<TKey, TValue>>(dictionary, (k, v) => new KeyValuePair<TKey, TValue>(k, v), true)
        };

        /// <summary>
        /// Always throws: the collection is a view of the reactive source and cannot be turned back into one.
        /// </summary>
        /// <remarks>
        /// Use the converter on one-way bindings, which is what <c>ItemsSource</c> is.
        /// Change the source through its own <c>Add</c>, <c>Remove</c> and <c>SetValue</c> methods.
        /// </remarks>
        /// <param name="value">Not used.</param>
        /// <param name="targetType">Not used.</param>
        /// <param name="parameter">Not used.</param>
        /// <param name="culture">Not used.</param>
        /// <returns>Nothing; the method always throws.</returns>
        /// <exception cref="InvalidOperationException">Always.</exception>
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new InvalidOperationException("Cannot convert back to a reactive collection");
        }
    }
}