/**
 * Persistent B+ tree ordered by a compare function.
 * Leaves hold 1..5 items; branches hold 2..5 children (root may hold 2..5).
 * Path copying shares untouched blocks so diff can skip identical subtrees in O(1).
 */

/** Maximum number of items stored in a single leaf or children in a branch. */
export const MAX_ITEMS = 5;
const MIN_ITEMS = 2;

/**
 * Default ordering for sorted collections when no custom compare is given.
 * null sorts first, then undefined, then natural JS < / > ordering.
 * @param {any} a
 * @param {any} b
 * @returns {number}
 */
export function defaultCompare(a, b) {
  if (Object.is(a, b)) return 0;
  if (a === null) return b === null ? 0 : -1;
  if (b === null) return 1;
  if (a === undefined) return b === undefined ? 0 : -1;
  if (b === undefined) return 1;
  if (typeof a === "number" && typeof b === "number") {
    if (Number.isNaN(a)) return Number.isNaN(b) ? 0 : -1;
    if (Number.isNaN(b)) return 1;
    return a < b ? -1 : a > b ? 1 : 0;
  }
  if (a < b) return -1;
  if (a > b) return 1;
  return 0;
}

/** A leaf block holding sorted items in a persistent B+ tree. */
export class Leaf {
  /** @param {readonly any[]} items */
  constructor(items) {
    this.items = items;
    this.count = items.length;
    this.first = items[0];
    this.last = items[items.length - 1];
    Object.freeze(this.items);
    Object.freeze(this);
  }
}

/** An internal branch block holding child blocks and cached item count. */
export class Branch {
  /** @param {readonly (Leaf | Branch)[]} children */
  constructor(children) {
    this.children = children;
    let count = 0;
    for (let i = 0; i < children.length; i++) count += children[i].count;
    this.count = count;
    this.first = children[0].first;
    this.last = children[children.length - 1].last;
    Object.freeze(this.children);
    Object.freeze(this);
  }
}

/**
 * @param {Leaf | Branch | null} root
 * @param {any} target
 * @param {(a: any, b: any) => number} compare
 * @returns {{ found: boolean, item: any }}
 */
export function find(root, target, compare) {
  let node = root;
  while (node !== null) {
    if (node instanceof Leaf) {
      const items = node.items;
      let lo = 0;
      let hi = items.length - 1;
      while (lo <= hi) {
        const mid = (lo + hi) >>> 1;
        const c = compare(target, items[mid]);
        if (c === 0) return { found: true, item: items[mid] };
        if (c < 0) hi = mid - 1;
        else lo = mid + 1;
      }
      return { found: false, item: undefined };
    }
    const children = node.children;
    let idx = children.length - 1;
    for (let i = 0; i < children.length - 1; i++) {
      if (compare(target, children[i].last) <= 0) {
        idx = i;
        break;
      }
    }
    node = children[idx];
  }
  return { found: false, item: undefined };
}

/**
 * Inserts or optionally replaces an item.
 * @param {Leaf | Branch | null} root
 * @param {any} item
 * @param {(a: any, b: any) => number} compare
 * @param {((existing: any, incoming: any) => { replace: boolean, stored: any }) | null} [replace]
 * @returns {{ root: Leaf | Branch, changed: boolean, inserted: boolean, previous: any }}
 */
export function add(root, item, compare, replace = null) {
  if (root === null) {
    return { root: new Leaf([item]), changed: true, inserted: true, previous: undefined };
  }
  const res = addNode(root, item, compare, replace);
  if (!res.changed) {
    return { root, changed: false, inserted: false, previous: res.previous };
  }
  const nextRoot = res.split !== null ? new Branch([res.node, res.split]) : res.node;
  return { root: nextRoot, changed: true, inserted: res.inserted, previous: res.previous };
}

