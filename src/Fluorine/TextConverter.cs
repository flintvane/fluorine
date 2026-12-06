using System;
using System.Globalization;

namespace Fluorine
{
    /// <summary>
    /// Parses control text into a value, in the shape of the .NET <c>TryParse</c> methods. Used by
    /// <see cref="TextConverter{T}"/>.
    /// </summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <param name="text">The text to parse.</param>
    /// <param name="value">The parsed value, when the method returns true.</param>
    /// <returns>True when <paramref name="text"/> is a value; false for text that is not a value yet, such as "" or "1-".</returns>
    public delegate bool TryParseText<T>(string text, out T value);

    // Formats a model value as control text, and parses that text back.
    // TryParse returns false for text that is not a value yet, such as "" or "1-".
    // BindText then leaves the model unchanged, so a half-typed number stays on screen.
    /// <summary>
    /// Formats a model value as control text and parses that text back. A two-way text binding uses it to
    /// show the value and to write what the user types.
    /// </summary>
    /// <remarks>
    /// When <see cref="TryParse"/> returns false, the binding leaves the model unchanged, so text that is not a
    /// value yet stays on screen. <see cref="TextConverters"/> provides stock converters.
    /// </remarks>
    /// <typeparam name="T">The model value type.</typeparam>
    /// <example>
    /// <code>
    /// var percent = new TextConverter&lt;int&gt;(
    ///     value =&gt; value + " %",
    ///     (string text, out int value) =&gt; int.TryParse(text.TrimEnd(' ', '%'), out value));
    /// </code>
    /// </example>
    public sealed class TextConverter<T>
    {
        readonly Func<T, string> _format;
        readonly TryParseText<T> _tryParse;

        /// <summary>
        /// Creates a converter from a format function and a parse function.
        /// </summary>
        /// <param name="format">Turns a value into the text the control shows.</param>
        /// <param name="tryParse">Turns control text back into a value, or returns false.</param>
        /// <exception cref="ReactiveException"><paramref name="format"/> or <paramref name="tryParse"/> is null.</exception>
        public TextConverter(Func<T, string> format, TryParseText<T> tryParse)
        {
            if (format == null)
                throw new ReactiveException("A text converter requires a format function.");
            if (tryParse == null)
                throw new ReactiveException("A text converter requires a parse function.");
            _format = format;
            _tryParse = tryParse;
        }

        /// <summary>
        /// Turns <paramref name="value"/> into the text a control shows.
        /// </summary>
        /// <param name="value">The model value.</param>
        /// <returns>The text for the control.</returns>
        public string Format(T value)
        {
            return _format(value);
        }

        /// <summary>
        /// Turns control text back into a value.
        /// </summary>
        /// <param name="text">The text the user typed.</param>
        /// <param name="value">The parsed value, when the method returns true.</param>
        /// <returns>True when <paramref name="text"/> is a value; false when the model should stay as it is.</returns>
        public bool TryParse(string text, out T value)
        {
            return _tryParse(text, out value);
        }
    }

    // Stock converters for BindText. The properties read CultureInfo.CurrentCulture
    // on each call. The *In methods pin a provider, which is what tests use.
    /// <summary>
    /// Stock <see cref="TextConverter{T}"/> instances for strings, booleans and the numeric types.
    /// </summary>
    /// <remarks>
    /// The properties read <see cref="System.Globalization.CultureInfo.CurrentCulture"/> each time they format or
    /// parse. The <c>…In</c> methods pin an <see cref="IFormatProvider"/>, which keeps tests independent of the
    /// machine's culture.
    /// </remarks>
    /// <example>
    /// <code>
    /// forms.BindText(ageBox, () =&gt; person.Age, value =&gt; person.Age = value, TextConverters.Int32);
    /// var invariant = TextConverters.DoubleIn(CultureInfo.InvariantCulture);
    /// </code>
    /// </example>
    public static class TextConverters
    {
        delegate bool TryNumber<T>(string text, NumberStyles styles, IFormatProvider provider, out T value);

