import { describe, it } from "node:test";
import assert from "node:assert/strict";
import {
  ChangeKind,
  FakeClock,
  Reaction,
  ReactiveException,
  ReactiveSortedSet,
  Reactor,
  Scheduler,
  SortedSetVersion,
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

describe("ReactiveSortedSet", () => {
  it("constructs empty or from items, keeping first instance and sorting in order", () => {
    const empty = new ReactiveSortedSet();
    assert.equal(empty.sorted, true);
    assert.equal(empty.count, 0);
    assert.deepEqual([...empty.values], []);

    const a1 = { id: 1, tag: "first" };
    const a2 = { id: 1, tag: "second" };
    const b = { id: 2, tag: "b" };
    const set = new ReactiveSortedSet([b, a1, a2], { compare: (x, y) => x.id - y.id });
    assert.equal(set.count, 2);
    assert.deepEqual([...set.values], [a1, b]);
    assert.strictEqual([...set.values][0], a1);
  });

  it("rejects null or non-iterable items and invalid options", () => {
    assert.throws(() => new ReactiveSortedSet(null), TypeError);
    assert.throws(() => new ReactiveSortedSet(42), TypeError);
    assert.throws(() => new ReactiveSortedSet([], { compare: "bad" }), TypeError);
    assert.throws(() => new ReactiveSortedSet([], null), TypeError);
    const set = new ReactiveSortedSet();
    assert.throws(() => set.value, TypeError);
    assert.throws(() => { set.value = []; }, TypeError);
    assert.throws(() => set.setValue(), TypeError);
    assert.throws(() => set.exchange(), TypeError);
  });

  it("sorts null first with default compare", () => {
    const set = new ReactiveSortedSet(["b", null, "a"]);
    assert.deepEqual([...set.values], [null, "a", "b"]);
    assert.equal(set.contains(null), true);
    assert.equal(set.remove(null), true);
    assert.equal(set.contains(null), false);
    assert.deepEqual([...set.values], ["a", "b"]);
  });

  it("supports descending comparer for enumeration and diff", () => {
    const desc = (a, b) => b - a;
    const set = new ReactiveSortedSet([1, 3, 2], { compare: desc });
    assert.deepEqual([...set.values], [3, 2, 1]);
    const v1 = set.values;
    set.add(4);
    set.remove(2);
    const v2 = set.values;
    assert.deepEqual([...v2], [4, 3, 1]);
    assert.deepEqual(v2.diff(v1), [
      { kind: ChangeKind.added, item: 4 },
      { kind: ChangeKind.removed, item: 2 },
    ]);
  });

  it("keeps held pictures immutable and shares untouched blocks across edits", () => {
    const set = new ReactiveSortedSet();
    for (let i = 0; i < 40; i++) set.add(i);
    const v1 = set.values;
    assert.equal(set.add(20), false);
    assert.strictEqual(set.values, v1);

    set.add(100);
    const v2 = set.values;
    assert.equal(v1.count, 40);
    assert.equal(v1.contains(100), false);
    assert.equal(v2.count, 41);
    assert.equal(v2.contains(100), true);
    // Structural sharing: left subtree of root is shared
    assert.notStrictEqual(v1._root, v2._root);
    assert.strictEqual(v1._root.children[0], v2._root.children[0]);
    assert.deepEqual(v2.diff(v1), [{ kind: ChangeKind.added, item: 100 }]);
    assert.deepEqual(v2.diff(v2), []);
    assert.deepEqual(v2.diff(null).length, 41);
  });

  it("throws ReactiveException when diffing pictures from different sets", () => {
    const a = new ReactiveSortedSet([1, 2]);
    const b = new ReactiveSortedSet([1, 2]);
    assert.throws(() => a.values.diff(b.values), ReactiveException);
  });

  it("supports clear, set (keeping stored instances), and atomic apply", () => {
    const cmp = (x, y) => x.id - y.id;
    const a1 = { id: 1, v: "old" };
    const a2 = { id: 1, v: "new" };
    const b = { id: 2, v: "b" };
    const c = { id: 3, v: "c" };
    const set = new ReactiveSortedSet([a1, b], { compare: cmp });

    // set with equal elements keeps stored instance and returns false
    assert.equal(set.set([a2, b]), false);
    assert.strictEqual([...set.values][0], a1);

    // set with changes keeps surviving stored instance
    assert.equal(set.set([a2, c]), true);
    assert.deepEqual([...set.values], [a1, c]);
    assert.strictEqual([...set.values][0], a1);

    // apply updated replaces stored instance and reports updated in diff
    const before = set.values;
    assert.equal(set.apply([{ kind: ChangeKind.updated, item: a2 }]), true);
    assert.strictEqual([...set.values][0], a2);
    assert.deepEqual(set.values.diff(before), [
      { kind: ChangeKind.updated, item: a2, previous: a1 },
    ]);

    // apply is atomic on error
    const snap = set.values;
    assert.throws(
      () => set.apply([
        { kind: ChangeKind.removed, item: c },
        { kind: ChangeKind.removed, item: { id: 999 } },
      ]),
      ReactiveException,
    );
    assert.strictEqual(set.values, snap);
    assert.equal(set.contains(c), true);

    // clear drops all in order
    const beforeClear = set.values;
    set.clear();
    assert.equal(set.count, 0);
    assert.deepEqual(set.values.diff(beforeClear), [
      { kind: ChangeKind.removed, item: a2 },
      { kind: ChangeKind.removed, item: c },
    ]);
    // clear on empty is no-op
    const emptyPic = set.values;
    set.clear();
    assert.strictEqual(set.values, emptyPic);
  });

  it("builds, sorts, and empties cleanly for every size 0..60", () => {
    for (let n = 0; n <= 60; n++) {
      const set = new ReactiveSortedSet();
      const expected = [];
      for (let i = n - 1; i >= 0; i--) {
        assert.equal(set.add(i), true);
        expected.push(i);
      }
      expected.sort((a, b) => a - b);
      assert.equal(set.count, n);
      assert.deepEqual([...set.values], expected);
      for (let i = 0; i < n; i++) {
        assert.equal(set.contains(i), true);
        assert.equal(set.remove(i), true);
        assert.equal(set.contains(i), false);
      }
      assert.equal(set.count, 0);
    }
  });

  it("matches a reference Set across 400 randomized edits", () => {
    const set = new ReactiveSortedSet();
    const ref = new Set();
    let seed = 1337;
    const rand = () => {
      seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0;
      return seed;
    };
    let prevPic = set.values;
    let prevArr = [];

    for (let step = 0; step < 400; step++) {
      const key = rand() % 50;
      if ((rand() & 1) === 0) {
        assert.equal(set.add(key), !ref.has(key));
        ref.add(key);
      } else {
        assert.equal(set.remove(key), ref.delete(key));
      }
      const curArr = [...ref].sort((a, b) => a - b);
      assert.equal(set.count, curArr.length);
      assert.deepEqual([...set.values], curArr);

      if (step % 25 === 0) {
        const curPic = set.values;
        const diff = curPic.diff(prevPic);
        const applied = new Set(prevArr);
        for (const ch of diff) {
          if (ch.kind === ChangeKind.added) applied.add(ch.item);
          else if (ch.kind === ChangeKind.removed) applied.delete(ch.item);
        }
        assert.deepEqual([...applied].sort((a, b) => a - b), curArr);
        prevPic = curPic;
        prevArr = curArr;
      }
    }
  });

  it("triggers whole-set and per-element presence reactions accurately", () => {
    withScheduler((clock, reactor) => {
      const set = new ReactiveSortedSet([1, 2]);
      let wholeRuns = 0;
      let watchTwoRuns = 0;
      let watchFiveRuns = 0;
      let pausedRuns = 0;

      reactor.add(() => {
        wholeRuns++;
        void set.values;
      });
      const r2 = reactor.add(() => {
        watchTwoRuns++;
        void set.contains(2);
      });
      reactor.add(() => {
        watchFiveRuns++;
        void set.contains(5);
      });
      reactor.add(() => {
        pausedRuns++;
        Reaction.pause(() => {
          void set.contains(5);
          void set.values;
        });
      });

      clock.drain();
      assert.equal(wholeRuns, 1);
      assert.equal(watchTwoRuns, 1);
      assert.equal(watchFiveRuns, 1);
      assert.equal(pausedRuns, 1);

      // Adding 5 wakes whole and watchFive, NOT watchTwo or paused
      set.add(5);
      clock.drain();
      assert.equal(wholeRuns, 2);
      assert.equal(watchTwoRuns, 1);
      assert.equal(watchFiveRuns, 2);
      assert.equal(pausedRuns, 1);

      // Adding existing 5 wakes nobody
      set.add(5);
      clock.drain();
      assert.equal(wholeRuns, 2);
      assert.equal(watchFiveRuns, 2);

      // Disposing r2 stops it from rerunning on clear
      r2.dispose();
      set.clear();
      clock.drain();
      assert.equal(wholeRuns, 3);
      assert.equal(watchTwoRuns, 1);
      assert.equal(watchFiveRuns, 3);
    });
  });

  it("exposes Version static property", () => {
    assert.strictEqual(ReactiveSortedSet.Version, SortedSetVersion);
  });
});
