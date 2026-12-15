using System;
using System.Collections.Generic;

namespace Fluorine
{
    /// <summary>
    /// A reactive double-ended queue, used first-in, first-out by default. Use it to hand work items to a reaction:
    /// producers <see cref="PushBack"/> from any thread, and a reaction takes them with <see cref="TryPopFront"/> or
    /// <see cref="PopFront"/>. <see cref="PushFront"/> adds at the head, and <see cref="TryPopBack"/> and
    /// <see cref="PopBack"/> take from the tail.
    /// </summary>
    /// <remarks>
    /// <para><see cref="PopFront"/> and <see cref="TryPopFront"/> record a read on whether a new element is available at the
    /// head, also when the queue is empty; <see cref="PopBack"/> and <see cref="TryPopBack"/> do the same at the tail.
    /// <see cref="Count"/> records a read on the number of elements. <see cref="PushBack"/>, <see cref="PushFront"/>
    /// and <see cref="Clear"/> record nothing.</para>
    /// <para>The readers of an end are triggered when that end changes: an element is added or taken at that end,
    /// or the queue becomes non-empty or empty. So a push triggers the poppers at the head only when the queue was
    /// empty, because the pushed element is then the new head, and every pop at the head triggers them, including
    /// the pop that empties the queue. Every change of the number of elements triggers the readers of
    /// <see cref="Count"/>.</para>
    /// <para>So a reaction that pops one element per run takes buffered elements one per run, and runs once more
    /// after the last, when <see cref="TryPopFront"/> returns false. A reaction that drains the queue in one run gets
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
    ///     if (jobs.TryPopFront(out var job))
    ///         Process(job);           // one job per run; the pop triggers the next run
    /// });
    /// jobs.PushBack("first");
    /// jobs.PushBack("second");
    /// jobs.PushFront("urgent");      // taken before "first" and "second"
    /// </code>
    /// </example>
    public sealed class ReactiveQueue<T> : Register
    {
        readonly LinkedList<T> _items = new LinkedList<T>();

        // The queue itself is the register of the number of elements; _head and _tail are the registers of the two ends.
        readonly Register _tail = new();
        readonly Register _head = new();

        /// <summary>Creates an empty queue.</summary>
        public ReactiveQueue()
        {
        }

        /// <summary>
        /// Creates a queue that holds <paramref name="items"/>, the first element at the head. Construction triggers nothing.
        /// </summary>
        /// <param name="items">The initial contents, head first.</param>
        /// <exception cref="ArgumentNullException"><paramref name="items"/> is null.</exception>
        public ReactiveQueue(IEnumerable<T> items) : this()
        {
            if (items == null)
                throw new ArgumentNullException(nameof(items));
            foreach (var item in items)
                _items.AddLast(item);
        }

        /// <summary>
        /// The number of elements.
        /// </summary>
        /// <remarks>
        /// Records a read on the number of elements. Every write that changes it triggers the reaction.
        /// See semantics-cs.md 12.35 and 12.36.
        /// </remarks>
        public int Count
        {
            get
            {
                lock (this)
                {
                    RecordRead();
                    return _items.Count;
                }
            }
        }

        /// <summary>
        /// Adds <paramref name="item"/> at the tail.
        /// </summary>
        /// <remarks>
        /// Records nothing. It triggers the poppers at the tail and the readers of <see cref="Count"/>, and the
        /// poppers at the head only when the queue was empty, because the element is then the new head.
        /// See semantics-cs.md 12.35 and 12.36.
        /// </remarks>
        /// <param name="item">The element to add.</param>
        public void PushBack(T item)
        {
            bool wasEmpty;
            lock (this)
            {
                wasEmpty = _items.Count == 0;
                _items.AddLast(item);
                TriggerReactions();
            }

            if (wasEmpty)
                _head.TriggerReactions();
            _tail.TriggerReactions();
        }

        /// <summary>
        /// Adds <paramref name="item"/> at the head, so that it is taken before the elements already queued.
        /// </summary>
        /// <remarks>
        /// Records nothing. It triggers the poppers at the head and the readers of <see cref="Count"/>, and the
        /// poppers at the tail only when the queue was empty, because the element is then the new tail.
        /// See semantics-cs.md 12.35 and 12.36.
        /// </remarks>
        /// <param name="item">The element to add.</param>
        public void PushFront(T item)
        {
            bool wasEmpty;
            lock (this)
            {
                wasEmpty = _items.Count == 0;
                _items.AddFirst(item);
                TriggerReactions();
            }

            if (wasEmpty)
                _tail.TriggerReactions();
            _head.TriggerReactions();
        }

