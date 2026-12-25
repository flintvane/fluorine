import { Register, Signal } from "./register.js";

/** Shared result of a pop that finds the queue empty. Never mutated. */
const MISSED = Object.freeze({ taken: false, item: undefined });

/**
 * The result of {@link ReactiveQueue#tryPopFront} or {@link ReactiveQueue#tryPopBack}.
 * `taken` is false when the queue was empty. A stored `undefined` is a successful
 * pop: `taken` is what says an element was there.
 * @typedef {object} QueuePop
 * @property {boolean} taken
 * @property {any} item
 */

/**
 * A reactive double-ended queue, first in, first out by default.
 * {@link ReactiveQueue#pushBack} adds at the tail and {@link ReactiveQueue#popFront}
 * takes from the head. {@link ReactiveQueue#pushFront} adds at the head, and
 * {@link ReactiveQueue#popBack} takes from the tail. Elements are taken, not
 * held as a picture: there is no version and no diff. Elements are not compared,
 * so an equal value is another element, and the same instance may sit in the
 * queue more than once.
 *
 * {@link ReactiveQueue#popFront} and {@link ReactiveQueue#tryPopFront} subscribe
 * to whether a new element is available at the head, including when the queue
 * is empty. {@link ReactiveQueue#popBack} and {@link ReactiveQueue#tryPopBack}
 * do the same at the tail. {@link ReactiveQueue#count} subscribes to the number
 * of elements. Pushes and {@link ReactiveQueue#clear} record nothing.
 *
 * A push at the tail wakes the head only when the queue was empty, because that
 * element is then the new head, and always wakes the tail. A push at the head
 * always wakes the head, and wakes the tail only when the queue was empty.
 * Every pop wakes its own end, including the pop that empties the queue, and a
 * pop that empties the queue also wakes the other end. Every write that changes
 * the number of elements wakes readers of {@link ReactiveQueue#count}. Clearing
 * an empty queue wakes nobody.
 *
 * A reaction that pops one element per run therefore takes buffered elements
 * one per run and runs once more after the last, when the pop finds the queue
 * empty. A reaction that drains the queue in one run gets one follow-up run,
 * which finds it empty. Each element is taken by exactly one pop.
 *
 * There are no weak listeners. Creating a queue needs no scheduler.
 * @extends Register
 */
export class ReactiveQueue extends Register {
  /**
   * An empty queue, or a queue holding `items` with the first element at the head.
   * Construction notifies nobody. `null` throws. A string is read as its characters.
   * @param {Iterable<any> | null | undefined} [items]
   * @param {{ name?: string }} [options]
   */
  constructor(items, options) {
    const spec = normalizeConstruction(items, options);
    super(undefined, spec.options);
    /** @type {any[]} */
    this._items = [];
    /** @type {Signal} */
    this._head = new Signal();
    /** @type {Signal} */
    this._tail = new Signal();
    if (spec.items !== undefined) {
      for (const item of spec.items) this._items.push(item);
    }
  }

  /**
   * A queue has no picture. Read {@link ReactiveQueue#count}, or take elements
   * with {@link ReactiveQueue#tryPopFront} and {@link ReactiveQueue#tryPopBack}.
   * @returns {never}
   */
  get value() {
    throw new TypeError(
      "A reactive queue has no picture. Read count, or take elements with tryPopFront or tryPopBack.",
    );
  }

  /**
   * A queue has no picture to assign.
   * @param {never} _ignored
   */
  set value(_ignored) {
    throw new TypeError(
      "A reactive queue has no picture. Add elements with pushFront or pushBack.",
    );
  }

  /**
   * The number of elements.
   * Reading it subscribes to that number. Every write that changes it queues
   * the reaction, including a write that does not touch the end the reaction
   * would pop.
   * @returns {number}
   */
  get count() {
    this.recordRead();
    return this._items.length;
  }

