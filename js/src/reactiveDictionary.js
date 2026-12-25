import { Reaction } from "./reaction.js";
import { ReactiveException } from "./errors.js";
import { ChangeKind } from "./reactiveList.js";
import { Register, Signal } from "./register.js";

/** Shared empty diff. Never mutated. */
const NO_CHANGES = Object.freeze(/** @type {readonly DictChange[]} */ ([]));

/**
 * How keys are matched, and how they are ordered when `compare` is present.
 * `compare` replaces `equals` for identity: a result of zero is the same key.
 * @typedef {object} KeyMatch
 * @property {(candidate: any, stored: any) => boolean} equals
 * @property {((a: any, b: any) => number) | null} compare
 */

/**
 * One key change from an older dictionary picture to a newer one.
 * `previousValue` is present only when `kind` is `"updated"`.
 * @typedef {object} DictChange
 * @property {"added" | "removed" | "updated"} kind
 * @property {any} key
 * @property {any} value The new value, or for `"removed"` the value that left.
 * @property {any} [previousValue] The replaced value. Only for `"updated"`.
 */

/**
 * @typedef {object} Entry
 * @property {any} key
 * @property {any} value
 */

/**
 * Presence and value watches for one key.
 * @typedef {object} KeySlot
 * @property {any} sample
 * @property {Signal | null} presence
 * @property {Signal | null} value
 */

/**
 * An immutable picture of a {@link ReactiveDictionary}.
 * Entries stay in insertion order, or in `compare` order when the dictionary
 * was given one. Reads record nothing.
 */
export class DictionaryVersion {
  /**
   * @param {readonly Entry[]} entries
   * @param {KeyMatch} keys
   * @param {(candidate: any, stored: any) => boolean} valueEquals
   * @param {object} owner
   */
  constructor(entries, keys, valueEquals, owner) {
    if (!Array.isArray(entries)) {
      throw new TypeError("DictionaryVersion entries must be an array");
    }
    if (keys == null || typeof keys.equals !== "function") {
      throw new TypeError("DictionaryVersion key equality must be a function");
    }
    if (keys.compare != null && typeof keys.compare !== "function") {
      throw new TypeError("DictionaryVersion key compare must be a function");
    }
    if (typeof valueEquals !== "function") {
      throw new TypeError("DictionaryVersion value equality must be a function");
    }
    if (owner == null) throw new TypeError("DictionaryVersion requires an owner");
    /** @type {readonly Entry[]} */
    this._entries = Object.freeze(entries.map((entry) => Object.freeze({
      key: entry.key,
      value: entry.value,
    })));
    /** @type {readonly any[]} */
    this._keys = Object.freeze(this._entries.map((entry) => entry.key));
    /** @type {readonly any[]} */
    this._values = Object.freeze(this._entries.map((entry) => entry.value));
    /** @type {KeyMatch} */
    this._keysMatch = keys;
    /** @type {(candidate: any, stored: any) => boolean} */
    this._valueEquals = valueEquals;
    /** @type {object} */
    this._owner = owner;
    Object.freeze(this);
  }

  /** The number of keys. Records nothing. */
  get count() {
    return this._entries.length;
  }

  /** The keys, in this picture's order. Records nothing. */
  get keys() {
    return this._keys;
  }

  /** The values, in key order. Records nothing. */
  get values() {
    return this._values;
  }

  /**
   * Whether this picture holds `key`. Records nothing.
   * A null key throws.
   * @param {any} key
   * @returns {boolean}
   */
  containsKey(key) {
    requireKey(key);
    return this._find(key) >= 0;
  }

  /**
   * The value stored for `key`, without recording a read.
   * `found` is false when the key is absent. A stored `undefined` is found.
   * A null key throws.
   * @param {any} key
   * @returns {{ found: boolean, value: any }}
   */
  tryGetValue(key) {
    requireKey(key);
    const index = this._find(key);
    if (index < 0) return { found: false, value: undefined };
    return { found: true, value: this._entries[index].value };
  }

