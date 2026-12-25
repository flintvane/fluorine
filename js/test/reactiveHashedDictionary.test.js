import { describe, it } from "node:test";
import assert from "node:assert/strict";
import {
  ChangeKind,
  HashedDictionaryVersion,
  FakeClock,
  Reaction,
  ReactiveException,
  ReactiveHashedDictionary,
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

describe("ReactiveHashedDictionary", () => {
  it("constructs empty or from entries, keeping first value and rejecting null keys", () => {
    const empty = new ReactiveHashedDictionary();
    assert.equal(empty.sorted, false);
    assert.equal(empty.count, 0);

    const dict = new ReactiveHashedDictionary([["a", 1], ["a", 2], { key: "b", value: null }]);
    assert.equal(dict.count, 2);
    assert.equal(dict.get("a"), 1);
    assert.equal(dict.get("b"), null);
    assert.throws(() => dict.add(null, 1), TypeError);
    assert.throws(() => dict.containsKey(null), TypeError);
    assert.throws(() => dict.get("missing"), /not present/);
  });

  it("follows custom keyEquals/keyHash (including constant/negative hashes) and keeps stored key", () => {
    const k1 = { id: 1, tag: "first" };
    const k2 = { id: 1, tag: "second" };
    const dict = new ReactiveHashedDictionary([], {
      keyEquals: (a, b) => a.id === b.id,
      keyHash: () => -99,
    });
    assert.equal(dict.add(k1, "v1"), true);
    assert.equal(dict.setValue(k2, "v1"), false);
    assert.equal(dict.setValue(k2, "v2"), true);
    assert.strictEqual(dict.keys[0], k1);
    assert.equal(dict.get(k2), "v2");
  });

  it("diffs accurately across collisions, shares untouched branches, and rejects cross-owner diff", () => {
    const dict = new ReactiveHashedDictionary();
    for (let i = 0; i < 64; i++) dict.add("k" + i, i);
    const v1 = dict.entries;
    dict.set("k10", 999);
    const v2 = dict.entries;
    assert.deepEqual(v2.diff(v1), [
      { kind: ChangeKind.updated, key: "k10", value: 999, previousValue: 10 },
    ]);
    assert.deepEqual(v2.diff(v2), []);
    assert.equal(v2.diff(null).length, 64);

    const other = new ReactiveHashedDictionary();
    assert.throws(() => v2.diff(other.entries), ReactiveException);
  });

  it("supports atomic apply and matches a reference Map under constant hash + random edits", () => {
    const dict = new ReactiveHashedDictionary([], {
      keyEquals: Object.is,
      keyHash: (k) => (k % 5) - 2,
    });
    const ref = new Map();
    let seed = 7777;
    const rand = () => {
      seed = (Math.imul(seed, 1664525) + 1013904223) >>> 0;
      return seed;
    };
    let prevPic = dict.entries;
    let prevRef = new Map();

    for (let step = 0; step < 400; step++) {
      const k = rand() % 40;
      const op = rand() % 3;
      if (op === 0) {
        const v = rand() % 8;
        assert.equal(dict.add(k, v), !ref.has(k));
        if (!ref.has(k)) ref.set(k, v);
      } else if (op === 1) {
        const v = rand() % 8;
        const expected = !ref.has(k) || !Object.is(ref.get(k), v);
        assert.equal(dict.set(k, v), expected);
        ref.set(k, v);
      } else {
        assert.equal(dict.remove(k), ref.delete(k));
      }
      assert.equal(dict.count, ref.size);
      if (step % 25 === 0) {
        const curPic = dict.entries;
        const applied = new Map(prevRef);
        for (const ch of curPic.diff(prevPic)) {
          if (ch.kind === ChangeKind.added || ch.kind === ChangeKind.updated) {
            applied.set(ch.key, ch.value);
          } else if (ch.kind === ChangeKind.removed) {
            applied.delete(ch.key);
          }
        }
        assert.equal(applied.size, ref.size);
        for (const [key, val] of ref) assert.equal(applied.get(key), val);
        prevPic = curPic;
        prevRef = new Map(ref);
      }
    }

    // Atomic apply rollback
    const snap = dict.entries;
    assert.throws(
      () => dict.apply([{ kind: ChangeKind.removed, key: 99999 }]),
      ReactiveException,
    );
    assert.strictEqual(dict.entries, snap);
  });

  it("subscribes granularly to presence, value, paused reads, and get-before-throw", () => {
    withScheduler((clock, reactor) => {
      const dict = new ReactiveHashedDictionary([["x", 1]]);
      let presX = 0;
      let valX = 0;
      let valX2 = 0;
      let getY = 0;
      let paused = 0;

      reactor.add(() => { presX++; void dict.containsKey("x"); });
      const rVal1 = reactor.add(() => { valX++; void dict.tryGetValue("x"); });
      reactor.add(() => { valX2++; void dict.tryGetValue("x"); });
      reactor.add(() => {
        getY++;
        try { void dict.get("y"); } catch {}
      });
      reactor.add(() => {
        paused++;
        Reaction.pause(() => { void dict.tryGetValue("x"); });
      });

      clock.drain();
      assert.equal(presX, 1);
      assert.equal(valX, 1);
      assert.equal(valX2, 1);
      assert.equal(getY, 1);
      assert.equal(paused, 1);

      // Update x: wakes valX & valX2, not presX / getY / paused
      dict.set("x", 2);
      clock.drain();
      assert.equal(presX, 1);
      assert.equal(valX, 2);
      assert.equal(valX2, 2);
      assert.equal(getY, 1);
      assert.equal(paused, 1);

      // Dispose rVal1; valX2 still triggers
      rVal1.dispose();
      dict.set("x", 3);
      clock.drain();
      assert.equal(valX, 2);
      assert.equal(valX2, 3);

      // Add y: wakes getY only
      dict.add("y", 10);
      clock.drain();
      assert.equal(getY, 2);
      assert.equal(presX, 1);
      assert.equal(valX2, 3);
    });
  });

  it("exposes Version static property", () => {
    assert.strictEqual(ReactiveHashedDictionary.Version, HashedDictionaryVersion);
  });
});
