using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Forms;

namespace Fluorine
{
    // Bindings for one WinForms screen. The form creates it on the UI thread,
    // after WinFormsScheduler is attached, and disposes it before the controls.
    //
    // BindText on a Control is one way (a label). BindText on a TextBoxBase
    // with a write function is two-way. BindVisible and BindEnabled are set
    // only: their getters report the parents as well as the control, so reading
    // them back would replace the model's desired value with the effective one.
    /// <summary>
    /// Binds WinForms controls to functions that read, and for text boxes also write, your model. Use it in a
    /// form instead of wiring <c>TextChanged</c> handlers and manual refreshes: each binding is a reaction, so it
    /// updates the control whenever a register its read function touched changes.
    /// </summary>
    /// <remarks>
    /// <para>A <c>FormsReactor</c> is a <see cref="Reactor"/>, so its bindings run on its scheduler, normally the
    /// <see cref="WinFormsScheduler"/> of the UI thread. Create it on the UI thread after the scheduler is attached,
    /// for example in <c>OnLoad</c>, make the <c>Bind*</c> calls on that thread, and dispose it before the controls.
    /// It has only <see cref="FormsReactor()"/> and <see cref="FormsReactor(Scheduler)"/>, so the scheduler keeps
    /// it alive until it is disposed or the scheduler shuts down.
    /// <see cref="BindText(Control, Func{string})"/> on a <c>Control</c> is one way, for a label.
    /// <see cref="BindText(TextBoxBase, Func{string}, Action{string})"/> on a text box with a write function is two-way.
    /// <see cref="BindVisible"/> and <see cref="BindEnabled"/> only set the control: the control getters report the
    /// parents as well, so reading them back would replace the model's desired value with the effective one.</para>
    /// <para>The read function runs while the reaction records, so the binding depends on the registers it reads. The
    /// control is assigned inside a <see cref="Reaction.Pause(Action)"/>, because setting <c>Text</c> runs layout and
    /// <c>TextChanged</c> on the same stack and those side effects must not join the subscriptions. A binding assigns
    /// only when the value it computed differs from the last one it wrote.</para>
    /// <para>When a bound control is disposed first, its binding unhooks its handlers and disposes its reaction.
    /// On a reactor that is already disposed, or whose scheduler has shut down, a <c>Bind*</c> call binds nothing.
    /// The <c>Bind*</c> methods throw <see cref="ArgumentNullException"/> for a null argument.
    /// See semantics-cs.md 2.1–2.24 and 6.1.</para>
    /// </remarks>
    /// <example>
    /// <code>
    /// protected override void OnLoad(EventArgs e)
    /// {
    ///     base.OnLoad(e);
    ///     WinFormsScheduler.AttachToCurrent();
    ///     var forms = new FormsReactor();
    ///     forms.BindText(firstNameBox, () => person.FirstName, value => person.FirstName = value);
    ///     forms.BindText(ageBox, () => person.Age, value => person.Age = value, TextConverters.Int32);
    ///     forms.BindText(statusLabel, () => person.AgeStatus);
    ///     forms.BindVisible(warning, () => person.Age &lt; 1);
    ///     forms.BindEnabled(saveButton, () => person.Age &gt;= 1);
    /// }
    /// </code>
    /// </example>
    public class FormsReactor : Reactor
    {
        readonly List<Action> _unhooks = [];
        int _unhooked;

        /// <summary>
        /// Creates a reactor for one screen on the scheduler of the calling thread, <see cref="Scheduler.Current"/>.
        /// The scheduler keeps it alive until it is disposed or the scheduler shuts down.
        /// </summary>
        /// <remarks>Call it on the UI thread after <see cref="WinFormsScheduler.AttachToCurrent"/>.
        /// See semantics-cs.md 2.2.</remarks>
        /// <exception cref="ReactiveException">The calling thread has no scheduler.</exception>
        public FormsReactor() : base(true)
        {
        }

        /// <inheritdoc />
        public FormsReactor(bool keepAlive): base(keepAlive)
        {
        }
        
