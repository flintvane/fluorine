/**
 * Persistent 32-way Hash Array Mapped Trie (HAMT).
 * Supports arbitrary 32-bit hashes (including negative or constant hashes),
 * hash collisions, structural sharing, and O(changed) subtree-skipping diff.
 */

const objectHashes = new WeakMap();
let nextObjectHash = 1;

/**
 * Default 32-bit hash consistent with Object.is.
 * @param {any} value
 * @returns {number} Unsigned 32-bit integer.
 */
export function defaultHash(value) {
  if (value === null) return 0x9e3779b1;
  if (value === undefined) return 0x85ebca77;
  const type = typeof value;
  if (type === "boolean") return value ? 0x27d4eb2f : 0x165667b1;
  if (type === "number") {
    if (Number.isNaN(value)) return 0x7fc00001;
    if (value === 0) return Object.is(value, -0) ? 0x80000000 : 0;
    if (Number.isInteger(value) && value >= -2147483648 && value <= 2147483647) {
      return mix32(value | 0);
    }
    return hashString("n:" + String(value));
  }
  if (type === "string") return hashString(value);
  if (type === "bigint") return hashString("b:" + value.toString(16));
  if (type === "symbol") return hashString("s:" + String(value));
  let h = objectHashes.get(value);
  if (h === undefined) {
    h = mix32(nextObjectHash++);
    objectHashes.set(value, h);
  }
  return h;
}

/**
 * Normalizes any custom hash result to an unsigned 32-bit integer.
 * @param {number} h
 * @returns {number}
 */
export function normalizeHash(h) {
  return (h | 0) >>> 0;
}

/** @param {number} x */
function mix32(x) {
  let h = x >>> 0;
  h = Math.imul(h ^ (h >>> 16), 0x85ebca6b) >>> 0;
  h = Math.imul(h ^ (h >>> 13), 0xc2b2ae35) >>> 0;
  return (h ^ (h >>> 16)) >>> 0;
}

/** @param {string} str */
function hashString(str) {
  let h = 0x811c9dc5;
  for (let i = 0; i < str.length; i++) {
    h ^= str.charCodeAt(i);
    h = Math.imul(h, 0x01000193) >>> 0;
  }
  return h >>> 0;
}

/** @param {number} x */
function popcount32(x) {
  let v = x >>> 0;
  v = v - ((v >>> 1) & 0x55555555);
  v = (v & 0x33333333) + ((v >>> 2) & 0x33333333);
  return (Math.imul((v + (v >>> 4)) & 0x0f0f0f0f, 0x01010101) >>> 24);
}

/** @param {number} hash @param {number} shift */
function bitFor(hash, shift) {
  return (1 << ((hash >>> shift) & 31)) >>> 0;
}

/** @param {number} bitmap @param {number} bit */
function slotFor(bitmap, bit) {
  return popcount32((bitmap & (bit - 1)) >>> 0);
}

/** A leaf node holding one hashed entry in a persistent hash trie. */
export class Leaf {
  /** @param {number} hash @param {any} entry */
  constructor(hash, entry) {
    this.hash = hash >>> 0;
    this.entry = entry;
    this.count = 1;
    Object.freeze(this);
  }
}

/** A collision node holding distinct entries that share the same 32-bit hash. */
export class Collision {
  /** @param {number} hash @param {readonly any[]} entries */
  constructor(hash, entries) {
    this.hash = hash >>> 0;
    this.entries = entries;
    this.count = entries.length;
    Object.freeze(this.entries);
    Object.freeze(this);
  }
}

/** An internal bitmap-indexed branch node holding up to 32 child nodes. */
export class Branch {
  /** @param {number} bitmap @param {readonly (Leaf | Collision | Branch)[]} children */
  constructor(bitmap, children) {
    this.bitmap = bitmap >>> 0;
    this.children = children;
    let count = 0;
    for (let i = 0; i < children.length; i++) count += children[i].count;
    this.count = count;
    Object.freeze(this.children);
    Object.freeze(this);
  }
}

/**
 * @param {Leaf | Collision | Branch | null} root
 * @param {number} hash
 * @param {any} key
 * @param {(entry: any) => any} keyOf
 * @param {(candidate: any, stored: any) => boolean} equals
 * @returns {{ found: boolean, entry: any }}
 */
export function find(root, hash, key, keyOf, equals) {
  return findAt(root, hash >>> 0, key, 0, keyOf, equals);
}

/**
 * @param {Leaf | Collision | Branch | null} node
 * @param {number} hash
 * @param {any} key
 * @param {number} shift
 * @param {(entry: any) => any} keyOf
 * @param {(candidate: any, stored: any) => boolean} equals
 * @returns {{ found: boolean, entry: any }}
 */
