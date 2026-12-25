import { Reaction } from "./reaction.js";
import { ReactiveException } from "./errors.js";
import { ChangeKind } from "./reactiveList.js";
import { Register } from "./register.js";
import { ReactiveDictionary } from "./reactiveDictionary.js";
import { SetVersion } from "./reactiveSet.js";

/** Shared empty diff. Never mutated. */
const NO_CHANGES = Object.freeze(/** @type {readonly MultiDictChange[]} */ ([]));

/**
 * One pair change from an older multi-dictionary picture to a newer one.
 * `kind` is `"added"` or `"removed"`. A different instance of an equal value
 * is reported as a removal of the old instance and an addition of the new one.
 * @typedef {object} MultiDictChange
 * @property {"added" | "removed"} kind
 * @property {any} key
 * @property {any} value
 */

/**
 * @typedef {object} Pair
 * @property {any} key
 * @property {any} value
 */

/**
 * @typedef {object} GroupSlot
 * @property {any} key
 * @property {SetVersion} version
 */

/**
 * An immutable picture of the pairs in a {@link ReactiveMultiDictionary}.
 * Pairs are enumerated key by key. Ordered keys come in compare order, and
 * ordered values come in compare order within their key. Reads record nothing.
 */
export class MultiDictVersion {
  /**
   * @param {import("./reactiveDictionary.js").DictionaryVersion} groups
   * @param {number} count
   * @param {object} owner
   */
  constructor(groups, count, owner) {
    if (groups == null || typeof groups.tryGetValue !== "function" || typeof groups.diff !== "function") {
      throw new TypeError("MultiDictVersion groups must be a dictionary picture");
    }
    if (owner == null) throw new TypeError("MultiDictVersion requires an owner");
    /** @type {import("./reactiveDictionary.js").DictionaryVersion} */
    this._groups = groups;
    /** @type {number} */
    this._count = count;
    /** @type {object} */
    this._owner = owner;
    Object.freeze(this);
  }

  /** The number of pairs. Records nothing. */
  get count() {
    return this._count;
  }

  /** The number of keys. Records nothing. */
  get keyCount() {
    return this._groups.count;
  }

  /** The keys, in this picture's order. Records nothing. */
  get keys() {
    return this._groups.keys;
  }

  /**
   * Whether this picture holds `key`. Records nothing. A null key throws.
   * @param {any} key
   * @returns {boolean}
   */
  containsKey(key) {
    return this._groups.containsKey(key);
  }

  /**
   * Whether this picture holds the pair. Records nothing. A null key throws.
   * @param {any} key
   * @param {any} value
   * @returns {boolean}
   */
  contains(key, value) {
    const found = this._groups.tryGetValue(key);
    if (!found.found) return false;
    return found.value.contains(value);
  }

  /**
   * The values stored for `key`, as a {@link SetVersion}. Records nothing.
   * `found` is false when the key is absent. A null key throws.
   * @param {any} key
   * @returns {{ found: boolean, values: SetVersion | undefined }}
   */
  tryGetValues(key) {
    const found = this._groups.tryGetValue(key);
    return { found: found.found, values: found.found ? found.value : undefined };
  }