  /**
   * The value stored for `key`. Records nothing.
   * Throws when the key is absent. A null key throws {@link TypeError}.
   * @param {any} key
   * @returns {any}
   */
  get(key) {
    const found = this.tryGetValue(key);
    if (!found.found) {
      throw new Error("The given key was not present in the dictionary.");
    }
    return found.value;
  }

  /**
   * Net changes from `previous` to this picture.
   * `value` is the new value for `added` and `updated`, and the value that left
   * for `removed`. `previousValue` is set only for `updated`. A sorted
   * dictionary lists changes in key order. An unsorted dictionary lists
   * removals and updates in the older picture's order, then additions in this
   * picture's order. `null` and `undefined` count as empty. A picture of
   * another dictionary throws {@link ReactiveException}.
   * Diff changes neither picture and records nothing.
   * @param {DictionaryVersion | null | undefined} [previous]
   * @returns {readonly DictChange[]}
   */
  diff(previous) {
    /** @type {readonly Entry[]} */
    let older;
    if (previous == null) {
      older = EMPTY_ENTRIES;
    } else if (previous instanceof DictionaryVersion && previous._owner === this._owner) {
      older = previous._entries;
    } else {
      throw new ReactiveException(
        "Versions can only be compared if they come from the same dictionary.",
      );
    }
    if (previous === this || older === this._entries) return NO_CHANGES;
    const compare = this._keysMatch.compare;
    if (compare != null) {
      return diffSorted(older, this._entries, compare, this._valueEquals);
    }
    return diffInsertion(older, this._entries, this._keysMatch.equals, this._valueEquals);
  }

  /** Enumerates `[key, value]` pairs. Records nothing. */
  *[Symbol.iterator]() {
    for (const entry of this._entries) yield [entry.key, entry.value];
  }

  /**
   * @param {any} key
   * @returns {number}
   */
  _find(key) {
    return findEntry(this._entries, key, this._keysMatch);
  }
}

/** Shared empty entry list. Never mutated. */
const EMPTY_ENTRIES = Object.freeze(/** @type {readonly Entry[]} */ ([]));

/**
 * A reactive dictionary.
 * A reaction can depend on one key's presence through {@link ReactiveDictionary#containsKey},
 * on one key's value through {@link ReactiveDictionary#tryGetValue} or
 * {@link ReactiveDictionary#get}, or on the whole dictionary through
 * {@link ReactiveDictionary#entries}, {@link ReactiveDictionary#count},
 * {@link ReactiveDictionary#keys}, {@link ReactiveDictionary#values}, and `for...of`.
 *
 * Replacing a value does not notify a presence read. Another key does not notify
 * a read of this key. A null key throws and records nothing. A null value, and
 * an `undefined` value, may be stored. Values are compared with `valueEquals`,
 * default {@link Object.is}. An equal value stores nothing and notifies nobody,
 * and the stored key instance stays.
 *
 * Without `compare`, keys use `keyEquals` and enumeration follows insertion
 * order. With `compare`, a result of zero is the same key and enumeration and
 * diff follow compare order. Writes record no read.
 *
 * There are no weak listeners. Creating a dictionary needs no scheduler.
 * @extends Register
 */
export class ReactiveDictionary extends Register {
  /** The picture class, {@link DictionaryVersion}. */
  static Version = DictionaryVersion;