function findAt(node, hash, key, shift, keyOf, equals) {
  let cur = node;
  let sh = shift;
  while (cur !== null) {
    if (cur instanceof Leaf) {
      if (cur.hash === hash && equals(key, keyOf(cur.entry))) {
        return { found: true, entry: cur.entry };
      }
      return { found: false, entry: undefined };
    }
    if (cur instanceof Collision) {
      if (cur.hash !== hash) return { found: false, entry: undefined };
      const entries = cur.entries;
      for (let i = 0; i < entries.length; i++) {
        if (equals(key, keyOf(entries[i]))) {
          return { found: true, entry: entries[i] };
        }
      }
      return { found: false, entry: undefined };
    }
    const bit = bitFor(hash, sh);
    if ((cur.bitmap & bit) === 0) return { found: false, entry: undefined };
    cur = cur.children[slotFor(cur.bitmap, bit)];
    sh += 5;
  }
  return { found: false, entry: undefined };
}

/**
 * @param {Leaf | Collision | Branch | null} root
 * @param {number} hash
 * @param {any} entry
 * @param {(entry: any) => any} keyOf
 * @param {(candidate: any, stored: any) => boolean} equals
 * @param {((existing: any, incoming: any) => { replace: boolean, stored: any }) | null} [replace]
 * @returns {{ root: Leaf | Collision | Branch, changed: boolean, inserted: boolean, previous: any }}
 */
export function add(root, hash, entry, keyOf, equals, replace = null) {
  const h = hash >>> 0;
  if (root === null) {
    return { root: new Leaf(h, entry), changed: true, inserted: true, previous: undefined };
  }
  return addAt(root, h, entry, 0, keyOf, equals, replace);
}

/**
 * @param {Leaf | Collision | Branch} node
 * @param {number} hash
 * @param {any} entry
 * @param {number} shift
 * @param {(entry: any) => any} keyOf
 * @param {(candidate: any, stored: any) => boolean} equals
 * @param {((existing: any, incoming: any) => { replace: boolean, stored: any }) | null} replace
 * @returns {{ root: Leaf | Collision | Branch, changed: boolean, inserted: boolean, previous: any }}
 */
function addAt(node, hash, entry, shift, keyOf, equals, replace) {
  if (node instanceof Leaf) {
    if (node.hash === hash) {
      if (equals(keyOf(entry), keyOf(node.entry))) {
        if (replace === null) {
          return { root: node, changed: false, inserted: false, previous: node.entry };
        }
        const decision = replace(node.entry, entry);
        if (!decision.replace) {
          return { root: node, changed: false, inserted: false, previous: node.entry };
        }
        return { root: new Leaf(hash, decision.stored), changed: true, inserted: false, previous: node.entry };
      }
      return { root: new Collision(hash, [node.entry, entry]), changed: true, inserted: true, previous: undefined };
    }
    return {
      root: makeBranch(node.hash, node, hash, new Leaf(hash, entry), shift),
      changed: true,
      inserted: true,
      previous: undefined,
    };
  }

  if (node instanceof Collision) {
    if (node.hash === hash) {
      const entries = node.entries;
      const incomingKey = keyOf(entry);
      for (let i = 0; i < entries.length; i++) {
        if (equals(incomingKey, keyOf(entries[i]))) {
          if (replace === null) {
            return { root: node, changed: false, inserted: false, previous: entries[i] };
          }
          const decision = replace(entries[i], entry);
          if (!decision.replace) {
            return { root: node, changed: false, inserted: false, previous: entries[i] };
          }
          const copy = entries.slice();
          copy[i] = decision.stored;
          return { root: new Collision(hash, copy), changed: true, inserted: false, previous: entries[i] };
        }
      }
      return {
        root: new Collision(hash, [...entries, entry]),
        changed: true,
        inserted: true,
        previous: undefined,
      };
    }
    return {
      root: makeBranch(node.hash, node, hash, new Leaf(hash, entry), shift),
      changed: true,
      inserted: true,
      previous: undefined,
    };
  }

  const bit = bitFor(hash, shift);
  const idx = slotFor(node.bitmap, bit);
  if ((node.bitmap & bit) === 0) {
    const copy = node.children.slice();
    copy.splice(idx, 0, new Leaf(hash, entry));
    return {
      root: new Branch((node.bitmap | bit) >>> 0, copy),
      changed: true,
      inserted: true,
      previous: undefined,
    };
  }
  const sub = addAt(node.children[idx], hash, entry, shift + 5, keyOf, equals, replace);
  if (!sub.changed) {
    return { root: node, changed: false, inserted: false, previous: sub.previous };
  }
  const copy = node.children.slice();
  copy[idx] = sub.root;
  return { root: new Branch(node.bitmap, copy), changed: true, inserted: sub.inserted, previous: sub.previous };
}