        /// <summary>
        /// Takes the element at the head. Use it when the queue is known to hold an element; otherwise use
        /// <see cref="TryPopFront"/>.
        /// </summary>
        /// <remarks>
        /// Records a read on whether a new element is available at the head, also when the queue is empty. Removing
        /// an element triggers the poppers at the head. See semantics-cs.md 12.35 and 12.36.
        /// </remarks>
        /// <returns>The element that was at the head.</returns>
        /// <exception cref="InvalidOperationException">The queue is empty. The read is recorded first.</exception>
        public T PopFront()
            => TryPopFront(out var item) ? item : throw new InvalidOperationException("The queue is empty.");

        /// <summary>
        /// Takes the element at the head when there is one. This is the usual way for a reaction to consume the queue.
        /// </summary>
        /// <remarks>
        /// Records a read on whether a new element is available at the head, also when the queue is empty, so the
        /// reaction runs again after the next push into an empty queue. Removing an element triggers the poppers at
        /// the head and the readers of <see cref="Count"/>, and the poppers at the tail when it empties the queue.
        /// See semantics-cs.md 12.35 and 12.36.
        /// </remarks>
        /// <param name="item">The element taken, when the method returns true.</param>
        /// <returns>True when an element was taken; false when the queue was empty.</returns>
        public bool TryPopFront(out T item) => TryTake(_head, fromHead: true, out item);

        /// <summary>
        /// Takes the element at the tail. Use it when the queue is known to hold an element; otherwise use
        /// <see cref="TryPopBack"/>.
        /// </summary>
        /// <remarks>
        /// Records a read on whether a new element is available at the tail, also when the queue is empty. Removing
        /// an element triggers the poppers at the tail. See semantics-cs.md 12.35 and 12.36.
        /// </remarks>
        /// <returns>The element that was at the tail.</returns>
        /// <exception cref="InvalidOperationException">The queue is empty. The read is recorded first.</exception>
        public T PopBack()
            => TryPopBack(out var item) ? item : throw new InvalidOperationException("The queue is empty.");

        /// <summary>
        /// Takes the element at the tail when there is one, the element that was added last with <see cref="PushBack"/>.
        /// </summary>
        /// <remarks>
        /// Records a read on whether a new element is available at the tail, also when the queue is empty, so the
        /// reaction runs again after the next push. Removing an element triggers the poppers at the tail and the
        /// readers of <see cref="Count"/>, and the poppers at the head when it empties the queue.
        /// See semantics-cs.md 12.35 and 12.36.
        /// </remarks>
        /// <param name="item">The element taken, when the method returns true.</param>
        /// <returns>True when an element was taken; false when the queue was empty.</returns>
        public bool TryPopBack(out T item) => TryTake(_tail, fromHead: false, out item);

        /// <summary>
        /// Removes every element.
        /// </summary>
        /// <remarks>
        /// Records nothing. Clearing a non-empty queue triggers the poppers at both ends and the readers of
        /// <see cref="Count"/>; clearing an empty queue triggers nothing. See semantics-cs.md 12.36.
        /// </remarks>
        public void Clear()
        {
            bool emptied;
            lock (this)
            {
                emptied = _items.Count > 0;
                _items.Clear();
            }

            if (!emptied)
                return;
            TriggerReactions();
            _tail.TriggerReactions();
            _head.TriggerReactions();
        }

        bool TryTake(Register end, bool fromHead, out T item)
        {
            bool emptied;
            lock (this)
            {
                // Subscribe and observe under the same lock, so a push cannot
                // make an element visible without this reaction being a listener.
                end.RecordRead();
                var taken = _items.Count > 0;
                if (!taken)
                {
                    item = default;
                    return false;
                }

                var node = fromHead ? _items.First : _items.Last;
                item = node.Value;
                _items.Remove(node);
                emptied = _items.Count == 0;
                TriggerReactions();
            }

            end.TriggerReactions();
            if (emptied)
                (fromHead ? _tail : _head).TriggerReactions();
            return true;
        }
    }
}
