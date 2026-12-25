import { Reaction } from "./reaction.js";
import { ReactiveException } from "./errors.js";
import { ChangeKind } from "./reactiveList.js";
import { Register, Signal } from "./register.js";
import {
  add as trieAdd,
  defaultHash,
  diff as trieDiff,
  find as trieFind,
  iterate as trieIterate,
  normalizeHash,
  remove as trieRemove,
} from "./hashTrie.js";

const NO_CHANGES = Object.freeze(/** @type {readonly any[]} */ ([]));
const keyOfEntry = (entry) => entry.key;

/**
 * An immutable picture of a {@link ReactiveHashedDictionary}.
 * Backed by a persistent 32-way hash trie.
 * Reads record nothing.
 */
export class HashedDictionaryVersion {
  /**
   * @param {import("./hashTrie.js").Leaf | import("./hashTrie.js").Collision | import("./hashTrie.js").Branch | null} root
   * @param {(candidate: any, stored: any) => boolean} keyEquals
   * @param {(key: any) => number} keyHash
   * @param {(candidate: any, stored: any) => boolean} valueEquals
   * @param {object} owner
   */
  constructor(root, keyEquals, keyHash, valueEquals, owner) {
    if (typeof keyEquals !== "function") {
      throw new TypeError("HashedDictionaryVersion key equality must be a function");
    }
    if (typeof keyHash !== "function") {
      throw new TypeError("HashedDictionaryVersion key hash must be a function");
    }
    if (typeof valueEquals !== "function") {
      throw new TypeError("HashedDictionaryVersion value equality must be a function");
    }
    if (owner == null) {
      throw new TypeError("HashedDictionaryVersion requires an owner");
    }
    this._root = root;
    this._keyEquals = keyEquals;
    this._keyHash = keyHash;
    this._valueEquals = valueEquals;
    this._owner = owner;
    Object.freeze(this);
  }

  /** The number of keys. Records nothing. */
  get count() {
    return this._root === null ? 0 : this._root.count;
  }

  /** The keys in this picture. Records nothing. */
  get keys() {
    const out = [];
    for (const entry of trieIterate(this._root)) out.push(entry.key);
    return Object.freeze(out);
  }

  /** The values in this picture. Records nothing. */
  get values() {
    const out = [];
    for (const entry of trieIterate(this._root)) out.push(entry.value);
    return Object.freeze(out);
  }

  /**
   * Whether `key` is present in this picture. Records nothing.
   * @param {any} key
   * @returns {boolean}
   * @throws {TypeError} When `key` is `null`.
   */
  containsKey(key) {
    requireKey(key);
    return trieFind(this._root, normalizeHash(this._keyHash(key)), key, keyOfEntry, this._keyEquals).found;
  }

  /**
   * Looks up `key` in this picture and returns `{ found, value }`. Records nothing.
   * @param {any} key
   * @returns {{ found: boolean, value: any }}
   * @throws {TypeError} When `key` is `null`.
   */
  tryGetValue(key) {
    requireKey(key);
    const res = trieFind(this._root, normalizeHash(this._keyHash(key)), key, keyOfEntry, this._keyEquals);
    if (!res.found) return { found: false, value: undefined };
    return { found: true, value: res.entry.value };
  }

  /** @param {any} key @returns {any} */
  get(key) {
    const res = this.tryGetValue(key);
    if (!res.found) {
      throw new Error("The given key was not present in the dictionary.");
    }
    return res.value;
  }