  /**
   * Net pair changes from `previous` to this picture.
   * Each change is `added` or `removed`. A pair in both pictures is omitted.
   * An equal value held as a different instance is `removed` and then `added`.
   * Changes follow the picture's enumeration order. `null` and `undefined`
   * count as empty. A picture of another multi-dictionary throws
   * {@link ReactiveException}. Diff changes neither picture and records nothing.
   * @param {MultiDictVersion | null | undefined} [previous]
   * @returns {readonly MultiDictChange[]}
   */
  diff(previous) {
    if (previous != null && (!(previous instanceof MultiDictVersion) || previous._owner !== this._owner)) {
      throw new ReactiveException(
        "Versions can only be compared if they come from the same multi-dictionary.",
      );
    }
    if (previous === this) return NO_CHANGES;
    const groupChanges = this._groups.diff(previous == null ? null : previous._groups);
    /** @type {MultiDictChange[]} */
    const changes = [];
    for (const change of groupChanges) {
      if (change.kind === ChangeKind.updated) {
        const steps = change.value.diff(change.previousValue);
        for (const step of steps) {
          if (step.kind === ChangeKind.updated) {
            changes.push(Object.freeze({
              kind: ChangeKind.removed,
              key: change.key,
              value: step.previous,
            }));
            changes.push(Object.freeze({
              kind: ChangeKind.added,
              key: change.key,
              value: step.item,
            }));
          } else {
            changes.push(Object.freeze({
              kind: step.kind,
              key: change.key,
              value: step.item,
            }));
          }
        }
      } else {
        for (const value of change.value) {
          changes.push(Object.freeze({
            kind: change.kind,
            key: change.key,
            value,
          }));
        }
      }
    }
    return changes.length === 0 ? NO_CHANGES : Object.freeze(changes);
  }

  /** Enumerates `[key, value]` pairs, key by key. Records nothing. */
  *[Symbol.iterator]() {
    for (const [key, group] of this._groups) {
      for (const value of group) yield [key, value];
    }
  }
}

/**
 * A reactive dictionary that keeps a set of values for each key.
 * A pair is present or absent. A key is present while at least one value is
 * stored under it, and leaves with its last value.
 *
 * {@link ReactiveMultiDictionary#containsKey} subscribes to that key's presence.
 * {@link ReactiveMultiDictionary#tryGetValues} and {@link ReactiveMultiDictionary#contains}
 * subscribe to the whole group of that key, including when the key is absent:
 * the key appearing or disappearing, or any change to its values, queues the
 * reaction. {@link ReactiveMultiDictionary#entries}, {@link ReactiveMultiDictionary#keys},
 * {@link ReactiveMultiDictionary#count}, {@link ReactiveMultiDictionary#keyCount},
 * and `for...of` subscribe to the whole multi-dictionary.
 *
 * A write that leaves the pairs unchanged stores nothing and notifies nobody.
 * The stored instance of a pair that is added again stays. A null key throws
 * and records nothing. Writes record no read.
 *
 * Pass `keyCompare` or `valueCompare` to order that side. A result of zero is
 * the same key or value, and that compare replaces equality for that side.
 * Otherwise pass `keyEquals` and `valueEquals`, default {@link Object.is}.
 * Enumeration and diff follow that order. There are no weak listeners.
 * @extends Register
 */
export class ReactiveMultiDictionary extends Register {
  /** The picture class, {@link MultiDictVersion}. */
  static Version = MultiDictVersion;