/**
 * @param {number} h1
 * @param {Leaf | Collision} n1
 * @param {number} h2
 * @param {Leaf} n2
 * @param {number} shift
 * @returns {Branch}
 */
function makeBranch(h1, n1, h2, n2, shift) {
  const b1 = bitFor(h1, shift);
  const b2 = bitFor(h2, shift);
  if (b1 === b2) {
    return new Branch(b1, [makeBranch(h1, n1, h2, n2, shift + 5)]);
  }
  return b1 < b2
    ? new Branch((b1 | b2) >>> 0, [n1, n2])
    : new Branch((b1 | b2) >>> 0, [n2, n1]);
}

/**
 * @param {Leaf | Collision | Branch | null} root
 * @param {number} hash
 * @param {any} key
 * @param {(entry: any) => any} keyOf
 * @param {(candidate: any, stored: any) => boolean} equals
 * @returns {{ root: Leaf | Collision | Branch | null, removed: boolean, removedEntry: any }}
 */
export function remove(root, hash, key, keyOf, equals) {
  if (root === null) return { root: null, removed: false, removedEntry: undefined };
  return removeAt(root, hash >>> 0, key, 0, keyOf, equals);
}

/**
 * @param {Leaf | Collision | Branch} node
 * @param {number} hash
 * @param {any} key
 * @param {number} shift
 * @param {(entry: any) => any} keyOf
 * @param {(candidate: any, stored: any) => boolean} equals
 * @returns {{ root: Leaf | Collision | Branch | null, removed: boolean, removedEntry: any }}
 */
function removeAt(node, hash, key, shift, keyOf, equals) {
  if (node instanceof Leaf) {
    if (node.hash === hash && equals(key, keyOf(node.entry))) {
      return { root: null, removed: true, removedEntry: node.entry };
    }
    return { root: node, removed: false, removedEntry: undefined };
  }

  if (node instanceof Collision) {
    if (node.hash !== hash) return { root: node, removed: false, removedEntry: undefined };
    const entries = node.entries;
    for (let i = 0; i < entries.length; i++) {
      if (equals(key, keyOf(entries[i]))) {
        const removedEntry = entries[i];
        if (entries.length === 2) {
          return { root: new Leaf(hash, entries[1 - i]), removed: true, removedEntry };
        }
        const copy = entries.slice();
        copy.splice(i, 1);
        return { root: new Collision(hash, copy), removed: true, removedEntry };
      }
    }
    return { root: node, removed: false, removedEntry: undefined };
  }

  const bit = bitFor(hash, shift);
  if ((node.bitmap & bit) === 0) return { root: node, removed: false, removedEntry: undefined };
  const idx = slotFor(node.bitmap, bit);
  const sub = removeAt(node.children[idx], hash, key, shift + 5, keyOf, equals);
  if (!sub.removed) return { root: node, removed: false, removedEntry: undefined };

  if (sub.root === null) {
    if (node.children.length === 1) {
      return { root: null, removed: true, removedEntry: sub.removedEntry };
    }
    const nextBitmap = (node.bitmap & ~bit) >>> 0;
    const copy = node.children.slice();
    copy.splice(idx, 1);
    if (copy.length === 1 && !(copy[0] instanceof Branch)) {
      return { root: copy[0], removed: true, removedEntry: sub.removedEntry };
    }
    return { root: new Branch(nextBitmap, copy), removed: true, removedEntry: sub.removedEntry };
  }

  const copy = node.children.slice();
  copy[idx] = sub.root;
  return { root: new Branch(node.bitmap, copy), removed: true, removedEntry: sub.removedEntry };
}

/**
 * Yields all stored entries in trie order.
 * @param {Leaf | Collision | Branch | null} root
 * @returns {Generator<any, void, void>}
 */
export function* iterate(root) {
  if (root === null) return;
  if (root instanceof Leaf) {
    yield root.entry;
    return;
  }
  if (root instanceof Collision) {
    for (let i = 0; i < root.entries.length; i++) yield root.entries[i];
    return;
  }
  for (let i = 0; i < root.children.length; i++) {
    yield* iterate(root.children[i]);
  }
}

/**
 * Diffs two HAMT roots, skipping identical shared subtrees in O(1).
 * @param {Leaf | Collision | Branch | null} older
 * @param {Leaf | Collision | Branch | null} newer
 * @param {(entry: any) => any} keyOf
 * @param {(candidate: any, stored: any) => boolean} equals
 * @param {(entry: any) => void} onAdded
 * @param {(entry: any) => void} onRemoved
 * @param {(olderEntry: any, newerEntry: any) => void} onMatched
 */
export function diff(older, newer, keyOf, equals, onAdded, onRemoved, onMatched) {
  diffAt(older, newer, 0, keyOf, equals, onAdded, onRemoved, onMatched);
}