        /// <summary>Shows a string as it is, and null as empty text. Every text parses.</summary>
        public static TextConverter<string> String { get; } = new(
            value => value ?? "",
            ParseString);

        /// <summary>Formats with <see cref="bool.ToString()"/> and parses with <see cref="bool.TryParse(string, out bool)"/>.</summary>
        public static TextConverter<bool> Boolean { get; } = new(
            value => value.ToString(),
            ParseBoolean);

        /// <summary>Formats and parses a <see cref="byte"/> in the current culture, as an integer.</summary>
        public static TextConverter<byte> Byte { get; } = Live<byte>(
            (value, provider) => value.ToString(provider), byte.TryParse, NumberStyles.Integer);

        /// <summary>Formats and parses an <see cref="sbyte"/> in the current culture, as an integer.</summary>
        public static TextConverter<sbyte> SByte { get; } = Live<sbyte>(
            (value, provider) => value.ToString(provider), sbyte.TryParse, NumberStyles.Integer);

        /// <summary>Formats and parses a <see cref="short"/> in the current culture, as an integer.</summary>
        public static TextConverter<short> Int16 { get; } = Live<short>(
            (value, provider) => value.ToString(provider), short.TryParse, NumberStyles.Integer);

        /// <summary>Formats and parses a <see cref="ushort"/> in the current culture, as an integer.</summary>
        public static TextConverter<ushort> UInt16 { get; } = Live<ushort>(
            (value, provider) => value.ToString(provider), ushort.TryParse, NumberStyles.Integer);

        /// <summary>Formats and parses an <see cref="int"/> in the current culture, as an integer.</summary>
        public static TextConverter<int> Int32 { get; } = Live<int>(
            (value, provider) => value.ToString(provider), int.TryParse, NumberStyles.Integer);

        /// <summary>Formats and parses a <see cref="uint"/> in the current culture, as an integer.</summary>
        public static TextConverter<uint> UInt32 { get; } = Live<uint>(
            (value, provider) => value.ToString(provider), uint.TryParse, NumberStyles.Integer);

        /// <summary>Formats and parses a <see cref="long"/> in the current culture, as an integer.</summary>
        public static TextConverter<long> Int64 { get; } = Live<long>(
            (value, provider) => value.ToString(provider), long.TryParse, NumberStyles.Integer);

        /// <summary>Formats and parses a <see cref="ulong"/> in the current culture, as an integer.</summary>
        public static TextConverter<ulong> UInt64 { get; } = Live<ulong>(
            (value, provider) => value.ToString(provider), ulong.TryParse, NumberStyles.Integer);

        /// <summary>Formats and parses a <see cref="float"/> in the current culture, as a floating-point number.</summary>
        public static TextConverter<float> Single { get; } = Live<float>(
            (value, provider) => value.ToString(provider), float.TryParse, NumberStyles.Float);

        /// <summary>Formats and parses a <see cref="double"/> in the current culture, as a floating-point number.</summary>
        public static TextConverter<double> Double { get; } = Live<double>(
            (value, provider) => value.ToString(provider), double.TryParse, NumberStyles.Float);

        /// <summary>Formats and parses a <see cref="decimal"/> in the current culture, as a number.</summary>
        public static TextConverter<decimal> Decimal { get; } = Live<decimal>(
            (value, provider) => value.ToString(provider), decimal.TryParse, NumberStyles.Number);

        /// <summary>Formats and parses a <see cref="byte"/> with a fixed <paramref name="provider"/>, like <see cref="Byte"/> without the current culture.</summary>
        /// <param name="provider">The culture or format provider to use, for example <see cref="System.Globalization.CultureInfo.InvariantCulture"/>.</param>
        /// <returns>A converter that always uses <paramref name="provider"/>.</returns>
        /// <exception cref="ReactiveException"><paramref name="provider"/> is null.</exception>
        public static TextConverter<byte> ByteIn(IFormatProvider provider)
        {
            return Fixed<byte>(provider, NumberStyles.Integer, (value, format) => value.ToString(format), byte.TryParse);
        }