  /**
   * Net changes from `previous` to this picture.
   * @param {HashedDictionaryVersion | null | undefined} [previous]
   * @returns {readonly { kind: "added" | "removed" | "updated", key: any, value: any, previousValue?: any }[]}
   */
  diff(previous) {
    if (previous == null) {
      if (this._root === null) return NO_CHANGES;
      const changes = [];
      for (const entry of trieIterate(this._root)) {
        changes.push(Object.freeze({ kind: ChangeKind.added, key: entry.key, value: entry.value }));
      }
      return Object.freeze(changes);
    }
    if (!(previous instanceof HashedDictionaryVersion) || previous._owner !== this._owner) {
      throw new ReactiveException("Versions can only be compared if they come from the same dictionary.");
    }
    if (previous === this || previous._root === this._root) return NO_CHANGES;
    const changes = [];
    trieDiff(
      previous._root,
      this._root,
      keyOfEntry,
      this._keyEquals,
      (entry) => changes.push(Object.freeze({ kind: ChangeKind.added, key: entry.key, value: entry.value })),
      (entry) => changes.push(Object.freeze({ kind: ChangeKind.removed, key: entry.key, value: entry.value })),
      (older, newer) => {
        if (!this._valueEquals(newer.value, older.value)) {
          changes.push(Object.freeze({
            kind: ChangeKind.updated,
            key: newer.key,
            value: newer.value,
            previousValue: older.value,
          }));
        }
      },
    );
    return changes.length === 0 ? NO_CHANGES : Object.freeze(changes);
  }

  /** Enumerates `[key, value]` pairs. Records nothing. */
  *[Symbol.iterator]() {
    for (const entry of trieIterate(this._root)) {
      yield [entry.key, entry.value];
    }
  }
}

/**
 * A reactive hashed dictionary backed by a persistent 32-way hash trie.
 */
export class ReactiveHashedDictionary extends Register {
  /** The picture class, {@link HashedDictionaryVersion}. */
  static Version = HashedDictionaryVersion;

  /**
   * @param {Iterable<[any, any] | { key: any, value: any }> | { name?: string, keyEquals?: (a: any, b: any) => boolean, keyHash?: (key: any) => number, valueEquals?: (a: any, b: any) => boolean } | null | undefined} [entries]
   * @param {{ name?: string, keyEquals?: (a: any, b: any) => boolean, keyHash?: (key: any) => number, valueEquals?: (a: any, b: any) => boolean }} [options]
   */
  constructor(entries, options) {
    const spec = normalizeConstruction(entries, options);
    super(undefined, spec.registerOptions);
    this._keyEquals = spec.keyEquals;
    this._keyHash = spec.keyHash;
    this._valueEquals = spec.valueEquals;
    /** @type {Map<number, { sample: any, presence: Signal | null, value: Signal | null }[]>} */
    this._slots = new Map();
    this._empty = new HashedDictionaryVersion(null, this._keyEquals, this._keyHash, this._valueEquals, this);
    this._picture = this._empty;

    if (spec.entries !== undefined) {
      if (spec.entries === null) throw new TypeError("ReactiveHashedDictionary entries must not be null");
      if (typeof spec.entries[Symbol.iterator] !== "function") {
        throw new TypeError("ReactiveHashedDictionary entries must be iterable");
      }
      let root = null;
      for (const raw of spec.entries) {
        const pair = readEntry(raw);
        requireKey(pair.key);
        const h = normalizeHash(this._keyHash(pair.key));
        const res = trieAdd(
          root,
          h,
          Object.freeze({ key: pair.key, value: pair.value }),
          keyOfEntry,
          this._keyEquals,
          null,
        );
        root = res.root;
      }
      if (root !== null) {
        this._picture = new HashedDictionaryVersion(root, this._keyEquals, this._keyHash, this._valueEquals, this);
      }
    }
    this._value = this._picture;
  }

  /** Always false for a hashed dictionary. Records nothing. */
  get sorted() {
    return false;
  }

  /** The key equality function. Records nothing. */
  get keyEquals() {
    return this._keyEquals;
  }

  /** The key hash function. Records nothing. */
  get keyHash() {
    return this._keyHash;
  }

  /** The value equality function. Records nothing. */
  get valueEquals() {
    return this._valueEquals;
  }

  /**
   * A hashed dictionary has no single value. Read {@link ReactiveHashedDictionary#entries} for the current picture.
   * @returns {never}
   * @throws {TypeError} Always thrown.
   */
  get value() {
    throw new TypeError("A reactive dictionary has no value. Read entries.");
  }

  /**
   * A hashed dictionary has no single value to assign. Write entries with `set`, `add`, `remove`, or `apply`.
   * @param {never} _ignored
   * @throws {TypeError} Always thrown.
   */
  set value(_ignored) {
    throw new TypeError("A reactive dictionary has no value. Write entries with set, setValue, or add.");
  }