/**
 * @param {Leaf | Collision | Branch | null} older
 * @param {Leaf | Collision | Branch | null} newer
 * @param {number} shift
 * @param {(entry: any) => any} keyOf
 * @param {(candidate: any, stored: any) => boolean} equals
 * @param {(entry: any) => void} onAdded
 * @param {(entry: any) => void} onRemoved
 * @param {(olderEntry: any, newerEntry: any) => void} onMatched
 */
function diffAt(older, newer, shift, keyOf, equals, onAdded, onRemoved, onMatched) {
  if (older === newer) return;
  if (older === null) {
    for (const e of iterate(newer)) onAdded(e);
    return;
  }
  if (newer === null) {
    for (const e of iterate(older)) onRemoved(e);
    return;
  }

  if (older instanceof Branch && newer instanceof Branch) {
    const union = (older.bitmap | newer.bitmap) >>> 0;
    let oi = 0;
    let ni = 0;
    for (let bitIdx = 0; bitIdx < 32; bitIdx++) {
      const bit = (1 << bitIdx) >>> 0;
      if ((union & bit) === 0) continue;
      const inOld = (older.bitmap & bit) !== 0;
      const inNew = (newer.bitmap & bit) !== 0;
      const oc = inOld ? older.children[oi++] : null;
      const nc = inNew ? newer.children[ni++] : null;
      if (oc === nc) continue;
      diffAt(oc, nc, shift + 5, keyOf, equals, onAdded, onRemoved, onMatched);
    }
    return;
  }

  if (older instanceof Leaf && newer instanceof Leaf) {
    if (older.hash === newer.hash && equals(keyOf(older.entry), keyOf(newer.entry))) {
      onMatched(older.entry, newer.entry);
    } else {
      onRemoved(older.entry);
      onAdded(newer.entry);
    }
    return;
  }

  if (!(older instanceof Branch) && newer instanceof Branch) {
    // older is Leaf or Collision; newer is Branch
    const oldEntries = older instanceof Leaf ? [older.entry] : older.entries;
    const matchedNew = [];
    for (let i = 0; i < oldEntries.length; i++) {
      const oe = oldEntries[i];
      const res = findAt(newer, older.hash, keyOf(oe), shift, keyOf, equals);
      if (res.found) {
        onMatched(oe, res.entry);
        matchedNew.push(res.entry);
      } else {
        onRemoved(oe);
      }
    }
    for (const ne of iterate(newer)) {
      let alreadyMatched = false;
      for (let i = 0; i < matchedNew.length; i++) {
        if (Object.is(matchedNew[i], ne)) {
          alreadyMatched = true;
          break;
        }
      }
      if (!alreadyMatched) onAdded(ne);
    }
    return;
  }

  if (older instanceof Branch && !(newer instanceof Branch)) {
    // older is Branch; newer is Leaf or Collision
    const newEntries = newer instanceof Leaf ? [newer.entry] : newer.entries;
    const matchedOld = [];
    for (let i = 0; i < newEntries.length; i++) {
      const ne = newEntries[i];
      const res = findAt(older, newer.hash, keyOf(ne), shift, keyOf, equals);
      if (res.found) {
        onMatched(res.entry, ne);
        matchedOld.push(res.entry);
      } else {
        onAdded(ne);
      }
    }
    for (const oe of iterate(older)) {
      let alreadyMatched = false;
      for (let i = 0; i < matchedOld.length; i++) {
        if (Object.is(matchedOld[i], oe)) {
          alreadyMatched = true;
          break;
        }
      }
      if (!alreadyMatched) onRemoved(oe);
    }
    return;
  }

  // Remaining case: Leaf/Collision vs Collision (both non-Branch)
  const oldEntries = older instanceof Leaf ? [older.entry] : older.entries;
  const newEntries = newer instanceof Leaf ? [newer.entry] : newer.entries;
  if (older.hash !== newer.hash) {
    for (const oe of oldEntries) onRemoved(oe);
    for (const ne of newEntries) onAdded(ne);
    return;
  }
  const matched = new Array(newEntries.length).fill(false);
  for (let i = 0; i < oldEntries.length; i++) {
    const oe = oldEntries[i];
    const ok = keyOf(oe);
    let foundIdx = -1;
    for (let j = 0; j < newEntries.length; j++) {
      if (!matched[j] && equals(ok, keyOf(newEntries[j]))) {
        foundIdx = j;
        break;
      }
    }
    if (foundIdx >= 0) {
      matched[foundIdx] = true;
      onMatched(oe, newEntries[foundIdx]);
    } else {
      onRemoved(oe);
    }
  }
  for (let j = 0; j < newEntries.length; j++) {
    if (!matched[j]) onAdded(newEntries[j]);
  }
}