  /**
   * An empty dictionary, or one holding `entries`.
   * Each entry is a `[key, value]` pair or a `{ key, value }` object. The first
   * entry for a key wins; a later one is ignored. Construction notifies nobody.
   * A null sequence, or a null key, throws.
   * @param {Iterable<[any, any] | { key: any, value: any }> | { name?: string, keyEquals?: (a: any, b: any) => boolean, valueEquals?: (a: any, b: any) => boolean, compare?: (a: any, b: any) => number } | null | undefined} [entries]
   * @param {{ name?: string, keyEquals?: (a: any, b: any) => boolean, valueEquals?: (a: any, b: any) => boolean, compare?: (a: any, b: any) => number }} [options]
   */
  constructor(entries, options) {
    const spec = normalizeConstruction(entries, options);
    super(undefined, spec.registerOptions);
    /** @type {KeyMatch} */
    this._keysMatch = Object.freeze({
      equals: spec.keyEquals ?? Object.is,
      compare: spec.compare,
    });
    /** @type {(candidate: any, stored: any) => boolean} */
    this._valueEquals = spec.valueEquals ?? Object.is;
    /** @type {((a: any, b: any) => number) | null} */
    this._compare = spec.compare;
    /** @type {KeySlot[]} */
    this._slots = [];
    /** @type {DictionaryVersion} */
    this._empty = new DictionaryVersion([], this._keysMatch, this._valueEquals, this);
    /** @type {DictionaryVersion} */
    this._picture = this._empty;
    if (spec.entries !== undefined) {
      /** @type {Entry[]} */
      const buffer = [];
      for (const entry of spec.entries) {
        const pair = readEntry(entry);
        requireKey(pair.key);
        if (findEntry(buffer, pair.key, this._keysMatch) >= 0) continue;
        insertEntry(buffer, pair, this._keysMatch);
      }
      if (buffer.length > 0) this._commit(buffer);
    }
    this._value = this._picture;
  }

  /**
   * True when `compare` orders the keys.
   * This is fixed at construction and records nothing.
   * @returns {boolean}
   */
  get sorted() {
    return this._compare != null;
  }

  /**
   * A dictionary picture is read with {@link ReactiveDictionary#entries}.
   * @returns {never}
   */
  get value() {
    throw new TypeError("A reactive dictionary has no value. Read entries.");
  }

  /**
   * A dictionary picture is not assigned.
   * @param {never} _ignored
   */
  set value(_ignored) {
    throw new TypeError(
      "A reactive dictionary has no value. Write entries with set, setValue, or add.",
    );
  }

  /**
   * The current picture. Reading it subscribes to the whole dictionary.
   * The same picture object is returned until the contents change.
   * @returns {DictionaryVersion}
   */
  get entries() {
    this.recordRead();
    return this._picture;
  }

  /**
   * The number of keys. Reading it subscribes to the whole dictionary.
   * @returns {number}
   */
  get count() {
    this.recordRead();
    return this._picture.count;
  }

  /**
   * The keys of the current picture. Reading them subscribes to the whole dictionary.
   * @returns {readonly any[]}
   */
  get keys() {
    return this.entries.keys;
  }

  /**
   * The values of the current picture, in key order.
   * Reading them subscribes to the whole dictionary.
   * @returns {readonly any[]}
   */
  get values() {
    return this.entries.values;
  }

  /**
   * Whether `key` is present.
   * Inside a reaction this subscribes to that key's presence, including when
   * it is absent. Adding or removing the key, including through
   * {@link ReactiveDictionary#clear}, queues the reaction. Replacing the value
   * does not. A null key throws and records nothing.
   * @param {any} key
   * @returns {boolean}
   */
  containsKey(key) {
    requireKey(key);
    if (!Reaction.isRecording) return this._picture.containsKey(key);
    this._watch(key, "presence").recordRead();
    return this._picture.containsKey(key);
  }

  /**
   * The value stored for `key` when it is present.
   * Inside a reaction this subscribes to that key's value, including when the
   * key is absent. Adding or removing the key, or changing its value, queues
   * the reaction. A null key throws and records nothing.
   * @param {any} key
   * @returns {{ found: boolean, value: any }}
   */
  tryGetValue(key) {
    requireKey(key);
    if (!Reaction.isRecording) return this._picture.tryGetValue(key);
    this._watch(key, "value").recordRead();
    return this._picture.tryGetValue(key);
  }

  /**
   * The value stored for `key`.
   * Subscribes like {@link ReactiveDictionary#tryGetValue}, then throws when
   * the key is absent. The dependency remains in place.
   * @param {any} key
   * @returns {any}
   */
  get(key) {
    const found = this.tryGetValue(key);
    if (!found.found) {
      throw new Error("The given key was not present in the dictionary.");
    }
    return found.value;
  }