        /// <summary>
        /// Creates a reactor for one screen whose bindings run on <paramref name="scheduler"/>.
        /// The scheduler keeps it alive until it is disposed or the scheduler shuts down.
        /// </summary>
        /// <remarks>Pass the scheduler of the thread that owns the controls. See semantics-cs.md 2.3.</remarks>
        /// <param name="scheduler">The scheduler that runs the bindings, normally a <see cref="WinFormsScheduler"/>.</param>
        /// <exception cref="ReactiveException"><paramref name="scheduler"/> is null.</exception>
        public FormsReactor(Scheduler scheduler): base(scheduler)
        {
        }

        /// <summary>
        /// Shows the text that <paramref name="read"/> returns in <paramref name="control"/>, and updates it whenever
        /// a register that <paramref name="read"/> touched changes. One way: use it for a label or any control whose
        /// <c>Text</c> the model sets.
        /// </summary>
        /// <remarks>
        /// The function runs on the scheduler of this reactor while the reaction records. The control is assigned
        /// inside a pause, and only when the text differs from the last one this binding wrote. A null text shows as
        /// an empty string. If the control is disposed, the binding stops.
        /// </remarks>
        /// <param name="control">The control whose <c>Text</c> is set.</param>
        /// <param name="read">Reads the model and returns the text.</param>
        /// <exception cref="ArgumentNullException"><paramref name="read"/> or <paramref name="control"/> is null.</exception>
        /// <example>
        /// <code>
        /// forms.BindText(statusLabel, () => person.AgeStatus);
        /// </code>
        /// </example>
        public void BindText(Control control, Func<string> read)
        {
            if (read == null) throw new ArgumentNullException(nameof(read));
            BindSet(control, "Text", read, value => control.Text = value);
        }

        /// <summary>
        /// Shows a model value in <paramref name="control"/> as text, formatted by <paramref name="converter"/>, and
        /// updates it whenever a register that <paramref name="read"/> touched changes. One way.
        /// </summary>
        /// <remarks>
        /// Same as <see cref="BindText(Control, Func{string})"/>, with the text produced by
        /// <see cref="TextConverter{T}.Format(T)"/>. A null result from the converter shows as an empty string.
        /// </remarks>
        /// <typeparam name="T">The type of the model value.</typeparam>
        /// <param name="control">The control whose <c>Text</c> is set.</param>
        /// <param name="read">Reads the model and returns the value to show.</param>
        /// <param name="converter">Formats the value as text, for example <c>TextConverters.Int32</c>.</param>
        /// <exception cref="ArgumentNullException"><paramref name="read"/>, <paramref name="converter"/> or
        /// <paramref name="control"/> is null.</exception>
        /// <example>
        /// <code>
        /// forms.BindText(ageLabel, () => person.Age, TextConverters.Int32);
        /// </code>
        /// </example>
        public void BindText<T>(Control control, Func<T> read, TextConverter<T> converter)
        {
            if (read == null) throw new ArgumentNullException(nameof(read));
            if (converter == null) throw new ArgumentNullException(nameof(converter));
            BindText(control, () => converter.Format(read()) ?? "");
        }

