namespace Fluorine;

// What a WPF view of a reactive dictionary shows: its keys, its values, or its
// key-value pairs. Passed as the ConverterParameter of ObservableCollectionConverter.
/// <summary>
/// Chooses what each entry of a reactive dictionary contributes to the collection that
/// <see cref="ObservableCollectionConverter"/> builds for WPF.
/// </summary>
/// <remarks>
/// Pass it as the <c>ConverterParameter</c> of the binding, either as the enum value or as its name
/// (<c>Keys</c>, <c>Values</c>, <c>Pairs</c>; the case is ignored). With no parameter the view shows pairs.
/// It only applies to dictionaries; a set ignores the parameter. See observable-collections.md in the docs.
/// </remarks>
/// <example>
/// <code>
/// &lt;ListBox ItemsSource="{Binding Scores,
///                         Converter={StaticResource ToObservableCollection},
///                         ConverterParameter=Keys}"/&gt;
/// </code>
/// </example>
public enum DictionaryViewMode
{
    /// <summary>
    /// Each item is a <see cref="System.Collections.Generic.KeyValuePair{TKey, TValue}"/>. This is the default view.
    /// A value change updates the item in place.
    /// </summary>
    Pairs,

    /// <summary>
    /// Each item is a key. Adding and removing entries changes the view; a value change leaves it as it is.
    /// </summary>
    Keys,

    /// <summary>
    /// Each item is a value. Adding, removing and replacing values changes the view, and a value change updates
    /// the item in place.
    /// </summary>
    Values
}