  /**
   * Adds `key` or replaces its value.
   * Returns true when the contents changed. An equal value stores nothing.
   * Replacing a value keeps the stored key instance and does not notify
   * presence reads. Records no read.
   * @param {any} key
   * @param {any} value
   * @returns {boolean}
   */
  set(key, value) {
    return this.exchange(key, value).changed;
  }

  /**
   * Alias of {@link ReactiveDictionary#set}. Two arguments are required.
   * @param {any} key
   * @param {any} value
   * @returns {boolean}
   */
  setValue(key, value) {
    if (arguments.length < 2) {
      throw new TypeError("Use setValue(key, value) to write a dictionary entry.");
    }
    return this.exchange(key, value).changed;
  }

  /**
   * Writes like {@link ReactiveDictionary#set} and returns the value that was
   * stored, or `undefined` when the key was absent. That previous value is not
   * a subscription. If value equality throws, nothing is stored and nothing is
   * triggered.
   * @param {any} key
   * @param {any} value
   * @returns {{ changed: boolean, oldValue: any }}
   */
  exchange(key, value) {
    if (arguments.length < 2) {
      throw new TypeError("Use exchange(key, value) to write a dictionary entry.");
    }
    requireKey(key);
    const index = this._picture._find(key);
    const previous = index < 0 ? undefined : this._picture._entries[index].value;
    if (index >= 0 && this._valueEquals(value, previous)) {
      return { changed: false, oldValue: previous };
    }
    /** @type {Entry[]} */
    const next = this._picture._entries.map((entry) => ({ key: entry.key, value: entry.value }));
    const inserted = index < 0;
    if (inserted) insertEntry(next, { key, value }, this._keysMatch);
    else next[index] = { key: next[index].key, value };
    const slot = this._findSlot(key);
    this._commit(next);
    this.triggerReactions();
    if (slot != null) {
      if (inserted && slot.presence != null) slot.presence.triggerReactions();
      if (slot.value != null) slot.value.triggerReactions();
    }
    return { changed: true, oldValue: previous };
  }

  /**
   * Adds `key` with `value` when the key is absent. Records no read.
   * When the key is present, its value stays and nothing is triggered.
   * @param {any} key
   * @param {any} value
   * @returns {boolean}
   */
  add(key, value) {
    requireKey(key);
    if (this._picture._find(key) >= 0) return false;
    /** @type {Entry[]} */
    const next = this._picture._entries.map((entry) => ({ key: entry.key, value: entry.value }));
    insertEntry(next, { key, value }, this._keysMatch);
    const slot = this._findSlot(key);
    this._commit(next);
    this.triggerReactions();
    if (slot != null) {
      if (slot.presence != null) slot.presence.triggerReactions();
      if (slot.value != null) slot.value.triggerReactions();
    }
    return true;
  }

  /**
   * Removes `key` and its value when the key is present. Records no read.
   * @param {any} key
   * @returns {boolean}
   */
  remove(key) {
    requireKey(key);
    const index = this._picture._find(key);
    if (index < 0) return false;
    /** @type {Entry[]} */
    const next = [];
    const entries = this._picture._entries;
    for (let i = 0; i < entries.length; i++) {
      if (i !== index) next.push({ key: entries[i].key, value: entries[i].value });
    }
    const slot = this._findSlot(key);
    this._commit(next);
    this.triggerReactions();
    if (slot != null) {
      if (slot.presence != null) slot.presence.triggerReactions();
      if (slot.value != null) slot.value.triggerReactions();
    }
    return true;
  }