        /// <summary>
        /// Keeps a text box and the model in step, in both directions: the box shows what <paramref name="read"/>
        /// returns, and what the user types goes to <paramref name="write"/>.
        /// </summary>
        /// <remarks>
        /// <para>The model to box direction is a reaction, as for <see cref="BindText(Control, Func{string})"/>.
        /// The box to model direction is the <c>TextChanged</c> event: <paramref name="write"/> runs on the UI thread
        /// each time the user edits the text. While the reaction assigns the box itself, that handler stays quiet. When
        /// the box already shows the formatted text, nothing is assigned, so the caret stays where the user left it.</para>
        /// <para>Write to registers in <paramref name="write"/>; the reaction then finds the box up to date.
        /// The binding unhooks its events when the box or this reactor is disposed.</para>
        /// </remarks>
        /// <param name="box">The text box whose <c>Text</c> is bound.</param>
        /// <param name="read">Reads the model and returns the text to show. Null shows as an empty string.</param>
        /// <param name="write">Receives the text the user typed.</param>
        /// <exception cref="ArgumentNullException"><paramref name="box"/>, <paramref name="read"/> or
        /// <paramref name="write"/> is null.</exception>
        /// <example>
        /// <code>
        /// forms.BindText(firstNameBox, () => person.FirstName, value => person.FirstName = value);
        /// </code>
        /// </example>
        public void BindText(TextBoxBase box, Func<string> read, Action<string> write)
        {
            if (box == null) throw new ArgumentNullException(nameof(box));
            if (read == null) throw new ArgumentNullException(nameof(read));
            if (write == null) throw new ArgumentNullException(nameof(write));

            var suppress = 0;
            EventHandler onChanged = (_, _) =>
            {
                if (suppress != 0 || box.IsDisposed)
                    return;
                write(box.Text);
            };
            Reaction reaction = null;
            EventHandler onDisposed = null;

            void Action()
            {
                box.TextChanged -= onChanged;
                box.Disposed -= onDisposed;
            }

            onDisposed = (_, _) =>
            {
                Action();
                reaction?.Dispose();
            };
            box.TextChanged += onChanged;
            box.Disposed += onDisposed;
            Track(Action);

            // The formatted text is read while recording. The box is touched
            // inside the pause, after that, because setting Text runs layout
            // and TextChanged on this stack (semantics 9.1).
            reaction = TrackValue("Text", () => read() ?? "", value =>
            {
                if (box.IsDisposed)
                    return false;
                // The box already shows this text when the user just typed it.
                // Assigning again moves the caret.
                if (!Equals(box.Text, value))
                {
                    suppress++;
                    try
                    {
                        box.Text = value;
                    }
                    finally
                    {
                        suppress--;
                    }
                }
                return true;
            });
            if (reaction == null)
                Action();
        }

        /// <summary>
        /// Keeps a text box and a typed model value in step, in both directions, using <paramref name="converter"/> to
        /// format the value and to parse what the user types.
        /// </summary>
        /// <remarks>
        /// Same as <see cref="BindText(TextBoxBase, Func{string}, Action{string})"/>. When
        /// <see cref="TextConverter{T}.TryParse(string, out T)"/> returns false, <paramref name="write"/> is not called:
        /// text that is not a value yet, such as an empty box or <c>"1-"</c>, stays on screen and the model keeps its
        /// last stored value.
        /// </remarks>
        /// <typeparam name="T">The type of the model value.</typeparam>
        /// <param name="box">The text box whose <c>Text</c> is bound.</param>
        /// <param name="read">Reads the model and returns the value to show.</param>
        /// <param name="write">Receives the parsed value when the typed text is a valid value.</param>
        /// <param name="converter">Formats and parses the text, for example <c>TextConverters.Int32</c>.</param>
        /// <exception cref="ArgumentNullException"><paramref name="converter"/>, <paramref name="read"/>,
        /// <paramref name="write"/> or <paramref name="box"/> is null.</exception>
        /// <example>
        /// <code>
        /// forms.BindText(ageBox, () => person.Age, value => person.Age = value, TextConverters.Int32);
        /// </code>
        /// </example>
        public void BindText<T>(TextBoxBase box, Func<T> read, Action<T> write, TextConverter<T> converter)
        {
            if (converter == null) throw new ArgumentNullException(nameof(converter));
            if (read == null) throw new ArgumentNullException(nameof(read));
            if (write == null) throw new ArgumentNullException(nameof(write));
            BindText(
                box,
                () => converter.Format(read()) ?? "",
                text =>
                {
                    if (converter.TryParse(text, out var value))
                        write(value);
                });
        }