  /** The current picture. Subscribes to the whole dictionary. */
  get entries() {
    this.recordRead();
    return this._picture;
  }

  /** The number of keys. Subscribes to the whole dictionary. */
  get count() {
    this.recordRead();
    return this._picture.count;
  }

  /** The keys. Subscribes to the whole dictionary. */
  get keys() {
    return this.entries.keys;
  }

  /** The values. Subscribes to the whole dictionary. */
  get values() {
    return this.entries.values;
  }

  /**
   * Whether `key` is present. Subscribes to that key's presence only:
   * replacing its value does not wake this reaction.
   * @param {any} key
   * @returns {boolean}
   * @throws {TypeError} When `key` is `null`.
   */
  containsKey(key) {
    requireKey(key);
    if (!Reaction.isRecording) return this._picture.containsKey(key);
    this._watch(key, "presence").recordRead();
    return this._picture.containsKey(key);
  }

  /**
   * Looks up `key` and returns `{ found, value }`. Subscribes to that key's value
   * and presence, including when `key` is absent.
   * @param {any} key
   * @returns {{ found: boolean, value: any }}
   * @throws {TypeError} When `key` is `null`.
   */
  tryGetValue(key) {
    requireKey(key);
    if (!Reaction.isRecording) return this._picture.tryGetValue(key);
    this._watch(key, "value").recordRead();
    return this._picture.tryGetValue(key);
  }

  /** @param {any} key @returns {any} */
  get(key) {
    const res = this.tryGetValue(key);
    if (!res.found) {
      throw new Error("The given key was not present in the dictionary.");
    }
    return res.value;
  }

  /** @param {any} key @param {any} value @returns {boolean} */
  set(key, value) {
    return this.setValue(key, value);
  }

  /**
   * Sets `key` to `value`, inserting or replacing the entry. Records no read.
   * @param {any} key
   * @param {any} value
   * @returns {boolean} True when the entry was added or its value changed.
   * @throws {TypeError} When fewer than two arguments are passed or `key` is `null`.
   */
  setValue(key, value) {
    if (arguments.length < 2) {
      throw new TypeError("Use setValue(key, value) to write a dictionary entry.");
    }
    return this.exchange(key, value).changed;
  }

  /**
   * Sets `key` to `value` and returns `{ changed, found, oldValue }`. Records no read.
   * @param {any} key
   * @param {any} value
   * @returns {{ changed: boolean, found: boolean, oldValue: any }}
   * @throws {TypeError} When fewer than two arguments are passed or `key` is `null`.
   */
  exchange(key, value) {
    if (arguments.length < 2) {
      throw new TypeError("Use exchange(key, value) to write a dictionary entry.");
    }
    requireKey(key);
    const h = normalizeHash(this._keyHash(key));
    const incoming = Object.freeze({ key, value });
    const res = trieAdd(this._picture._root, h, incoming, keyOfEntry, this._keyEquals, (existing, next) => {
      if (this._valueEquals(next.value, existing.value)) {
        return { replace: false, stored: existing };
      }
      return { replace: true, stored: Object.freeze({ key: existing.key, value: next.value }) };
    });
    if (!res.changed) {
      return { changed: false, found: true, oldValue: res.previous.value };
    }
    this._commitRoot(res.root);
    const change = res.inserted
      ? { kind: ChangeKind.added, key, value }
      : { kind: ChangeKind.updated, key: res.previous.key, value, previousValue: res.previous.value };
    this._notify([change]);
    return {
      changed: true,
      found: !res.inserted,
      oldValue: res.inserted ? undefined : res.previous.value,
    };
  }

  /**
   * Inserts `[key, value]` when `key` is not already present. Records no read.
   * @param {any} key
   * @param {any} value
   * @returns {boolean} True when the entry was added; false when `key` already existed.
   * @throws {TypeError} When `key` is `null`.
   */
  add(key, value) {
    requireKey(key);
    const h = normalizeHash(this._keyHash(key));
    const res = trieAdd(
      this._picture._root,
      h,
      Object.freeze({ key, value }),
      keyOfEntry,
      this._keyEquals,
      null,
    );
    if (!res.changed) return false;
    this._commitRoot(res.root);
    this._notify([{ kind: ChangeKind.added, key, value }]);
    return true;
  }

