import { describe, it } from "node:test";
import assert from "node:assert/strict";
import {
  ChangeKind,
  FakeClock,
  Reaction,
  ReactiveException,
  ReactiveSortedDictionary,
  Reactor,
  Scheduler,
  SortedDictionaryVersion,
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

describe("ReactiveSortedDictionary", () => {
  it("constructs empty or from entries, keeping first value and sorting by key", () => {
    const empty = new ReactiveSortedDictionary();
    assert.equal(empty.sorted, true);
    assert.equal(empty.count, 0);
    assert.deepEqual(empty.keys, []);
    assert.deepEqual(empty.values, []);

    const dict = new ReactiveSortedDictionary([
      ["c", 3],
      ["a", 1],
      ["a", 99],
      { key: "b", value: 2 },
    ]);
    assert.equal(dict.count, 3);
    assert.deepEqual(dict.keys, ["a", "b", "c"]);
    assert.deepEqual(dict.values, [1, 2, 3]);
    assert.deepEqual([...dict.entries], [["a", 1], ["b", 2], ["c", 3]]);
  });

  it("rejects null keys and accepts null/undefined values", () => {
    const dict = new ReactiveSortedDictionary();
    assert.throws(() => dict.add(null, 1), TypeError);
    assert.throws(() => dict.set(null, 1), TypeError);
    assert.throws(() => dict.containsKey(null), TypeError);
    assert.throws(() => dict.tryGetValue(null), TypeError);
    assert.throws(() => dict.get(null), TypeError);
    assert.throws(() => dict.remove(null), TypeError);
    assert.throws(() => new ReactiveSortedDictionary([[null, 1]]), TypeError);

    assert.equal(dict.add("n", null), true);
    assert.equal(dict.add("u", undefined), true);
    assert.equal(dict.containsKey("n"), true);
    assert.equal(dict.get("n"), null);
    assert.deepEqual(dict.tryGetValue("u"), { found: true, value: undefined });
    assert.equal(dict.setValue("n", null), false);
  });

  it("keeps stored key instance on value update and propagates throwing valueEquals", () => {
    const k1 = { id: 1, tag: "first" };
    const k2 = { id: 1, tag: "second" };
    let shouldThrow = false;
    const dict = new ReactiveSortedDictionary([], {
      compare: (a, b) => a.id - b.id,
      valueEquals: (a, b) => {
        if (shouldThrow) throw new Error("boom");
        return Object.is(a, b);
      },
    });
    dict.add(k1, "v1");
    assert.equal(dict.setValue(k2, "v2"), true);
    assert.strictEqual(dict.keys[0], k1);
    assert.equal(dict.get(k2), "v2");

    shouldThrow = true;
    assert.throws(() => dict.setValue(k2, "v3"), /boom/);
    shouldThrow = false;
    assert.equal(dict.get(k1), "v2");
  });

  it("diffs in comparer order, shares blocks, and rejects cross-owner diff", () => {
    const dict = new ReactiveSortedDictionary([], { compare: (a, b) => b - a });
    for (let i = 0; i < 30; i++) dict.add(i, i * 10);
    const v1 = dict.entries;
    dict.set(15, 999);
    dict.add(100, 1000);
    dict.remove(0);
    const v2 = dict.entries;

    assert.deepEqual(v2.diff(v1), [
      { kind: ChangeKind.added, key: 100, value: 1000 },
      { kind: ChangeKind.updated, key: 15, value: 999, previousValue: 150 },
      { kind: ChangeKind.removed, key: 0, value: 0 },
    ]);
    assert.deepEqual(v2.diff(v2), []);
    assert.equal(v2.diff(null).length, 30);

    const other = new ReactiveSortedDictionary();
    assert.throws(() => v2.diff(other.entries), ReactiveException);
  });

  it("supports atomic apply and exchange", () => {
    const dict = new ReactiveSortedDictionary([["a", 1], ["b", 2]]);
    assert.deepEqual(dict.exchange("a", 1), { changed: false, found: true, oldValue: 1 });
    assert.deepEqual(dict.exchange("a", 10), { changed: true, found: true, oldValue: 1 });
    assert.deepEqual(dict.exchange("c", 3), { changed: true, found: false, oldValue: undefined });

    assert.equal(
      dict.apply([
        { kind: ChangeKind.updated, key: "b", value: 20 },
        { kind: ChangeKind.removed, key: "c" },
        { kind: ChangeKind.added, key: "d", value: 4 },
      ]),
      true,
    );
    assert.deepEqual([...dict.entries], [["a", 10], ["b", 20], ["d", 4]]);

    const snap = dict.entries;
    assert.throws(
      () => dict.apply([
        { kind: ChangeKind.removed, key: "a" },
        { kind: ChangeKind.updated, key: "missing", value: 0 },
      ]),
      ReactiveException,
    );
    assert.strictEqual(dict.entries, snap);
  });

  it("matches a reference Map across 400 randomized edits", () => {
    const dict = new ReactiveSortedDictionary();
    const ref = new Map();
    let seed = 4242;
    const rand = () => {
      seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0;
      return seed;
    };

    for (let step = 0; step < 400; step++) {
      const k = rand() % 45;
      const op = rand() % 3;
      if (op === 0) {
        const v = rand() % 10;
        assert.equal(dict.add(k, v), !ref.has(k));
        if (!ref.has(k)) ref.set(k, v);
      } else if (op === 1) {
        const v = rand() % 10;
        const expected = !ref.has(k) || !Object.is(ref.get(k), v);
        assert.equal(dict.set(k, v), expected);
        ref.set(k, v);
      } else {
        assert.equal(dict.remove(k), ref.delete(k));
      }
      const sortedKeys = [...ref.keys()].sort((a, b) => a - b);
      assert.equal(dict.count, sortedKeys.length);
      assert.deepEqual(dict.keys, sortedKeys);
    }
  });

  it("subscribes granularly to presence vs value and subscribes before get throws", () => {
    withScheduler((clock, reactor) => {
      const dict = new ReactiveSortedDictionary([["a", 1]]);
      let presenceA = 0;
      let valueA = 0;
      let missingGetRuns = 0;
      let missingGetErrors = 0;
      let lastMissingVal = null;

      reactor.add(() => {
        presenceA++;
        void dict.containsKey("a");
      });
      reactor.add(() => {
        valueA++;
        void dict.tryGetValue("a");
      });
      reactor.add(() => {
        missingGetRuns++;
        try {
          lastMissingVal = dict.get("missing");
        } catch {
          missingGetErrors++;
        }
      });

      clock.drain();
      assert.equal(presenceA, 1);
      assert.equal(valueA, 1);
      assert.equal(missingGetRuns, 1);
      assert.equal(missingGetErrors, 1);

      // Value change wakes valueA, NOT presenceA or missingGetRuns
      dict.set("a", 2);
      clock.drain();
      assert.equal(presenceA, 1);
      assert.equal(valueA, 2);
      assert.equal(missingGetRuns, 1);

      // Adding "missing" wakes missingGetRuns because get() subscribed before throwing
      dict.add("missing", 42);
      clock.drain();
      assert.equal(missingGetRuns, 2);
      assert.equal(lastMissingVal, 42);
      assert.equal(presenceA, 1);
      assert.equal(valueA, 2);

      // Clear wakes presenceA and valueA
      dict.clear();
      clock.drain();
      assert.equal(presenceA, 2);
      assert.equal(valueA, 3);
      assert.equal(missingGetRuns, 3);
    });
  });

  it("exposes Version static property", () => {
    assert.strictEqual(ReactiveSortedDictionary.Version, SortedDictionaryVersion);
  });
});