        /// <summary>Formats and parses a <see cref="sbyte"/> with a fixed <paramref name="provider"/>, like <see cref="SByte"/> without the current culture.</summary>
        /// <param name="provider">The culture or format provider to use, for example <see cref="System.Globalization.CultureInfo.InvariantCulture"/>.</param>
        /// <returns>A converter that always uses <paramref name="provider"/>.</returns>
        /// <exception cref="ReactiveException"><paramref name="provider"/> is null.</exception>
        public static TextConverter<sbyte> SByteIn(IFormatProvider provider)
        {
            return Fixed<sbyte>(provider, NumberStyles.Integer, (value, format) => value.ToString(format), sbyte.TryParse);
        }

        /// <summary>Formats and parses a <see cref="short"/> with a fixed <paramref name="provider"/>, like <see cref="Int16"/> without the current culture.</summary>
        /// <param name="provider">The culture or format provider to use, for example <see cref="System.Globalization.CultureInfo.InvariantCulture"/>.</param>
        /// <returns>A converter that always uses <paramref name="provider"/>.</returns>
        /// <exception cref="ReactiveException"><paramref name="provider"/> is null.</exception>
        public static TextConverter<short> Int16In(IFormatProvider provider)
        {
            return Fixed<short>(provider, NumberStyles.Integer, (value, format) => value.ToString(format), short.TryParse);
        }

        /// <summary>Formats and parses a <see cref="ushort"/> with a fixed <paramref name="provider"/>, like <see cref="UInt16"/> without the current culture.</summary>
        /// <param name="provider">The culture or format provider to use, for example <see cref="System.Globalization.CultureInfo.InvariantCulture"/>.</param>
        /// <returns>A converter that always uses <paramref name="provider"/>.</returns>
        /// <exception cref="ReactiveException"><paramref name="provider"/> is null.</exception>
        public static TextConverter<ushort> UInt16In(IFormatProvider provider)
        {
            return Fixed<ushort>(provider, NumberStyles.Integer, (value, format) => value.ToString(format), ushort.TryParse);
        }

        /// <summary>Formats and parses a <see cref="int"/> with a fixed <paramref name="provider"/>, like <see cref="Int32"/> without the current culture.</summary>
        /// <param name="provider">The culture or format provider to use, for example <see cref="System.Globalization.CultureInfo.InvariantCulture"/>.</param>
        /// <returns>A converter that always uses <paramref name="provider"/>.</returns>
        /// <exception cref="ReactiveException"><paramref name="provider"/> is null.</exception>
        public static TextConverter<int> Int32In(IFormatProvider provider)
        {
            return Fixed<int>(provider, NumberStyles.Integer, (value, format) => value.ToString(format), int.TryParse);
        }

        /// <summary>Formats and parses a <see cref="uint"/> with a fixed <paramref name="provider"/>, like <see cref="UInt32"/> without the current culture.</summary>
        /// <param name="provider">The culture or format provider to use, for example <see cref="System.Globalization.CultureInfo.InvariantCulture"/>.</param>
        /// <returns>A converter that always uses <paramref name="provider"/>.</returns>
        /// <exception cref="ReactiveException"><paramref name="provider"/> is null.</exception>
        public static TextConverter<uint> UInt32In(IFormatProvider provider)
        {
            return Fixed<uint>(provider, NumberStyles.Integer, (value, format) => value.ToString(format), uint.TryParse);
        }

        /// <summary>Formats and parses a <see cref="long"/> with a fixed <paramref name="provider"/>, like <see cref="Int64"/> without the current culture.</summary>
        /// <param name="provider">The culture or format provider to use, for example <see cref="System.Globalization.CultureInfo.InvariantCulture"/>.</param>
        /// <returns>A converter that always uses <paramref name="provider"/>.</returns>
        /// <exception cref="ReactiveException"><paramref name="provider"/> is null.</exception>
        public static TextConverter<long> Int64In(IFormatProvider provider)
        {
            return Fixed<long>(provider, NumberStyles.Integer, (value, format) => value.ToString(format), long.TryParse);
        }

