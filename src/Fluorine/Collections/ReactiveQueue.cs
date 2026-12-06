using System;
using System.Collections.Generic;

namespace Fluorine
{
    /// <summary>
    /// A reactive first-in, first-out queue. Use it to hand work items to a reaction: producers
    /// <see cref="Push"/> from any thread, and a reaction takes them with <see cref="TryPop"/> or <see cref="Pop"/>.
    /// </summary>
    /// <remarks>
    /// <para><see cref="Pop"/> and <see cref="TryPop"/> record a read on whether a new element is available at the
    /// head, also when the queue is empty. <see cref="Push"/> records nothing. A push triggers only when the queue
    /// was empty, because the pushed element is then the new head. Every pop that removes an element triggers,
    /// including the pop that empties the queue.</para>
    /// <para>So a reaction that pops one element per run takes buffered elements one per run, and runs once more
    /// after the last, when <see cref="TryPop"/> returns false. A reaction that drains the queue in one run gets
    /// one follow-up run, which finds it empty. Each element is taken by exactly one pop; pushes from one thread
    /// keep their order. Pushing and popping can be done from any thread, and creating a queue needs no
    /// scheduler. See semantics-cs.md 12.34–12.37.</para>
    /// </remarks>
    /// <typeparam name="T">The element type.</typeparam>
    /// <example>
    /// <code>
    /// var jobs = new ReactiveQueue&lt;string&gt;();
    /// reactor.Add(() =&gt;
    /// {
    ///     if (jobs.TryPop(out var job))
    ///         Process(job);           // one job per run; the pop triggers the next run
    /// });
    /// jobs.Push("first");
    /// jobs.Push("second");
    /// </code>
    /// </example>
    public sealed class ReactiveQueue<T> : Register
    {
        readonly Queue<T> _items = new Queue<T>();

        /// <summary>Creates an empty queue.</summary>
        public ReactiveQueue()
        {
        }

        /// <summary>
        /// Creates a queue that holds <paramref name="items"/>, the first element at the head. Construction triggers nothing.
        /// </summary>
        /// <param name="items">The initial contents, head first.</param>
        /// <exception cref="ArgumentNullException"><paramref name="items"/> is null.</exception>
        public ReactiveQueue(IEnumerable<T> items)
        {
            if (items == null)
                throw new ArgumentNullException(nameof(items));
            foreach (var item in items)
                _items.Enqueue(item);
        }

        /// <summary>
        /// Adds <paramref name="item"/> at the tail.
        /// </summary>
        /// <remarks>
        /// Records nothing. It triggers the poppers only when the queue was empty, because the element is then the
        /// new head. See semantics-cs.md 12.35 and 12.36.
        /// </remarks>
        /// <param name="item">The element to add.</param>
        public void Push(T item)
        {
            bool headAppeared;
            lock (this)
            {
                headAppeared = _items.Count == 0;
                _items.Enqueue(item);
            }

            if (headAppeared)
                TriggerReactions();
        }

        /// <summary>
        /// Takes the element at the head. Use it when the queue is known to hold an element; otherwise use
        /// <see cref="TryPop"/>.
        /// </summary>
        /// <remarks>
        /// Records a read on whether a new element is available at the head, also when the queue is empty. Removing
        /// an element triggers the poppers. See semantics-cs.md 12.35 and 12.36.
        /// </remarks>
        /// <returns>The element that was at the head.</returns>
        /// <exception cref="InvalidOperationException">The queue is empty. The read is recorded first.</exception>
        public T Pop() 
            => TryPop(out var item) ? item : throw new InvalidOperationException("The queue is empty.");

        /// <summary>
        /// Takes the element at the head when there is one. This is the usual way for a reaction to consume the queue.
        /// </summary>
        /// <remarks>
        /// Records a read on whether a new element is available at the head, also when the queue is empty, so the
        /// reaction runs again after the next push into an empty queue. Removing an element triggers the poppers.
        /// See semantics-cs.md 12.35 and 12.36.
        /// </remarks>
        /// <param name="item">The element taken, when the method returns true.</param>
        /// <returns>True when an element was taken; false when the queue was empty.</returns>
        public bool TryPop(out T item)
        {
            bool taken;
            lock (this)
            {
                // Subscribe and observe under the same lock, so a push cannot
                // make a head visible without this reaction being a listener.
                RecordRead();
                taken = _items.Count > 0;
                item = !taken ? default : _items.Dequeue();
            }

            if (taken)
                TriggerReactions();
            return taken;
        }
    }
}