  /**
   * An empty multi-dictionary, or one holding `pairs`.
   * Each pair is a `[key, value]` pair or a `{ key, value }` object. A repeated
   * pair keeps the first value instance. Construction notifies nobody.
   * A null sequence, or a null key, throws.
   * @param {Iterable<[any, any] | { key: any, value: any }> | { name?: string, keyEquals?: (a: any, b: any) => boolean, valueEquals?: (a: any, b: any) => boolean, keyCompare?: (a: any, b: any) => number, valueCompare?: (a: any, b: any) => number } | null | undefined} [pairs]
   * @param {{ name?: string, keyEquals?: (a: any, b: any) => boolean, valueEquals?: (a: any, b: any) => boolean, keyCompare?: (a: any, b: any) => number, valueCompare?: (a: any, b: any) => number }} [options]
   */
  constructor(pairs, options) {
    const spec = normalizeConstruction(pairs, options);
    super(undefined, spec.registerOptions);
    /** @type {((a: any, b: any) => number) | null} */
    this._keyCompare = spec.keyCompare;
    /** @type {((a: any, b: any) => number) | null} */
    this._valueCompare = spec.valueCompare;
    /** @type {import("./reactiveSet.js").MemberMatch} */
    this._valueMatch = Object.freeze({
      equals: spec.valueEquals ?? Object.is,
      compare: spec.valueCompare,
    });
    /** @type {import("./reactiveSet.js").KeyMatch | { equals: (a: any, b: any) => boolean, compare: ((a: any, b: any) => number) | null }} */
    this._keyMatch = Object.freeze({
      equals: spec.keyEquals ?? Object.is,
      compare: spec.keyCompare,
    });
    /** @type {ReactiveDictionary} */
    this._map = new ReactiveDictionary(undefined, {
      keyEquals: this._keyMatch.equals,
      valueEquals: Object.is,
      compare: spec.keyCompare ?? undefined,
    });
    /** @type {SetVersion} */
    this._emptyGroup = new SetVersion([], this._valueMatch, this, null);
    /** @type {MultiDictVersion} */
    this._emptyPicture = new MultiDictVersion(
      Reaction.pause(() => this._map.entries),
      0,
      this,
    );
    /** @type {MultiDictVersion} */
    this._picture = this._emptyPicture;
    /** @type {number} */
    this._count = 0;
    if (spec.pairs !== undefined) {
      const groups = this._collect(spec.pairs);
      if (groups.length > 0) {
        this._map.apply(groups.map((group) => ({
          kind: ChangeKind.added,
          key: group.key,
          value: group.version,
        })));
        this._adopt();
      }
    }
    this._value = this._picture;
  }

  /**
   * True when `keyCompare` orders the keys. Fixed at construction. Records nothing.
   * @returns {boolean}
   */
  get keysSorted() {
    return this._keyCompare != null;
  }

  /**
   * True when `valueCompare` orders the values of each key.
   * Fixed at construction. Records nothing.
   * @returns {boolean}
   */
  get valuesSorted() {
    return this._valueCompare != null;
  }

  /**
   * A multi-dictionary picture is read with {@link ReactiveMultiDictionary#entries}.
   * @returns {never}
   */
  get value() {
    throw new TypeError("A reactive multi-dictionary has no value. Read entries.");
  }

  /**
   * A multi-dictionary picture is not assigned.
   * @param {never} _ignored
   */
  set value(_ignored) {
    throw new TypeError(
      "A reactive multi-dictionary has no value. Change pairs with add, remove, set, or apply.",
    );
  }

  /**
   * The current picture of every pair. Reading it subscribes to the whole
   * multi-dictionary. The same picture object is returned until the pairs change.
   * @returns {MultiDictVersion}
   */
  get entries() {
    this.recordRead();
    return this._picture;
  }

  /**
   * The number of pairs. Reading it subscribes to the whole multi-dictionary.
   * @returns {number}
   */
  get count() {
    this.recordRead();
    return this._count;
  }

  /**
   * The number of keys. Reading it subscribes to the whole multi-dictionary.
   * @returns {number}
   */
  get keyCount() {
    this.recordRead();
    return this._picture.keyCount;
  }

  /**
   * The keys of the current picture. Reading them subscribes to the whole
   * multi-dictionary.
   * @returns {readonly any[]}
   */
  get keys() {
    return this.entries.keys;
  }

  /**
   * Whether `key` holds at least one value.
   * Inside a reaction this subscribes to that key's presence, including when
   * it is absent. The key appearing or disappearing queues the reaction.
   * Adding or removing a value that leaves the key present does not. A null
   * key throws and records nothing.
   * @param {any} key
   * @returns {boolean}
   */
  containsKey(key) {
    return this._map.containsKey(key);
  }

  /**
   * The values stored for `key`, as a {@link SetVersion}.
   * Inside a reaction this subscribes to that key's whole group, including
   * when the key is absent. Any change to the group queues the reaction.
   * A null key throws and records nothing.
   * @param {any} key
   * @returns {{ found: boolean, values: SetVersion | undefined }}
   */
  tryGetValues(key) {
    const found = this._map.tryGetValue(key);
    return { found: found.found, values: found.found ? found.value : undefined };
  }