        /// <summary>
        /// Shows or hides <paramref name="control"/> according to <paramref name="read"/>, and updates it whenever a
        /// register that <paramref name="read"/> touched changes. Set only.
        /// </summary>
        /// <remarks>
        /// The binding compares against the last value it wrote, not against <c>Control.Visible</c>, which folds in the
        /// parents' visibility. It assigns inside a pause.
        /// </remarks>
        /// <param name="control">The control to show or hide.</param>
        /// <param name="read">Reads the model and returns true to show the control.</param>
        /// <exception cref="ArgumentNullException"><paramref name="control"/> or <paramref name="read"/> is null.</exception>
        /// <example>
        /// <code>
        /// forms.BindVisible(warning, () => person.Age &lt; 1);
        /// </code>
        /// </example>
        public void BindVisible(Control control, Func<bool> read)
        {
            BindSet(control, "Visible", read, value => control.Visible = value);
        }

        /// <summary>
        /// Enables or disables <paramref name="control"/> according to <paramref name="read"/>, and updates it whenever
        /// a register that <paramref name="read"/> touched changes. Set only.
        /// </summary>
        /// <remarks>
        /// The binding compares against the last value it wrote, not against <c>Control.Enabled</c>, which folds in the
        /// parents' state. It assigns inside a pause.
        /// </remarks>
        /// <param name="control">The control to enable or disable.</param>
        /// <param name="read">Reads the model and returns true to enable the control.</param>
        /// <exception cref="ArgumentNullException"><paramref name="control"/> or <paramref name="read"/> is null.</exception>
        /// <example>
        /// <code>
        /// forms.BindEnabled(saveButton, () => person.Age &gt;= 1);
        /// </code>
        /// </example>
        public void BindEnabled(Control control, Func<bool> read)
        {
            BindSet(control, "Enabled", read, value => control.Enabled = value);
        }

        /// <summary>
        /// Unhooks every <c>TextChanged</c> and <c>Disposed</c> handler this reactor added, then disposes the reactor
        /// and its reactions.
        /// </summary>
        /// <remarks>
        /// Dispose it before the child controls: the base <c>Dispose</c> of a <c>UserControl</c> disposes its boxes,
        /// and a reaction must not assign into a disposed box. Calling it again does nothing.
        /// See semantics-cs.md 2.24.
        /// </remarks>
        public override void Dispose()
        {
            Unhook();
            base.Dispose();
        }

        void BindSet<T>(Control control, string name, Func<T> read, Action<T> assign)
        {
            if (control == null)
                throw new ArgumentNullException(nameof(control));
            if (read == null)
                throw new ArgumentNullException(nameof(read));

            Reaction reaction = null;
            EventHandler onDisposed = null;
            void Action() => control.Disposed -= onDisposed;
            onDisposed = (_, _) =>
            {
                Action();
                reaction?.Dispose();
            };
            control.Disposed += onDisposed;
            Track(Action);

            reaction = TrackValue(name, read, value =>
            {
                if (control.IsDisposed)
                    return false;
                assign(value);
                return true;
            });
            if (reaction == null)
                Action();
        }

        // Compares against the last value this binding wrote, then assigns
        // inside a pause. The control getter is the wrong comparison for
        // Visible and Enabled: it folds in the parent, and SetVisibleCore
        // treats that effective value as a change and lays out again.
        Reaction TrackValue<T>(string name, Func<T> read, Func<T, bool> applyInsidePause)
        {
            var has = false;
            var last = default(T);
            return Add(name, () =>
            {
                var value = read();
                if (has && Equals(last, value))
                    return;
                var applied = false;
                Reaction.Pause(() =>
                {
                    applied = applyInsidePause(value);
                });
                if (!applied)
                    return;
                last = value;
                has = true;
            });
        }

        void Track(Action unhook)
        {
            lock (_unhooks)
                _unhooks.Add(unhook);
        }

        void Unhook()
        {
            if (Interlocked.Exchange(ref _unhooked, 1) != 0)
                return;
            Action[] copy;
            lock (_unhooks)
            {
                copy = [.. _unhooks];
                _unhooks.Clear();
            }
            for (var i = 0; i < copy.Length; i++)
                copy[i]();
        }
    }
}