  /**
   * Removes every key. Records no read.
   * Notifies whole-dictionary reads and the presence and value reads of the
   * keys that were there. On an empty dictionary it notifies nobody.
   */
  clear() {
    if (this._picture.count === 0) return;
    /** @type {KeySlot[]} */
    const slots = [];
    for (const entry of this._picture._entries) {
      const slot = this._findSlot(entry.key);
      if (slot != null) slots.push(slot);
    }
    this._commit([]);
    this.triggerReactions();
    for (const slot of slots) {
      if (slot.presence != null) slot.presence.triggerReactions();
      if (slot.value != null) slot.value.triggerReactions();
    }
  }

  /**
   * Executes `changes` as a recipe, in one write.
   * `removed` steps run first, then `added`, then `updated`. A `removed` or
   * `updated` of an absent key, or an `added` of a present key, throws
   * {@link ReactiveException} and leaves the dictionary unchanged. A null key
   * throws {@link TypeError}. Records no read. Whole-dictionary reads run once.
   * Presence reads run for keys added or removed. Value reads run for keys
   * added, removed, or changed.
   * @param {Iterable<DictChange> | null} changes
   * @returns {boolean}
   */
  apply(changes) {
    const recipe = readChanges(changes);
    /** @type {Entry[]} */
    let next = this._picture._entries.map((entry) => ({ key: entry.key, value: entry.value }));
    for (const change of recipe) {
      if (change.kind !== ChangeKind.removed) continue;
      const index = findEntry(next, change.key, this._keysMatch);
      if (index < 0) {
        throw new ReactiveException("Apply cannot remove a key that is not in the dictionary.");
      }
      next.splice(index, 1);
    }
    for (const change of recipe) {
      if (change.kind !== ChangeKind.added) continue;
      if (findEntry(next, change.key, this._keysMatch) >= 0) {
        throw new ReactiveException("Apply cannot add a key that is already in the dictionary.");
      }
      insertEntry(next, { key: change.key, value: change.value }, this._keysMatch);
    }
    for (const change of recipe) {
      if (change.kind !== ChangeKind.updated) continue;
      const index = findEntry(next, change.key, this._keysMatch);
      if (index < 0) {
        throw new ReactiveException("Apply cannot update a key that is not in the dictionary.");
      }
      if (!this._valueEquals(change.value, next[index].value)) {
        next[index] = { key: next[index].key, value: change.value };
      }
    }
    const picture = this._pictureFrom(next);
    const net = picture.diff(this._picture);
    if (net.length === 0) return false;
    this._commit(next);
    this._notify(net);
    return true;
  }

  /**
   * Enumerates the current picture as `[key, value]` pairs.
   * Reading the iterator subscribes to the whole dictionary.
   */
  [Symbol.iterator]() {
    return this.entries[Symbol.iterator]();
  }

  /**
   * @param {readonly Entry[]} entries
   */
  _commit(entries) {
    this._picture = entries.length === 0 ? this._empty : this._pictureFrom(entries);
    this._value = this._picture;
  }

  /**
   * @param {readonly Entry[]} entries
   * @returns {DictionaryVersion}
   */
  _pictureFrom(entries) {
    if (entries.length === 0) return this._empty;
    return new DictionaryVersion(entries, this._keysMatch, this._valueEquals, this);
  }

  /**
   * @param {readonly DictChange[]} net
   */
  _notify(net) {
    this.triggerReactions();
    for (const change of net) {
      const slot = this._findSlot(change.key);
      if (slot == null) continue;
      if (change.kind !== ChangeKind.updated && slot.presence != null) {
        slot.presence.triggerReactions();
      }
      if (slot.value != null) slot.value.triggerReactions();
    }
  }

  /**
   * @param {any} key
   * @param {"presence" | "value"} part
   * @returns {Signal}
   */
  _watch(key, part) {
    let slot = this._findSlot(key);
    if (slot == null) {
      slot = { sample: key, presence: null, value: null };
      this._slots.push(slot);
    }
    if (slot[part] == null) slot[part] = new Signal();
    return /** @type {Signal} */ (slot[part]);
  }

  /**
   * @param {any} key
   * @returns {KeySlot | null}
   */
  _findSlot(key) {
    for (let i = 0; i < this._slots.length; i++) {
      if (sameKey(this._keysMatch, key, this._slots[i].sample)) return this._slots[i];
    }
    return null;
  }
}