  /**
   * Whether the pair is present.
   * Inside a reaction this subscribes to that key's whole group, including a
   * change to a value other than `value`. A null key throws and records nothing.
   * @param {any} key
   * @param {any} value
   * @returns {boolean}
   */
  contains(key, value) {
    const found = this._map.tryGetValue(key);
    if (!found.found) return false;
    return found.value.contains(value);
  }

  /**
   * Adds the pair when it is absent. Records no read.
   * An equal value already stored under the key stays in place, and nothing is triggered.
   * @param {any} key
   * @param {any} value
   * @returns {boolean}
   */
  add(key, value) {
    requireKey(key);
    const found = Reaction.pause(() => this._map.tryGetValue(key));
    const group = found.found ? found.value : this._emptyGroup;
    const next = group._added(value);
    if (next === group) return false;
    const wrote = found.found ? this._map.setValue(key, next) : this._map.add(key, next);
    if (!wrote) return false;
    this._adopt();
    this.triggerReactions();
    return true;
  }

  /**
   * Removes every value under `key`, or one pair when `value` is passed.
   * `remove(key)` drops the key. `remove(key, value)` drops that pair, and the
   * key leaves with its last value. Pass `undefined` as `value` to remove a
   * stored `undefined`. Records no read.
   * @param {any} key
   * @param {any} [value]
   * @returns {boolean}
   */
  remove(key, value) {
    if (arguments.length < 2) return this._removeKey(key);
    return this._removePair(key, value);
  }

  /**
   * Removes every pair. Records no read.
   * On an empty multi-dictionary it notifies nobody.
   */
  clear() {
    if (this._count === 0) return;
    this._map.clear();
    this._count = 0;
    this._picture = this._emptyPicture;
    this._value = this._picture;
    this.triggerReactions();
  }

  /**
   * Makes the pairs equal to `pairs` in one write.
   * The stored instance of a pair already present stays. Whole-collection reads
   * run once, presence reads run for keys added or removed, and group reads run
   * for keys whose values changed. Records no read. A null sequence or a null
   * key throws.
   * @param {Iterable<[any, any] | { key: any, value: any }> | null} pairs
   * @returns {boolean}
   */
  set(pairs) {
    const desired = this._collect(pairs);
    const current = Reaction.pause(() => this._map.entries);
    /** @type {GroupSlot[]} */
    const aligned = [];
    for (const slot of desired) {
      const found = current.tryGetValue(slot.key);
      aligned.push(found.found
        ? { key: slot.key, version: alignGroup(found.value, slot.version) }
        : slot);
    }
    return this._commitGroups(aligned, true);
  }

  /**
   * Executes `changes` as a recipe, in one write.
   * `removed` steps run first, then `added`. An `updated` step throws
   * {@link ReactiveException}. A `removed` of an absent pair, or an `added` of
   * a present pair, throws and leaves the multi-dictionary unchanged. Records
   * no read.
   * @param {Iterable<MultiDictChange> | null} changes
   * @returns {boolean}
   */
  apply(changes) {
    const recipe = readChanges(changes);
    /** @type {GroupSlot[]} */
    const working = [];
    const current = Reaction.pause(() => this._map.entries);
    for (const [key, version] of current) working.push({ key, version });
    for (const change of recipe) {
      if (change.kind !== ChangeKind.removed) continue;
      const slot = findGroup(working, change.key, this._keyMatch);
      const group = slot == null ? this._emptyGroup : slot.version;
      const next = group._removed(change.value);
      if (next === group) {
        throw new ReactiveException("Apply cannot remove a pair that is not in the multi-dictionary.");
      }
      if (slot == null) working.push({ key: change.key, version: next });
      else slot.version = next;
    }
    for (const change of recipe) {
      if (change.kind !== ChangeKind.added) continue;
      let slot = findGroup(working, change.key, this._keyMatch);
      if (slot == null) {
        slot = { key: change.key, version: this._emptyGroup };
        working.push(slot);
      }
      if (slot.version.contains(change.value)) {
        throw new ReactiveException("Apply cannot add a pair that is already in the multi-dictionary.");
      }
      slot.version = slot.version._added(change.value);
    }
    return this._commitGroups(working, false);
  }