/**
 * @param {Leaf | Branch} node
 * @param {any} item
 * @param {(a: any, b: any) => number} compare
 * @param {((existing: any, incoming: any) => { replace: boolean, stored: any }) | null} replace
 * @returns {{ node: Leaf | Branch, split: Leaf | Branch | null, changed: boolean, inserted: boolean, previous: any }}
 */
function addNode(node, item, compare, replace) {
  if (node instanceof Leaf) {
    const items = node.items;
    let lo = 0;
    let hi = items.length;
    while (lo < hi) {
      const mid = (lo + hi) >>> 1;
      const c = compare(item, items[mid]);
      if (c === 0) {
        const existing = items[mid];
        if (replace === null) {
          return { node, split: null, changed: false, inserted: false, previous: existing };
        }
        const decision = replace(existing, item);
        if (!decision.replace) {
          return { node, split: null, changed: false, inserted: false, previous: existing };
        }
        const copy = items.slice();
        copy[mid] = decision.stored;
        return { node: new Leaf(copy), split: null, changed: true, inserted: false, previous: existing };
      }
      if (c < 0) hi = mid;
      else lo = mid + 1;
    }
    const copy = items.slice();
    copy.splice(lo, 0, item);
    if (copy.length <= MAX_ITEMS) {
      return { node: new Leaf(copy), split: null, changed: true, inserted: true, previous: undefined };
    }
    const mid = copy.length >>> 1;
    return {
      node: new Leaf(copy.slice(0, mid)),
      split: new Leaf(copy.slice(mid)),
      changed: true,
      inserted: true,
      previous: undefined,
    };
  }

  const children = node.children;
  let idx = children.length - 1;
  for (let i = 0; i < children.length - 1; i++) {
    if (compare(item, children[i].last) <= 0) {
      idx = i;
      break;
    }
  }
  const sub = addNode(children[idx], item, compare, replace);
  if (!sub.changed) {
    return { node, split: null, changed: false, inserted: false, previous: sub.previous };
  }
  const copy = children.slice();
  copy[idx] = sub.node;
  if (sub.split !== null) {
    copy.splice(idx + 1, 0, sub.split);
  }
  if (copy.length <= MAX_ITEMS) {
    return { node: new Branch(copy), split: null, changed: true, inserted: sub.inserted, previous: sub.previous };
  }
  const mid = copy.length >>> 1;
  return {
    node: new Branch(copy.slice(0, mid)),
    split: new Branch(copy.slice(mid)),
    changed: true,
    inserted: sub.inserted,
    previous: sub.previous,
  };
}

/**
 * Removes an item matching target.
 * @param {Leaf | Branch | null} root
 * @param {any} target
 * @param {(a: any, b: any) => number} compare
 * @returns {{ root: Leaf | Branch | null, removed: boolean, removedItem: any }}
 */
export function remove(root, target, compare) {
  if (root === null) {
    return { root: null, removed: false, removedItem: undefined };
  }
  const res = removeNode(root, target, compare);
  if (!res.removed) {
    return { root, removed: false, removedItem: undefined };
  }
  let nextRoot = res.node;
  if (nextRoot instanceof Branch && nextRoot.children.length === 1) {
    nextRoot = nextRoot.children[0];
  }
  return { root: nextRoot, removed: true, removedItem: res.removedItem };
}

/**
 * @param {Leaf | Branch} node
 * @param {any} target
 * @param {(a: any, b: any) => number} compare
 * @returns {{ node: Leaf | Branch | null, removed: boolean, removedItem: any }}
 */