/**
 * @param {any} entries
 * @param {any} options
 */
function normalizeConstruction(entries, options) {
  let source = entries;
  let bag = options;
  if (options === undefined && isOptionsObject(entries)) {
    source = undefined;
    bag = entries;
  }
  if (bag != null && (typeof bag !== "object" || Array.isArray(bag))) {
    throw new TypeError("ReactiveDictionary options must be an object");
  }
  if (source === null) throw new TypeError("ReactiveDictionary entries must not be null");
  if (source !== undefined && typeof source[Symbol.iterator] !== "function") {
    throw new TypeError("ReactiveDictionary entries must be iterable");
  }
  const keyEquals = optionalFunction(bag?.keyEquals, "keyEquals");
  const valueEquals = optionalFunction(bag?.valueEquals, "valueEquals");
  const compare = optionalFunction(bag?.compare, "compare");
  /** @type {{ name?: string } | undefined} */
  const registerOptions = bag?.name === undefined ? undefined : { name: bag.name };
  return { entries: source, keyEquals, valueEquals, compare, registerOptions };
}

/**
 * @param {any} value
 * @returns {boolean}
 */
function isOptionsObject(value) {
  return value != null
    && typeof value === "object"
    && !Array.isArray(value)
    && typeof value[Symbol.iterator] !== "function";
}

/**
 * @param {any} value
 * @param {string} label
 * @returns {((a: any, b: any) => any) | null}
 */
function optionalFunction(value, label) {
  if (value == null) return null;
  if (typeof value !== "function") throw new TypeError(`${label} must be a function`);
  return value;
}

/**
 * A null key is rejected. `undefined` is a real key.
 * Throws before a read is recorded.
 * @param {any} key
 */
function requireKey(key) {
  if (key === null) throw new TypeError("key must not be null");
}

/**
 * @param {any} entry
 * @returns {Entry}
 */
function readEntry(entry) {
  if (Array.isArray(entry)) {
    if (entry.length < 2) {
      throw new TypeError("a dictionary entry must be a [key, value] pair");
    }
    return { key: entry[0], value: entry[1] };
  }
  if (entry != null && typeof entry === "object" && Object.hasOwn(entry, "key")) {
    return { key: entry.key, value: entry.value };
  }
  throw new TypeError("a dictionary entry must be a [key, value] pair");
}

/**
 * @param {Iterable<DictChange> | null} changes
 * @returns {DictChange[]}
 */
function readChanges(changes) {
  if (changes == null) throw new TypeError("changes must not be null");
  if (typeof changes[Symbol.iterator] !== "function") {
    throw new TypeError("changes must be iterable");
  }
  /** @type {DictChange[]} */
  const recipe = [];
  for (const change of changes) {
    if (change == null || typeof change !== "object") {
      throw new TypeError("a change must be an object");
    }
    requireKey(change.key);
    if (
      change.kind !== ChangeKind.added
      && change.kind !== ChangeKind.removed
      && change.kind !== ChangeKind.updated
    ) {
      throw new ReactiveException("Apply cannot use an unrecognised change.");
    }
    recipe.push(change);
  }
  return recipe;
}

/**
 * @param {readonly Entry[]} entries
 * @param {any} key
 * @param {KeyMatch} keys
 */
function findEntry(entries, key, keys) {
  const compare = keys.compare;
  if (compare != null) {
    const at = lowerBound(entries, key, compare);
    if (at < entries.length && compare(entries[at].key, key) === 0) return at;
    return -1;
  }
  for (let i = 0; i < entries.length; i++) {
    if (keys.equals(key, entries[i].key)) return i;
  }
  return -1;
}

/**
 * @param {Entry[]} entries
 * @param {Entry} entry
 * @param {KeyMatch} keys
 */
function insertEntry(entries, entry, keys) {
  if (keys.compare == null) {
    entries.push(entry);
    return;
  }
  const at = lowerBound(entries, entry.key, keys.compare);
  entries.splice(at, 0, entry);
}