  /**
   * Removes `key` when present. Records no read.
   * @param {any} key
   * @returns {boolean} True when an entry was removed.
   * @throws {TypeError} When `key` is `null`.
   */
  remove(key) {
    requireKey(key);
    const h = normalizeHash(this._keyHash(key));
    const res = trieRemove(this._picture._root, h, key, keyOfEntry, this._keyEquals);
    if (!res.removed) return false;
    this._commitRoot(res.root);
    this._notify([{ kind: ChangeKind.removed, key: res.removedEntry.key, value: res.removedEntry.value }]);
    return true;
  }

  /**
   * Removes every entry. Records no read. Wakes whole-dictionary readers and any
   * per-key watchers for removed keys. Does nothing when already empty.
   */
  clear() {
    if (this._picture._root === null) return;
    const net = [];
    for (const entry of trieIterate(this._picture._root)) {
      net.push({ kind: ChangeKind.removed, key: entry.key, value: entry.value });
    }
    this._commitRoot(null);
    this._notify(net);
  }

  /**
   * Applies a sequence of changes atomically.
   * @param {Iterable<{ kind: "added" | "removed" | "updated", key: any, value?: any }>} changes
   * @returns {boolean}
   */
  apply(changes) {
    if (changes == null) throw new TypeError("changes must not be null");
    if (typeof changes[Symbol.iterator] !== "function") {
      throw new TypeError("changes must be iterable");
    }
    const list = [];
    for (const ch of changes) {
      if (ch == null || typeof ch !== "object") {
        throw new TypeError("a change must be an object");
      }
      if (
        ch.kind !== ChangeKind.added &&
        ch.kind !== ChangeKind.removed &&
        ch.kind !== ChangeKind.updated
      ) {
        throw new ReactiveException("Apply cannot use an unrecognised change.");
      }
      requireKey(ch.key);
      list.push(ch);
    }
    if (list.length === 0) return false;

    const oldRoot = this._picture._root;
    let root = oldRoot;
    for (const ch of list) {
      const h = normalizeHash(this._keyHash(ch.key));
      if (ch.kind === ChangeKind.removed) {
        const res = trieRemove(root, h, ch.key, keyOfEntry, this._keyEquals);
        if (!res.removed) {
          throw new ReactiveException("Apply cannot remove a key that is not in the dictionary.");
        }
        root = res.root;
      } else if (ch.kind === ChangeKind.added) {
        const res = trieAdd(
          root,
          h,
          Object.freeze({ key: ch.key, value: ch.value }),
          keyOfEntry,
          this._keyEquals,
          null,
        );
        if (!res.changed) {
          throw new ReactiveException("Apply cannot add a key that is already in the dictionary.");
        }
        root = res.root;
      } else {
        const existing = trieFind(root, h, ch.key, keyOfEntry, this._keyEquals);
        if (!existing.found) {
          throw new ReactiveException("Apply cannot update a key that is not in the dictionary.");
        }
        const res = trieAdd(
          root,
          h,
          Object.freeze({ key: ch.key, value: ch.value }),
          keyOfEntry,
          this._keyEquals,
          (oldEntry, next) => {
            if (this._valueEquals(next.value, oldEntry.value)) {
              return { replace: false, stored: oldEntry };
            }
            return { replace: true, stored: Object.freeze({ key: oldEntry.key, value: next.value }) };
          },
        );
        root = res.root;
      }
    }

    const net = [];
    trieDiff(
      oldRoot,
      root,
      keyOfEntry,
      this._keyEquals,
      (entry) => net.push({ kind: ChangeKind.added, key: entry.key, value: entry.value }),
      (entry) => net.push({ kind: ChangeKind.removed, key: entry.key, value: entry.value }),
      (older, newer) => {
        if (!this._valueEquals(newer.value, older.value)) {
          net.push({ kind: ChangeKind.updated, key: newer.key, value: newer.value, previousValue: older.value });
        }
      },
    );
    if (net.length === 0) return false;
    this._commitRoot(root);
    this._notify(net);
    return true;
  }