  /**
   * Enumerates the current pairs, key by key.
   * Reading the iterator subscribes to the whole multi-dictionary.
   */
  [Symbol.iterator]() {
    return this.entries[Symbol.iterator]();
  }

  /**
   * Whole-collection replacement through the register is not supported.
   * Use {@link ReactiveMultiDictionary#set}.
   * @returns {never}
   */
  setValue() {
    throw new TypeError("Use set(pairs) to replace the pairs of a multi-dictionary.");
  }

  /**
   * Whole-collection replacement through the register is not supported.
   * Use {@link ReactiveMultiDictionary#set}.
   * @returns {never}
   */
  exchange() {
    throw new TypeError("Use set(pairs) to replace the pairs of a multi-dictionary.");
  }

  /**
   * @param {any} key
   * @returns {boolean}
   */
  _removeKey(key) {
    requireKey(key);
    const found = Reaction.pause(() => this._map.tryGetValue(key));
    if (!found.found) return false;
    if (!this._map.remove(key)) return false;
    this._adopt();
    this.triggerReactions();
    return true;
  }

  /**
   * @param {any} key
   * @param {any} value
   * @returns {boolean}
   */
  _removePair(key, value) {
    requireKey(key);
    const found = Reaction.pause(() => this._map.tryGetValue(key));
    if (!found.found) return false;
    const next = found.value._removed(value);
    if (next === found.value) return false;
    if (next.count === 0) this._map.remove(key);
    else this._map.setValue(key, next);
    this._adopt();
    this.triggerReactions();
    return true;
  }

  /**
   * Publishes `groups` when they differ from the current pairs.
   * `replace` drops keys that are absent from `groups`. Apply leaves keys the
   * recipe did not mention where they are, including an empty slot only when
   * the recipe emptied it.
   * @param {readonly GroupSlot[]} groups
   * @param {boolean} replace
   * @returns {boolean}
   */
  _commitGroups(groups, replace) {
    const current = Reaction.pause(() => this._map.entries);
    /** @type {import("./reactiveDictionary.js").DictChange[]} */
    const changes = [];
    for (const [key, stored] of current) {
      const slot = findGroup(groups, key, this._keyMatch);
      if (slot == null || slot.version.count === 0) {
        if (slot == null && !replace) continue;
        changes.push({ kind: ChangeKind.removed, key, value: stored });
        continue;
      }
      if (slot.version !== stored && slot.version.diff(stored).length !== 0) {
        changes.push({ kind: ChangeKind.updated, key, value: slot.version });
      }
    }
    for (const slot of groups) {
      if (slot.version.count === 0) continue;
      if (!current.containsKey(slot.key)) {
        changes.push({ kind: ChangeKind.added, key: slot.key, value: slot.version });
      }
    }
    if (changes.length === 0) return false;
    if (!this._map.apply(changes)) return false;
    this._adopt();
    this.triggerReactions();
    return true;
  }

  /**
   * @param {Iterable<any> | null} pairs
   * @returns {GroupSlot[]}
   */
  _collect(pairs) {
    if (pairs == null) throw new TypeError("pairs must not be null");
    if (typeof pairs[Symbol.iterator] !== "function") {
      throw new TypeError("pairs must be iterable");
    }
    /** @type {GroupSlot[]} */
    const groups = [];
    for (const pair of pairs) {
      const entry = readPair(pair);
      requireKey(entry.key);
      let slot = findGroup(groups, entry.key, this._keyMatch);
      if (slot == null) {
        slot = { key: entry.key, version: this._emptyGroup };
        groups.push(slot);
      }
      slot.version = slot.version._added(entry.value);
    }
    return groups;
  }