/**
 * @param {KeyMatch} keys
 * @param {any} candidate
 * @param {any} stored
 */
function sameKey(keys, candidate, stored) {
  if (keys.compare != null) return keys.compare(candidate, stored) === 0;
  return keys.equals(candidate, stored);
}

/**
 * @param {readonly Entry[]} entries
 * @param {any} key
 * @param {(a: any, b: any) => number} compare
 */
function lowerBound(entries, key, compare) {
  let lo = 0;
  let hi = entries.length;
  while (lo < hi) {
    const mid = (lo + hi) >> 1;
    if (compare(entries[mid].key, key) < 0) lo = mid + 1;
    else hi = mid;
  }
  return lo;
}

/**
 * @param {readonly Entry[]} older
 * @param {readonly Entry[]} newer
 * @param {(candidate: any, stored: any) => boolean} keyEquals
 * @param {(candidate: any, stored: any) => boolean} valueEquals
 * @returns {readonly DictChange[]}
 */
function diffInsertion(older, newer, keyEquals, valueEquals) {
  /** @type {DictChange[]} */
  const changes = [];
  for (const entry of older) {
    const found = findByEquals(newer, entry.key, keyEquals);
    if (found < 0) {
      changes.push(Object.freeze({
        kind: ChangeKind.removed,
        key: entry.key,
        value: entry.value,
      }));
    } else if (!valueEquals(newer[found].value, entry.value)) {
      changes.push(Object.freeze({
        kind: ChangeKind.updated,
        key: newer[found].key,
        value: newer[found].value,
        previousValue: entry.value,
      }));
    }
  }
  for (const entry of newer) {
    if (findByEquals(older, entry.key, keyEquals) < 0) {
      changes.push(Object.freeze({
        kind: ChangeKind.added,
        key: entry.key,
        value: entry.value,
      }));
    }
  }
  return changes.length === 0 ? NO_CHANGES : Object.freeze(changes);
}

/**
 * @param {readonly Entry[]} older
 * @param {readonly Entry[]} newer
 * @param {(a: any, b: any) => number} compare
 * @param {(candidate: any, stored: any) => boolean} valueEquals
 * @returns {readonly DictChange[]}
 */
function diffSorted(older, newer, compare, valueEquals) {
  /** @type {DictChange[]} */
  const changes = [];
  let left = 0;
  let right = 0;
  while (left < older.length || right < newer.length) {
    if (right >= newer.length) {
      changes.push(Object.freeze({
        kind: ChangeKind.removed,
        key: older[left].key,
        value: older[left].value,
      }));
      left++;
      continue;
    }
    if (left >= older.length) {
      changes.push(Object.freeze({
        kind: ChangeKind.added,
        key: newer[right].key,
        value: newer[right].value,
      }));
      right++;
      continue;
    }
    const order = compare(older[left].key, newer[right].key);
    if (order === 0) {
      if (!valueEquals(newer[right].value, older[left].value)) {
        changes.push(Object.freeze({
          kind: ChangeKind.updated,
          key: newer[right].key,
          value: newer[right].value,
          previousValue: older[left].value,
        }));
      }
      left++;
      right++;
    } else if (order < 0) {
      changes.push(Object.freeze({
        kind: ChangeKind.removed,
        key: older[left].key,
        value: older[left].value,
      }));
      left++;
    } else {
      changes.push(Object.freeze({
        kind: ChangeKind.added,
        key: newer[right].key,
        value: newer[right].value,
      }));
      right++;
    }
  }
  return changes.length === 0 ? NO_CHANGES : Object.freeze(changes);
}

/**
 * @param {readonly Entry[]} entries
 * @param {any} key
 * @param {(candidate: any, stored: any) => boolean} equals
 */
function findByEquals(entries, key, equals) {
  for (let i = 0; i < entries.length; i++) {
    if (equals(key, entries[i].key)) return i;
  }
  return -1;
}