  /** Enumerates `[key, value]` pairs. Subscribes to the whole dictionary. */
  [Symbol.iterator]() {
    return this.entries[Symbol.iterator]();
  }

  _commitRoot(root) {
    this._picture = root === null
      ? this._empty
      : new HashedDictionaryVersion(root, this._keyEquals, this._keyHash, this._valueEquals, this);
    this._value = this._picture;
  }

  _notify(net) {
    this.triggerReactions();
    for (const change of net) {
      const slot = this._findSlot(change.key);
      if (slot === null) continue;
      if (change.kind !== ChangeKind.updated && slot.presence !== null) {
        slot.presence.triggerReactions();
      }
      if (slot.value !== null) slot.value.triggerReactions();
    }
  }

  _watch(key, part) {
    const h = normalizeHash(this._keyHash(key));
    let bucket = this._slots.get(h);
    let slot = null;
    if (bucket !== undefined) {
      for (let i = 0; i < bucket.length; i++) {
        if (this._keyEquals(key, bucket[i].sample)) {
          slot = bucket[i];
          break;
        }
      }
    } else {
      bucket = [];
      this._slots.set(h, bucket);
    }
    if (slot === null) {
      slot = { sample: key, presence: null, value: null };
      bucket.push(slot);
    }
    if (slot[part] === null) slot[part] = new Signal();
    return slot[part];
  }

  _findSlot(key) {
    const h = normalizeHash(this._keyHash(key));
    const bucket = this._slots.get(h);
    if (bucket === undefined) return null;
    for (let i = 0; i < bucket.length; i++) {
      if (this._keyEquals(key, bucket[i].sample)) return bucket[i];
    }
    return null;
  }
}

function requireKey(key) {
  if (key === null) throw new TypeError("key must not be null");
}

function readEntry(entry) {
  if (Array.isArray(entry)) {
    if (entry.length < 2) throw new TypeError("a dictionary entry must be a [key, value] pair");
    return { key: entry[0], value: entry[1] };
  }
  if (entry != null && typeof entry === "object" && "key" in entry) {
    return { key: entry.key, value: entry.value };
  }
  throw new TypeError("a dictionary entry must be a [key, value] pair");
}

function normalizeConstruction(entries, options) {
  let source = entries;
  let bag = options;
  if (options === undefined && isOptionsObject(entries)) {
    source = undefined;
    bag = entries;
  }
  if (bag !== undefined) {
    if (bag === null || typeof bag !== "object" || Array.isArray(bag)) {
      throw new TypeError("ReactiveHashedDictionary options must be an object");
    }
  }
  const hasCustomKeyEquals = bag?.keyEquals !== undefined && bag?.keyEquals !== null;
  const hasCustomKeyHash = bag?.keyHash !== undefined && bag?.keyHash !== null;
  if (hasCustomKeyEquals && typeof bag.keyEquals !== "function") {
    throw new TypeError("keyEquals must be a function");
  }
  if (hasCustomKeyHash && typeof bag.keyHash !== "function") {
    throw new TypeError("keyHash must be a function");
  }
  let valueEquals = Object.is;
  if (bag?.valueEquals !== undefined && bag?.valueEquals !== null) {
    if (typeof bag.valueEquals !== "function") throw new TypeError("valueEquals must be a function");
    valueEquals = bag.valueEquals;
  }
  const keyEquals = hasCustomKeyEquals ? bag.keyEquals : Object.is;
  const keyHash = hasCustomKeyHash ? bag.keyHash : (hasCustomKeyEquals ? () => 0 : defaultHash);
  const registerOptions = bag?.name !== undefined ? { name: bag.name } : undefined;
  return { entries: source, keyEquals, keyHash, valueEquals, registerOptions };
}

function isOptionsObject(value) {
  if (value === null || typeof value !== "object") return false;
  if (typeof value[Symbol.iterator] === "function") return false;
  return true;
}