  /**
   * Adds `item` at the tail. Records no read.
   * Wakes tail readers and readers of {@link ReactiveQueue#count}. Wakes head
   * readers only when the queue was empty.
   * @param {any} item
   */
  pushBack(item) {
    const wasEmpty = this._items.length === 0;
    this._items.push(item);
    this.triggerReactions();
    if (wasEmpty) this._head.triggerReactions();
    this._tail.triggerReactions();
  }

  /**
   * Adds `item` at the head, so it is taken before the elements already queued.
   * Records no read. Wakes head readers and readers of {@link ReactiveQueue#count}.
   * Wakes tail readers only when the queue was empty.
   * @param {any} item
   */
  pushFront(item) {
    const wasEmpty = this._items.length === 0;
    this._items.unshift(item);
    this.triggerReactions();
    if (wasEmpty) this._tail.triggerReactions();
    this._head.triggerReactions();
  }

  /**
   * Takes the element at the head.
   * Records a read on the head first, including when the queue is empty, and
   * then throws if it is empty.
   * @returns {any}
   */
  popFront() {
    const result = this.tryPopFront();
    if (!result.taken) throw new Error("The queue is empty.");
    return result.item;
  }

  /**
   * Takes the element at the head when there is one.
   * Records a read on the head, including when the queue is empty, so a
   * reaction runs again after the next push into an empty queue. Removing an
   * element wakes the head and readers of {@link ReactiveQueue#count}, and the
   * tail when the pop empties the queue.
   * @returns {QueuePop}
   */
  tryPopFront() {
    return this._tryTake(this._head, true);
  }

  /**
   * Takes the element at the tail.
   * Records a read on the tail first, including when the queue is empty, and
   * then throws if it is empty.
   * @returns {any}
   */
  popBack() {
    const result = this.tryPopBack();
    if (!result.taken) throw new Error("The queue is empty.");
    return result.item;
  }

  /**
   * Takes the element at the tail when there is one.
   * Records a read on the tail, including when the queue is empty. Removing an
   * element wakes the tail and readers of {@link ReactiveQueue#count}, and the
   * head when the pop empties the queue.
   * @returns {QueuePop}
   */
  tryPopBack() {
    return this._tryTake(this._tail, false);
  }

  /**
   * Removes every element. Records no read.
   * Clearing a non-empty queue wakes both ends and readers of {@link ReactiveQueue#count}.
   * Clearing an empty queue wakes nobody.
   */
  clear() {
    if (this._items.length === 0) return;
    this._items = [];
    this.triggerReactions();
    this._tail.triggerReactions();
    this._head.triggerReactions();
  }

  /**
   * Whole-queue replacement is not supported.
   * @returns {never}
   */
  setValue() {
    throw new TypeError("A reactive queue has no value. Add elements with pushFront or pushBack.");
  }

  /**
   * Whole-queue replacement is not supported.
   * @returns {never}
   */
  exchange() {
    throw new TypeError("A reactive queue has no value. Add elements with pushFront or pushBack.");
  }

  /**
   * Subscribe first, then observe, so a push cannot publish an element without
   * this reaction already listening.
   * @param {Signal} end
   * @param {boolean} fromHead
   * @returns {QueuePop}
   */
  _tryTake(end, fromHead) {
    end.recordRead();
    if (this._items.length === 0) return MISSED;
    const item = fromHead ? this._items.shift() : this._items.pop();
    const emptied = this._items.length === 0;
    this.triggerReactions();
    end.triggerReactions();
    if (emptied) (fromHead ? this._tail : this._head).triggerReactions();
    return { taken: true, item };
  }
}

/**
 * @param {Iterable<any> | null | undefined} items
 * @param {{ name?: string } | null | undefined} options
 */
function normalizeConstruction(items, options) {
  if (options != null && (typeof options !== "object" || Array.isArray(options))) {
    throw new TypeError("ReactiveQueue options must be an object");
  }
  if (items === null) {
    throw new TypeError("ReactiveQueue items must not be null");
  }
  if (items !== undefined && typeof items[Symbol.iterator] !== "function") {
    throw new TypeError("ReactiveQueue items must be iterable");
  }
  const name = options?.name;
  return {
    items,
    options: name === undefined ? undefined : { name },
  };
}