        /// <summary>Formats and parses a <see cref="ulong"/> with a fixed <paramref name="provider"/>, like <see cref="UInt64"/> without the current culture.</summary>
        /// <param name="provider">The culture or format provider to use, for example <see cref="System.Globalization.CultureInfo.InvariantCulture"/>.</param>
        /// <returns>A converter that always uses <paramref name="provider"/>.</returns>
        /// <exception cref="ReactiveException"><paramref name="provider"/> is null.</exception>
        public static TextConverter<ulong> UInt64In(IFormatProvider provider)
        {
            return Fixed<ulong>(provider, NumberStyles.Integer, (value, format) => value.ToString(format), ulong.TryParse);
        }

        /// <summary>Formats and parses a <see cref="float"/> with a fixed <paramref name="provider"/>, like <see cref="Single"/> without the current culture.</summary>
        /// <param name="provider">The culture or format provider to use, for example <see cref="System.Globalization.CultureInfo.InvariantCulture"/>.</param>
        /// <returns>A converter that always uses <paramref name="provider"/>.</returns>
        /// <exception cref="ReactiveException"><paramref name="provider"/> is null.</exception>
        public static TextConverter<float> SingleIn(IFormatProvider provider)
        {
            return Fixed<float>(provider, NumberStyles.Float, (value, format) => value.ToString(format), float.TryParse);
        }

        /// <summary>Formats and parses a <see cref="double"/> with a fixed <paramref name="provider"/>, like <see cref="Double"/> without the current culture.</summary>
        /// <param name="provider">The culture or format provider to use, for example <see cref="System.Globalization.CultureInfo.InvariantCulture"/>.</param>
        /// <returns>A converter that always uses <paramref name="provider"/>.</returns>
        /// <exception cref="ReactiveException"><paramref name="provider"/> is null.</exception>
        public static TextConverter<double> DoubleIn(IFormatProvider provider)
        {
            return Fixed<double>(provider, NumberStyles.Float, (value, format) => value.ToString(format), double.TryParse);
        }

        /// <summary>Formats and parses a <see cref="decimal"/> with a fixed <paramref name="provider"/>, like <see cref="Decimal"/> without the current culture.</summary>
        /// <param name="provider">The culture or format provider to use, for example <see cref="System.Globalization.CultureInfo.InvariantCulture"/>.</param>
        /// <returns>A converter that always uses <paramref name="provider"/>.</returns>
        /// <exception cref="ReactiveException"><paramref name="provider"/> is null.</exception>
        public static TextConverter<decimal> DecimalIn(IFormatProvider provider)
        {
            return Fixed<decimal>(provider, NumberStyles.Number, (value, format) => value.ToString(format), decimal.TryParse);
        }

        static bool ParseString(string text, out string value)
        {
            value = text ?? "";
            return true;
        }

        static bool ParseBoolean(string text, out bool value)
        {
            return bool.TryParse(text, out value);
        }

        // CurrentCulture is read when the text is formatted or parsed, not when the converter is created.
        static TextConverter<T> Live<T>(Func<T, IFormatProvider, string> format, TryNumber<T> parse, NumberStyles styles)
        {
            return new TextConverter<T>(
                value => format(value, CultureInfo.CurrentCulture),
                Parse);

            bool Parse(string text, out T value)
            {
                return parse(text, styles, CultureInfo.CurrentCulture, out value);
            }
        }

        static TextConverter<T> Fixed<T>(
            IFormatProvider provider,
            NumberStyles styles,
            Func<T, IFormatProvider, string> format,
            TryNumber<T> parse)
        {
            if (provider == null)
                throw new ReactiveException("A text converter requires a format provider.");
            return new TextConverter<T>(
                value => format(value, provider),
                Parse);

            bool Parse(string text, out T value)
            {
                return parse(text, styles, provider, out value);
            }
        }
    }
}