  _adopt() {
    const groups = Reaction.pause(() => this._map.entries);
    let count = 0;
    for (const group of groups.values) count += group.count;
    this._count = count;
    this._picture = count === 0 ? this._emptyPicture : new MultiDictVersion(groups, count, this);
    this._value = this._picture;
  }
}

/**
 * @param {any} pairs
 * @param {any} options
 */
function normalizeConstruction(pairs, options) {
  let source = pairs;
  let bag = options;
  if (options === undefined && isOptionsObject(pairs)) {
    source = undefined;
    bag = pairs;
  }
  if (bag != null && (typeof bag !== "object" || Array.isArray(bag))) {
    throw new TypeError("ReactiveMultiDictionary options must be an object");
  }
  if (source === null) throw new TypeError("ReactiveMultiDictionary pairs must not be null");
  if (source !== undefined && typeof source[Symbol.iterator] !== "function") {
    throw new TypeError("ReactiveMultiDictionary pairs must be iterable");
  }
  const keyEquals = optionalFunction(bag?.keyEquals, "keyEquals");
  const valueEquals = optionalFunction(bag?.valueEquals, "valueEquals");
  const keyCompare = optionalFunction(bag?.keyCompare, "keyCompare");
  const valueCompare = optionalFunction(bag?.valueCompare, "valueCompare");
  /** @type {{ name?: string } | undefined} */
  const registerOptions = bag?.name === undefined ? undefined : { name: bag.name };
  return {
    pairs: source,
    keyEquals,
    valueEquals,
    keyCompare,
    valueCompare,
    registerOptions,
  };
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
 * @param {any} key
 */
function requireKey(key) {
  if (key === null) throw new TypeError("key must not be null");
}

/**
 * @param {any} pair
 * @returns {Pair}
 */
function readPair(pair) {
  if (Array.isArray(pair)) {
    if (pair.length < 2) throw new TypeError("a pair must be a [key, value] entry");
    return { key: pair[0], value: pair[1] };
  }
  if (pair != null && typeof pair === "object" && Object.hasOwn(pair, "key")) {
    return { key: pair.key, value: pair.value };
  }
  throw new TypeError("a pair must be a [key, value] entry");
}

/**
 * @param {Iterable<MultiDictChange> | null} changes
 * @returns {MultiDictChange[]}
 */
function readChanges(changes) {
  if (changes == null) throw new TypeError("changes must not be null");
  if (typeof changes[Symbol.iterator] !== "function") {
    throw new TypeError("changes must be iterable");
  }
  /** @type {MultiDictChange[]} */
  const recipe = [];
  for (const change of changes) {
    if (change == null || typeof change !== "object") {
      throw new TypeError("a change must be an object");
    }
    requireKey(change.key);
    if (change.kind === ChangeKind.updated) {
      throw new ReactiveException("Apply cannot use an Updated change.");
    }
    if (change.kind !== ChangeKind.added && change.kind !== ChangeKind.removed) {
      throw new ReactiveException("Apply cannot use an unrecognised change.");
    }
    recipe.push(change);
  }
  return recipe;
}

/**
 * Keeps the stored instance of every value that `desired` still contains.
 * Values only in `desired` are added. `desired` itself is left as it is.
 * @param {SetVersion} stored
 * @param {SetVersion} desired
 * @returns {SetVersion}
 */
function alignGroup(stored, desired) {
  let next = stored;
  for (const old of stored) {
    if (!desired.contains(old)) next = next._removed(old);
  }
  for (const value of desired) next = next._added(value);
  return next;
}

/**
 * @param {readonly GroupSlot[]} groups
 * @param {any} key
 * @param {{ equals: (a: any, b: any) => boolean, compare: ((a: any, b: any) => number) | null }} keys
 * @returns {GroupSlot | null}
 */
function findGroup(groups, key, keys) {
  for (let i = 0; i < groups.length; i++) {
    if (keys.compare != null) {
      if (keys.compare(key, groups[i].key) === 0) return groups[i];
    } else if (keys.equals(key, groups[i].key)) {
      return groups[i];
    }
  }
  return null;
}
