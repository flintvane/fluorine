import { describe, it } from "node:test";
import assert from "node:assert/strict";
import {
  ChangeKind,
  HashedSetVersion,
  FakeClock,
  Reaction,
  ReactiveException,
  ReactiveHashedSet,
  Reactor,
  Scheduler,
} from "../src/index.js";

function withScheduler(fn) {
  const clock = new FakeClock();
  const scheduler = new Scheduler({ name: "test", clock });
  const reactor = new Reactor(scheduler);
  try {
    fn(clock, reactor);
  } finally {
    reactor.dispose();
    scheduler.shutdown();
  }
}

describe("ReactiveHashedSet", () => {
  it("constructs empty or from items, keeping first instance and supporting null/NaN/objects", () => {
    const empty = new ReactiveHashedSet();
    assert.equal(empty.sorted, false);
    assert.equal(empty.count, 0);

    const obj = { x: 1 };
    const set = new ReactiveHashedSet([null, undefined, NaN, NaN, obj, obj, 0, -0]);
    assert.equal(set.count, 6);
    assert.equal(set.contains(null), true);
    assert.equal(set.contains(undefined), true);
    assert.equal(set.contains(NaN), true);
    assert.equal(set.contains(obj), true);
    assert.equal(set.contains(0), true);
    assert.equal(set.contains(-0), true);
  });

  it("follows custom equals and hash, including constant and negative hashes", () => {
    const ci = new ReactiveHashedSet(["Alpha", "ALPHA", "beta"], {
      equals: (a, b) => a.toLowerCase() === b.toLowerCase(),
      hash: (s) => -s.toLowerCase().charCodeAt(0),
    });
    assert.equal(ci.count, 2);
    assert.equal(ci.contains("alpha"), true);
    assert.equal(ci.contains("BETA"), true);
    assert.equal([...ci.values].includes("Alpha"), true);

    // Constant hash forces deep collisions
    const colliding = new ReactiveHashedSet([], {
      equals: Object.is,
      hash: () => -7,
    });
    for (let i = 0; i < 30; i++) assert.equal(colliding.add(i), true);
    assert.equal(colliding.count, 30);
    const v1 = colliding.values;
    for (let i = 0; i < 30; i += 2) assert.equal(colliding.remove(i), true);
    assert.equal(colliding.count, 15);
    const diff = colliding.values.diff(v1);
    assert.equal(diff.length, 15);
    assert.ok(diff.every((d) => d.kind === ChangeKind.removed));
  });

  it("works with custom equals even when hash is omitted", () => {
    const set = new ReactiveHashedSet([{ id: 1 }, { id: 1 }, { id: 2 }], {
      equals: (a, b) => a.id === b.id,
    });
    assert.equal(set.count, 2);
    assert.equal(set.contains({ id: 2 }), true);
  });

  it("reports net added, removed, and updated (replaced instance) in diff", () => {
    const a1 = { id: 1, v: "old" };
    const a2 = { id: 1, v: "new" };
    const b = { id: 2, v: "b" };
    const c = { id: 3, v: "c" };
    const set = new ReactiveHashedSet([a1, b], {
      equals: (x, y) => x.id === y.id,
      hash: (x) => x.id,
    });
    const v1 = set.values;
    set.apply([
      { kind: ChangeKind.updated, item: a2 },
      { kind: ChangeKind.removed, item: b },
      { kind: ChangeKind.added, item: c },
    ]);
    const v2 = set.values;
    const diff = v2.diff(v1);
    assert.equal(diff.length, 3);
    assert.deepEqual(
      diff.find((d) => d.kind === ChangeKind.updated),
      { kind: ChangeKind.updated, item: a2, previous: a1 },
    );
    assert.deepEqual(
      diff.find((d) => d.kind === ChangeKind.removed),
      { kind: ChangeKind.removed, item: b },
    );
    assert.deepEqual(
      diff.find((d) => d.kind === ChangeKind.added),
      { kind: ChangeKind.added, item: c },
    );

    const other = new ReactiveHashedSet();
    assert.throws(() => v2.diff(other.values), ReactiveException);
  });

  it("matches a reference Set across 400 randomized edits with mixed hashes", () => {
    const set = new ReactiveHashedSet([], {
      equals: Object.is,
      hash: (x) => (x % 7) - 3, // mix of negative, zero, positive with collisions
    });
    const ref = new Set();
    let seed = 9001;
    const rand = () => {
      seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0;
      return seed;
    };
    let prevPic = set.values;
    let prevRef = new Set();

    for (let step = 0; step < 400; step++) {
      const k = rand() % 60;
      if ((rand() & 1) === 0) {
        assert.equal(set.add(k), !ref.has(k));
        ref.add(k);
      } else {
        assert.equal(set.remove(k), ref.delete(k));
      }
      assert.equal(set.count, ref.size);
      if (step % 25 === 0) {
        const curPic = set.values;
        const applied = new Set(prevRef);
        for (const ch of curPic.diff(prevPic)) {
          if (ch.kind === ChangeKind.added) applied.add(ch.item);
          else if (ch.kind === ChangeKind.removed) applied.delete(ch.item);
        }
        assert.deepEqual([...applied].sort((a, b) => a - b), [...ref].sort((a, b) => a - b));
        prevPic = curPic;
        prevRef = new Set(ref);
      }
    }
  });

  it("triggers whole-set and per-element presence reactions accurately", () => {
    withScheduler((clock, reactor) => {
      const set = new ReactiveHashedSet(["a", "b"]);
      let whole = 0;
      let watchA = 0;
      let watchC = 0;
      let paused = 0;

      reactor.add(() => { whole++; void set.count; });
      reactor.add(() => { watchA++; void set.contains("a"); });
      reactor.add(() => { watchC++; void set.contains("c"); });
      reactor.add(() => { paused++; Reaction.pause(() => { void set.contains("c"); }); });

      clock.drain();
      assert.equal(whole, 1);
      assert.equal(watchA, 1);
      assert.equal(watchC, 1);
      assert.equal(paused, 1);

      set.add("c");
      clock.drain();
      assert.equal(whole, 2);
      assert.equal(watchA, 1);
      assert.equal(watchC, 2);
      assert.equal(paused, 1);

      set.clear();
      clock.drain();
      assert.equal(whole, 3);
      assert.equal(watchA, 2);
      assert.equal(watchC, 3);
      assert.equal(paused, 1);
    });
  });

  it("exposes Version static property", () => {
    assert.strictEqual(ReactiveHashedSet.Version, HashedSetVersion);
  });
});