function removeNode(node, target, compare) {
  if (node instanceof Leaf) {
    const items = node.items;
    let lo = 0;
    let hi = items.length - 1;
    while (lo <= hi) {
      const mid = (lo + hi) >>> 1;
      const c = compare(target, items[mid]);
      if (c === 0) {
        const removedItem = items[mid];
        if (items.length === 1) {
          return { node: null, removed: true, removedItem };
        }
        const copy = items.slice();
        copy.splice(mid, 1);
        return { node: new Leaf(copy), removed: true, removedItem };
      }
      if (c < 0) hi = mid - 1;
      else lo = mid + 1;
    }
    return { node, removed: false, removedItem: undefined };
  }

  const children = node.children;
  let idx = children.length - 1;
  for (let i = 0; i < children.length - 1; i++) {
    if (compare(target, children[i].last) <= 0) {
      idx = i;
      break;
    }
  }
  const sub = removeNode(children[idx], target, compare);
  if (!sub.removed) {
    return { node, removed: false, removedItem: undefined };
  }

  const copy = children.slice();
  if (sub.node === null) {
    copy.splice(idx, 1);
    if (copy.length === 0) return { node: null, removed: true, removedItem: sub.removedItem };
    return { node: new Branch(copy), removed: true, removedItem: sub.removedItem };
  }

  copy[idx] = sub.node;
  rebalanceChild(copy, idx);
  return { node: new Branch(copy), removed: true, removedItem: sub.removedItem };
}

/**
 * Borrows from or merges with an adjacent sibling when child at idx is below MIN_ITEMS.
 * @param {(Leaf | Branch)[]} children
 * @param {number} idx
 */
function rebalanceChild(children, idx) {
  const child = children[idx];
  const len = child instanceof Leaf ? child.items.length : child.children.length;
  if (len >= MIN_ITEMS || children.length === 1) return;

  if (idx > 0) {
    const left = children[idx - 1];
    if (left instanceof Leaf && child instanceof Leaf) {
      if (left.items.length > MIN_ITEMS) {
        const borrowed = left.items[left.items.length - 1];
        children[idx - 1] = new Leaf(left.items.slice(0, -1));
        children[idx] = new Leaf([borrowed, ...child.items]);
        return;
      }
      if (left.items.length + child.items.length <= MAX_ITEMS) {
        children.splice(idx - 1, 2, new Leaf([...left.items, ...child.items]));
        return;
      }
    } else if (left instanceof Branch && child instanceof Branch) {
      if (left.children.length > MIN_ITEMS) {
        const borrowed = left.children[left.children.length - 1];
        children[idx - 1] = new Branch(left.children.slice(0, -1));
        children[idx] = new Branch([borrowed, ...child.children]);
        return;
      }
      if (left.children.length + child.children.length <= MAX_ITEMS) {
        children.splice(idx - 1, 2, new Branch([...left.children, ...child.children]));
        return;
      }
    }
  }

  if (idx + 1 < children.length) {
    const right = children[idx + 1];
    if (right instanceof Leaf && child instanceof Leaf) {
      if (right.items.length > MIN_ITEMS) {
        const borrowed = right.items[0];
        children[idx] = new Leaf([...child.items, borrowed]);
        children[idx + 1] = new Leaf(right.items.slice(1));
        return;
      }
      if (child.items.length + right.items.length <= MAX_ITEMS) {
        children.splice(idx, 2, new Leaf([...child.items, ...right.items]));
        return;
      }
    } else if (right instanceof Branch && child instanceof Branch) {
      if (right.children.length > MIN_ITEMS) {
        const borrowed = right.children[0];
        children[idx] = new Branch([...child.children, borrowed]);
        children[idx + 1] = new Branch(right.children.slice(1));
        return;
      }
      if (child.children.length + right.children.length <= MAX_ITEMS) {
        children.splice(idx, 2, new Branch([...child.children, ...right.children]));
        return;
      }
    }
  }
}

/**
 * Yields all items in comparer order.
 * @param {Leaf | Branch | null} root
 * @returns {Generator<any, void, void>}
 */
export function* iterate(root) {
  if (root === null) return;
  /** @type {{ node: Leaf | Branch, index: number }[]} */
  const stack = [{ node: root, index: 0 }];
  while (stack.length > 0) {
    const top = stack[stack.length - 1];
    if (top.node instanceof Leaf) {
      const items = top.node.items;
      for (let i = 0; i < items.length; i++) yield items[i];
      stack.pop();
    } else {
      if (top.index < top.node.children.length) {
        const child = top.node.children[top.index++];
        stack.push({ node: child, index: 0 });
      } else {
        stack.pop();
      }
    }
  }
}

class TreeCursor {
  /** @param {Leaf | Branch | null} root */
  constructor(root) {
    /** @type {{ node: Leaf | Branch, index: number }[]} */
    this.stack = [];
    if (root !== null) this._descendLeft(root);
  }

  get done() {
    return this.stack.length === 0;
  }

  get current() {
    const top = this.stack[this.stack.length - 1];
    return /** @type {Leaf} */ (top.node).items[top.index];
  }

  /** @param {number} depth */
  atStartOf(depth) {
    for (let i = depth; i < this.stack.length; i++) {
      if (this.stack[i].index !== 0) return false;
    }
    return true;
  }

  /** @param {Leaf | Branch} node */
  _descendLeft(node) {
    let cur = node;
    while (cur instanceof Branch) {
      this.stack.push({ node: cur, index: 0 });
      cur = cur.children[0];
    }
    this.stack.push({ node: cur, index: 0 });
  }

  next() {
    const top = this.stack[this.stack.length - 1];
    const leaf = /** @type {Leaf} */ (top.node);
    if (top.index + 1 < leaf.items.length) {
      top.index++;
      return;
    }
    this._advanceFrom(this.stack.length - 1);
  }

  /** @param {number} depth */
  skipBlock(depth) {
    this.stack.length = depth + 1;
    this._advanceFrom(depth);
  }

  /** @param {number} depth */
  _advanceFrom(depth) {
    this.stack.length = depth;
    while (this.stack.length > 0) {
      const parent = this.stack[this.stack.length - 1];
      const branch = /** @type {Branch} */ (parent.node);
      if (parent.index + 1 < branch.children.length) {
        parent.index++;
        this._descendLeft(branch.children[parent.index]);
        return;
      }
      this.stack.pop();
    }
  }
}

/**
 * Diffs two persistent trees in comparer order, skipping shared subtrees in O(1).
 * @param {Leaf | Branch | null} older
 * @param {Leaf | Branch | null} newer
 * @param {(a: any, b: any) => number} compare
 * @param {(item: any) => void} onAdded
 * @param {(item: any) => void} onRemoved
 * @param {(olderItem: any, newerItem: any) => void} onMatched
 */
export function diff(older, newer, compare, onAdded, onRemoved, onMatched) {
  if (older === newer) return;
  if (older === null) {
    for (const item of iterate(newer)) onAdded(item);
    return;
  }
  if (newer === null) {
    for (const item of iterate(older)) onRemoved(item);
    return;
  }

  const ca = new TreeCursor(older);
  const cb = new TreeCursor(newer);

  while (!ca.done && !cb.done) {
    let skipped = false;
    for (let da = 0; da < ca.stack.length; da++) {
      if (!ca.atStartOf(da)) continue;
      const nodeA = ca.stack[da].node;
      for (let db = 0; db < cb.stack.length; db++) {
        if (!cb.atStartOf(db)) continue;
        if (nodeA === cb.stack[db].node) {
          ca.skipBlock(da);
          cb.skipBlock(db);
          skipped = true;
          break;
        }
      }
      if (skipped) break;
    }
    if (skipped) continue;

    const a = ca.current;
    const b = cb.current;
    const c = compare(a, b);
    if (c < 0) {
      onRemoved(a);
      ca.next();
    } else if (c > 0) {
      onAdded(b);
      cb.next();
    } else {
      onMatched(a, b);
      ca.next();
      cb.next();
    }
  }

  while (!ca.done) {
    onRemoved(ca.current);
    ca.next();
  }
  while (!cb.done) {
    onAdded(cb.current);
    cb.next();
  }
}
