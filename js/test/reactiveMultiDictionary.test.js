import { describe, it } from "node:test";
import assert from "node:assert/strict";
import {
  ChangeKind,
  MultiDictVersion,
  Reaction,
  ReactiveException,
  ReactiveMultiDictionary,
  Register,
  SetVersion,
} from "../src/index.js";
import { harness } from "../testing/helpers.js";

/**
 * @param {(box: ReturnType<typeof harness>) => void} run
 */
function withHarness(run) {
  const box = harness();
  try {
    run(box);
  } finally {
    box.close();
  }
}

/** @param {ReactiveMultiDictionary | MultiDictVersion} dictionary */
function pairs(dictionary) {
  return [...dictionary];
}

/**
 * @param {ReactiveMultiDictionary | MultiDictVersion} dictionary
 * @param {any} key
 */
function valuesOf(dictionary, key) {
  const found = dictionary.tryGetValues(key);
  return found.found ? [.../** @type {SetVersion} */ (found.values)] : [];
}

/** @param {string} left @param {string} right */
function byText(left, right) {
  return left < right ? -1 : left > right ? 1 : 0;
}

describe("ReactiveMultiDictionary construction", () => {
  it("starts empty or from pairs and does not need a scheduler", () => {
    const empty = new ReactiveMultiDictionary();
    const blank = new ReactiveMultiDictionary(undefined);
    const fromArray = new ReactiveMultiDictionary([]);
    assert.equal(empty.count, 0);
    assert.equal(empty.keyCount, 0);
    assert.equal(blank.count, 0);
    assert.equal(fromArray.keyCount, 0);
    assert.equal(empty.keysSorted, false);
    assert.equal(empty.valuesSorted, false);
    assert.deepStrictEqual(pairs(empty), []);
    assert.deepStrictEqual(empty.keys, []);
    assert.ok(empty instanceof Register);
    assert.equal(ReactiveMultiDictionary.Version, MultiDictVersion);
    assert.ok(empty.entries instanceof MultiDictVersion);
    assert.equal(Object.isFrozen(empty.entries), true);
    assert.equal(empty.entries, empty.entries);
    assert.equal(empty.entries.count, 0);
    assert.equal(empty.entries.keyCount, 0);

    const dictionary = new ReactiveMultiDictionary([
      ["a", 1],
      { key: "b", value: 2 },
      ["a", 9],
      ["a", 1],
    ]);
    assert.equal(dictionary.count, 3);
    assert.equal(dictionary.keyCount, 2);
    assert.equal(dictionary.containsKey("b"), true);
    assert.equal(dictionary.contains("a", 9), true);
    assert.equal(dictionary.contains("a", 3), false);
    assert.deepStrictEqual(pairs(dictionary), [["a", 1], ["a", 9], ["b", 2]]);
    assert.deepStrictEqual(dictionary.entries.keys, ["a", "b"]);
    assert.ok(dictionary.tryGetValues("a").values instanceof SetVersion);
    assert.equal(dictionary.entries.tryGetValues("missing").found, false);
  });

  it("copies an iterable and keeps later edits of the source off the multi-dictionary", () => {
    const source = [["a", 1], ["b", 2]];
    const dictionary = new ReactiveMultiDictionary(source);
    source.push(["c", 3]);
    source[0][1] = 9;
    assert.equal(dictionary.contains("a", 1), true);
    assert.equal(dictionary.contains("a", 9), false);
    assert.equal(dictionary.containsKey("c"), false);

    function* generate() {
      yield ["a", 1];
      yield { key: "a", value: 2 };
      yield ["b", 3];
    }
    assert.deepStrictEqual(pairs(new ReactiveMultiDictionary(generate())), [
      ["a", 1],
      ["a", 2],
      ["b", 3],
    ]);
    assert.deepStrictEqual(
      pairs(new ReactiveMultiDictionary(new Map([["a", 1], ["b", 2]]))),
      [["a", 1], ["b", 2]],
    );
  });

  it("rejects null, a non-iterable, a bad pair, a null key, and bad options", () => {
    assert.throws(() => new ReactiveMultiDictionary(null), TypeError);
    assert.throws(() => new ReactiveMultiDictionary(1), TypeError);
    assert.throws(() => new ReactiveMultiDictionary("ab"), TypeError);
    assert.throws(() => new ReactiveMultiDictionary([["a"]]), TypeError);
    assert.throws(() => new ReactiveMultiDictionary([{ value: 1 }]), TypeError);
    assert.throws(() => new ReactiveMultiDictionary([[null, 1]]), TypeError);
    assert.throws(() => new ReactiveMultiDictionary([["a", 1], [null, 2]]), TypeError);
    assert.throws(() => new ReactiveMultiDictionary([], "options"), TypeError);
    assert.throws(() => new ReactiveMultiDictionary([], []), TypeError);
    assert.throws(
      () => new ReactiveMultiDictionary([], { keyEquals: /** @type {any} */ ("nope") }),
      TypeError,
    );
    assert.throws(
      () => new ReactiveMultiDictionary([], { valueEquals: /** @type {any} */ ("nope") }),
      TypeError,
    );
    assert.throws(
      () => new ReactiveMultiDictionary([], { keyCompare: /** @type {any} */ ("nope") }),
      TypeError,
    );
    assert.throws(
      () => new ReactiveMultiDictionary([], { valueCompare: /** @type {any} */ ("nope") }),
      TypeError,
    );
    assert.equal(new ReactiveMultiDictionary([], null).count, 0);
    const options = new ReactiveMultiDictionary({ key: "a", value: 1, name: "opts" });
    assert.equal(options.name, "opts");
    assert.equal(options.count, 0);
    assert.equal(options.keyCount, 0);
  });

  it("keeps a name, the first instances, and compares with keyEquals and valueEquals", () => {
    const key = { id: "a", n: 1 };
    const value = { id: 1, n: 1 };
    const dictionary = new ReactiveMultiDictionary([
      [key, value],
      [{ id: "a", n: 2 }, { id: 1, n: 9 }],
    ], {
      name: "groups",
      keyEquals: (candidate, stored) => candidate.id === stored.id,
      valueEquals: (candidate, stored) => candidate.id === stored.id,
    });
    assert.equal(dictionary.name, "groups");
    assert.equal(dictionary.count, 1);
    assert.equal(dictionary.keyCount, 1);
    assert.equal(dictionary.keys[0], key);
    assert.equal(valuesOf(dictionary, key)[0], value);
    assert.equal(dictionary.add({ id: "a", n: 5 }, { id: 1, n: 4 }), false);
    assert.equal(dictionary.keys[0], key);
    assert.equal(valuesOf(dictionary, { id: "a" })[0], value);
  });

  it("orders keys and values with compare and does not consult equals", () => {
    const dictionary = new ReactiveMultiDictionary([
      [{ id: "b", n: 1 }, { id: 2, n: 9 }],
      [{ id: "a", n: 2 }, { id: 2, n: 1 }],
      [{ id: "b", n: 8 }, { id: 1, n: 3 }],
    ], {
      keyEquals: () => false,
      valueEquals: () => false,
      keyCompare: (a, b) => (a.id < b.id ? -1 : a.id > b.id ? 1 : 0),
      valueCompare: (a, b) => a.id - b.id,
    });
    assert.equal(dictionary.keysSorted, true);
    assert.equal(dictionary.valuesSorted, true);
    assert.equal(dictionary.keyCount, 2);
    assert.equal(dictionary.count, 3);
    assert.deepStrictEqual(dictionary.keys.map((item) => item.id), ["a", "b"]);
    assert.equal(dictionary.keys[0].n, 2);
    assert.equal(dictionary.keys[1].n, 1);
    assert.deepStrictEqual(valuesOf(dictionary, { id: "b", n: 0 }).map((item) => item.n), [3, 9]);
    assert.equal(dictionary.add({ id: "a", n: 5 }, { id: 2, n: 7 }), false);
    assert.equal(valuesOf(dictionary, { id: "a", n: 0 })[0].n, 1);
    assert.equal(dictionary.contains({ id: "b" }, { id: 1, n: 0 }), true);
  });

  it("does not subscribe or notify while it is constructed", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      let runs = 0;
      /** @type {ReactiveMultiDictionary | null} */
      let created = null;
      reactor.add(() => {
        runs++;
        created = new ReactiveMultiDictionary([["a", 1], ["a", 2]]);
      });
      box.drain();
      assert.equal(runs, 1);
      created?.add("b", 3);
      box.drain();
      assert.equal(runs, 1);
      assert.deepStrictEqual(pairs(/** @type {ReactiveMultiDictionary} */ (created)), [
        ["a", 1],
        ["a", 2],
        ["b", 3],
      ]);
      assert.equal(box.errors.length, 0);
    });
  });
});

describe("ReactiveMultiDictionary edits", () => {
  it("adds, removes, and clears pairs and keeps insertion order", () => {
    const dictionary = new ReactiveMultiDictionary();
    assert.equal(dictionary.add("b", 1), true);
    assert.equal(dictionary.add("a", 2), true);
    assert.equal(dictionary.add("b", 3), true);
    assert.equal(dictionary.add("b", 1), false);
    assert.equal(dictionary.count, 3);
    assert.equal(dictionary.keyCount, 2);
    assert.deepStrictEqual(pairs(dictionary), [["b", 1], ["b", 3], ["a", 2]]);
    assert.equal(dictionary.remove("b", 3), true);
    assert.equal(dictionary.remove("b", 3), false);
    assert.equal(dictionary.containsKey("b"), true);
    assert.equal(dictionary.remove("missing"), false);
    assert.equal(dictionary.remove("a", "nope"), false);
    assert.equal(dictionary.remove("a"), true);
    assert.equal(dictionary.containsKey("a"), false);
    assert.deepStrictEqual(dictionary.keys, ["b"]);
    dictionary.clear();
    assert.equal(dictionary.count, 0);
    assert.equal(dictionary.keyCount, 0);
    dictionary.clear();
    assert.deepStrictEqual(pairs(dictionary), []);
  });

  it("distinguishes a missing key, a stored undefined, and null", () => {
    const dictionary = new ReactiveMultiDictionary([["a", undefined], ["a", null]]);
    assert.deepStrictEqual(dictionary.tryGetValues("missing"), { found: false, values: undefined });
    assert.equal(dictionary.tryGetValues("a").found, true);
    assert.deepStrictEqual(valuesOf(dictionary, "a"), [undefined, null]);
    assert.equal(dictionary.contains("a", undefined), true);
    assert.equal(dictionary.contains("a", null), true);
    assert.equal(dictionary.remove("a", undefined), true);
    assert.equal(dictionary.contains("a", undefined), false);
    assert.equal(dictionary.containsKey("a"), true);
    assert.equal(dictionary.contains("a", null), true);
    assert.equal(dictionary.remove("a"), true);
    assert.equal(dictionary.containsKey("a"), false);
    assert.equal(dictionary.remove("a", undefined), false);
  });

  it("treats NaN as one value and -0 as distinct from 0", () => {
    const dictionary = new ReactiveMultiDictionary([
      ["k", Number.NaN],
      ["k", Number.NaN],
      ["k", 0],
      ["k", -0],
      [Number.NaN, 1],
      [Number.NaN, 1],
      [0, 1],
      [-0, 2],
    ]);
    assert.equal(dictionary.count, 6);
    assert.equal(dictionary.keyCount, 4);
    assert.equal(dictionary.contains("k", Number.NaN), true);
    assert.equal(dictionary.contains("k", -0), true);
    assert.equal(dictionary.containsKey(Number.NaN), true);
    assert.equal(dictionary.containsKey(0), true);
    assert.equal(dictionary.containsKey(-0), true);
    assert.deepStrictEqual(valuesOf(dictionary, 0), [1]);
    assert.deepStrictEqual(valuesOf(dictionary, -0), [2]);
    assert.equal(dictionary.add("k", Number.NaN), false);

    const strict = new ReactiveMultiDictionary([
      ["k", Number.NaN],
      ["k", Number.NaN],
      ["k", 0],
      ["k", -0],
    ], {
      valueEquals: (a, b) => a === b,
    });
    assert.equal(strict.count, 3);
    assert.equal(strict.contains("k", Number.NaN), false);
    assert.equal(strict.contains("k", 0), true);
    assert.equal(strict.contains("k", -0), true);
    assert.equal(Object.is(valuesOf(strict, "k")[0], Number.NaN), true);
    assert.equal(Object.is(valuesOf(strict, "k")[1], Number.NaN), true);
    assert.equal(Object.is(valuesOf(strict, "k")[2], 0), true);
  });

  it("keeps the stored key and value when set sees an equal pair", () => {
    const key = { id: "a", n: 1 };
    const value = { id: 1, n: 1 };
    const againKey = { id: "a", n: 2 };
    const againValue = { id: 1, n: 2 };
    const extra = { id: 2, n: 3 };
    const equalsKey = (candidate, stored) => candidate.id === stored.id;
    const equalsValue = (candidate, stored) => candidate.id === stored.id;
    const dictionary = new ReactiveMultiDictionary([[key, value], [key, extra]], {
      keyEquals: equalsKey,
      valueEquals: equalsValue,
    });
    const picture = dictionary.entries;
    assert.equal(dictionary.set([[againKey, againValue], [againKey, { id: 2, n: 9 }]]), false);
    assert.equal(dictionary.keys[0], key);
    assert.equal(valuesOf(dictionary, key)[0], value);
    assert.equal(valuesOf(dictionary, key)[1], extra);
    assert.equal(dictionary.entries, picture);

    assert.equal(dictionary.set([[againKey, againValue]]), true);
    assert.equal(dictionary.keys[0], key);
    assert.deepStrictEqual(valuesOf(dictionary, key), [value]);
    assert.equal(valuesOf(dictionary, key)[0], value);

    const fresh = { id: 3, n: 4 };
    assert.equal(dictionary.set([[againKey, againValue], [againKey, fresh]]), true);
    assert.equal(dictionary.keys[0], key);
    assert.equal(valuesOf(dictionary, key)[0], value);
    assert.equal(valuesOf(dictionary, key)[1], fresh);

    const otherKey = { id: "b", n: 5 };
    assert.equal(dictionary.set([[otherKey, fresh]]), true);
    assert.equal(dictionary.keys[0], otherKey);
    assert.equal(valuesOf(dictionary, otherKey)[0], fresh);
    assert.equal(dictionary.set([]), true);
    assert.equal(dictionary.count, 0);
    assert.equal(dictionary.set([]), false);
  });

  it("appends new keys and leaves survivors in insertion order", () => {
    const dictionary = new ReactiveMultiDictionary([["a", 1], ["b", 2], ["b", 3]]);
    assert.equal(dictionary.set([["b", 3], ["a", 1], ["c", 4]]), true);
    assert.deepStrictEqual(pairs(dictionary), [["a", 1], ["b", 3], ["c", 4]]);
    assert.equal(dictionary.set([["c", 4], ["b", 3], ["a", 1]]), false);
    assert.deepStrictEqual(dictionary.keys, ["a", "b", "c"]);

    const sorted = new ReactiveMultiDictionary([["b", 2], ["a", 1]], {
      keyCompare: byText,
      valueCompare: (a, b) => a - b,
    });
    assert.deepStrictEqual(sorted.keys, ["a", "b"]);
    sorted.add("a", 3);
    sorted.add("a", 0);
    assert.deepStrictEqual(valuesOf(sorted, "a"), [0, 1, 3]);
    assert.equal(sorted.set([["c", 1], ["a", 3], ["a", 0]]), true);
    assert.deepStrictEqual(sorted.keys, ["a", "c"]);
    assert.deepStrictEqual(valuesOf(sorted, "a"), [0, 3]);
  });

  it("replaces the pairs in one write and leaves them unchanged when apply is rejected", () => {
    const dictionary = new ReactiveMultiDictionary([["a", 1], ["a", 2]]);
    const picture = dictionary.entries;
    assert.equal(dictionary.set([["b", 3], ["b", 3], ["a", 2]]), true);
    assert.deepStrictEqual(pairs(dictionary), [["a", 2], ["b", 3]]);
    assert.notEqual(dictionary.entries, picture);
    assert.throws(() => dictionary.set(null), (error) => error instanceof TypeError
      && error.message === "pairs must not be null");
    assert.throws(() => dictionary.set(/** @type {any} */ ("ab")), TypeError);
    assert.throws(() => dictionary.set([["a"]]), TypeError);
    assert.throws(() => dictionary.set([[null, 1]]), TypeError);
    assert.equal(dictionary.set(new Map([["b", 3], ["a", 2]])), false);
    assert.equal(dictionary.entries.count, 2);

    const before = dictionary.entries;
    assert.throws(
      () => dictionary.apply([{ kind: ChangeKind.removed, key: "a", value: 9 }]),
      (error) => error instanceof ReactiveException
        && error.message === "Apply cannot remove a pair that is not in the multi-dictionary.",
    );
    assert.throws(
      () => dictionary.apply([{ kind: ChangeKind.added, key: "a", value: 2 }]),
      (error) => error instanceof ReactiveException
        && error.message === "Apply cannot add a pair that is already in the multi-dictionary.",
    );
    assert.throws(
      () => dictionary.apply([{ kind: ChangeKind.updated, key: "a", value: 5 }]),
      (error) => error instanceof ReactiveException
        && error.message === "Apply cannot use an Updated change.",
    );
    assert.throws(
      () => dictionary.apply([{ kind: "Updated", key: "a", value: 5 }]),
      (error) => error instanceof ReactiveException
        && error.message === "Apply cannot use an unrecognised change.",
    );
    assert.throws(
      () => dictionary.apply([{ kind: "moved", key: "a", value: 2 }]),
      (error) => error instanceof ReactiveException
        && error.message === "Apply cannot use an unrecognised change.",
    );
    assert.throws(() => dictionary.apply(null), TypeError);
    assert.throws(() => dictionary.apply(/** @type {any} */ ([null])), TypeError);
    assert.throws(() => dictionary.apply([{ kind: "added", key: null, value: 1 }]), TypeError);
    assert.equal(dictionary.entries, before);
    assert.deepStrictEqual(pairs(dictionary), [["a", 2], ["b", 3]]);
  });

  it("runs removed before added, and an instance swap is not aligned back", () => {
    const dictionary = new ReactiveMultiDictionary([["a", 1], ["b", 2]]);
    assert.equal(dictionary.apply([
      { kind: "added", key: "a", value: 3 },
      { kind: "removed", key: "a", value: 1 },
      { kind: "added", key: "c", value: 4 },
    ]), true);
    assert.deepStrictEqual(pairs(dictionary), [["a", 3], ["b", 2], ["c", 4]]);

    const same = new ReactiveMultiDictionary([["a", 1]]);
    const stable = same.entries;
    assert.equal(same.apply([
      { kind: "added", key: "a", value: 1 },
      { kind: "removed", key: "a", value: 1 },
    ]), false);
    assert.equal(same.entries, stable);

    const key = { id: "k" };
    const first = { id: 1, n: 1 };
    const next = { id: 1, n: 2 };
    const keyed = new ReactiveMultiDictionary([[key, first]], {
      keyEquals: (candidate, stored) => candidate.id === stored.id,
      valueEquals: (candidate, stored) => candidate.id === stored.id,
    });
    assert.equal(keyed.set([[{ id: "k" }, next]]), false);
    assert.equal(keyed.keys[0], key);
    assert.equal(valuesOf(keyed, key)[0], first);
    assert.equal(keyed.apply([
      { kind: "removed", key, value: first },
      { kind: "added", key: { id: "k" }, value: next },
    ]), true);
    assert.equal(keyed.keys[0], key);
    assert.equal(valuesOf(keyed, key)[0], next);
    assert.equal(keyed.count, 1);

    assert.throws(
      () => dictionary.apply([
        { kind: "added", key: "z", value: 1 },
        { kind: "removed", key: "a", value: 9 },
      ]),
      ReactiveException,
    );
    assert.equal(dictionary.containsKey("z"), false);
    assert.throws(
      () => new ReactiveMultiDictionary().apply([
        { kind: "added", key: "a", value: 1 },
        { kind: "added", key: "a", value: 1 },
      ]),
      ReactiveException,
    );
  });

  it("walks a snapshot, so a write during iteration does not change the walk", () => {
    const dictionary = new ReactiveMultiDictionary([["a", 1], ["a", 2], ["b", 3]]);
    /** @type {Array<[string, number]>} */
    const seen = [];
    for (const pair of dictionary) {
      seen.push(/** @type {[string, number]} */ (pair));
      if (pair[0] === "a" && pair[1] === 1) dictionary.clear();
    }
    assert.deepStrictEqual(seen, [["a", 1], ["a", 2], ["b", 3]]);
    assert.equal(dictionary.count, 0);
  });

  it("refuses whole-collection assignment through value, setValue, and exchange", () => {
    const dictionary = new ReactiveMultiDictionary([["a", 1]]);
    const picture = dictionary.entries;
    assert.throws(() => dictionary.value, (error) => error instanceof TypeError
      && error.message === "A reactive multi-dictionary has no value. Read entries.");
    assert.throws(() => {
      dictionary.value = /** @type {any} */ ([]);
    }, TypeError);
    assert.throws(() => dictionary.setValue([["b", 2]]), (error) => error instanceof TypeError
      && error.message === "Use set(pairs) to replace the pairs of a multi-dictionary.");
    assert.throws(() => dictionary.exchange([["b", 2]]), TypeError);
    assert.equal(dictionary.entries, picture);
    assert.deepStrictEqual(pairs(dictionary), [["a", 1]]);
  });

  it("lets a throwing comparer reach the writer and store nothing", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const dictionary = new ReactiveMultiDictionary([["a", 1]], {
        valueEquals() {
          throw new Error("bad value");
        },
      });
      let runs = 0;
      reactor.add(() => {
        runs++;
        dictionary.count;
      });
      box.drain();
      assert.throws(() => dictionary.add("a", 2), /bad value/);
      assert.throws(() => dictionary.remove("a", 1), /bad value/);
      assert.throws(() => dictionary.contains("a", 1), /bad value/);
      assert.throws(() => dictionary.set([["a", 1], ["a", 2]]), /bad value/);
      assert.deepStrictEqual(pairs(dictionary), [["a", 1]]);
      box.drain();
      assert.equal(runs, 1);

      const sorted = new ReactiveMultiDictionary([["a", 1]], {
        keyCompare() {
          throw new Error("bad compare");
        },
      });
      assert.equal(sorted.keysSorted, true);
      assert.throws(() => sorted.add("b", 2), /bad compare/);
      assert.deepStrictEqual(pairs(sorted), [["a", 1]]);
      assert.throws(
        () => new ReactiveMultiDictionary([["a", 1], ["a", 2]], {
          valueCompare() {
            throw new Error("bad value compare");
          },
        }),
        /bad value compare/,
      );
      assert.equal(box.errors.length, 0);
    });
  });
});

describe("ReactiveMultiDictionary tracking", () => {
  it("reruns whole-collection readers when the picture changes, not on an equal write", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const dictionary = new ReactiveMultiDictionary([["a", 1]]);
      /** @type {number[]} */
      const counts = [];
      /** @type {number[]} */
      const keyCounts = [];
      let sortedReads = 0;
      reactor.add(() => {
        counts.push(dictionary.count);
      });
      reactor.add(() => {
        keyCounts.push(dictionary.keyCount);
      });
      reactor.add(() => {
        sortedReads++;
        dictionary.keysSorted;
        dictionary.valuesSorted;
      });
      box.drain();
      dictionary.add("a", 1);
      box.drain();
      assert.deepStrictEqual(counts, [1]);
      assert.deepStrictEqual(keyCounts, [1]);
      assert.equal(sortedReads, 1);

      dictionary.add("a", 2);
      assert.deepStrictEqual(counts, [1]);
      box.drain();
      assert.deepStrictEqual(counts, [1, 2]);
      assert.deepStrictEqual(keyCounts, [1, 1]);
      assert.equal(sortedReads, 1);
      dictionary.add("b", 3);
      box.drain();
      assert.deepStrictEqual(counts, [1, 2, 3]);
      assert.deepStrictEqual(keyCounts, [1, 1, 2]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("splits key presence from the group, and leaves another key alone", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const dictionary = new ReactiveMultiDictionary([["a", 1], ["b", 2]]);
      /** @type {boolean[]} */
      const hasA = [];
      /** @type {boolean[]} */
      const hasB = [];
      /** @type {boolean[]} */
      const hasC = [];
      /** @type {Array<string | number[]>} */
      const groupA = [];
      /** @type {Array<string | number[]>} */
      const groupB = [];
      /** @type {boolean[]} */
      const hasA1 = [];
      reactor.add(() => {
        hasA.push(dictionary.containsKey("a"));
      });
      reactor.add(() => {
        hasB.push(dictionary.containsKey("b"));
      });
      reactor.add(() => {
        hasC.push(dictionary.containsKey("c"));
      });
      reactor.add(() => {
        const found = dictionary.tryGetValues("a");
        groupA.push(found.found ? valuesOf(dictionary, "a") : "missing");
      });
      reactor.add(() => {
        const found = dictionary.tryGetValues("b");
        groupB.push(found.found ? valuesOf(dictionary, "b") : "missing");
      });
      reactor.add(() => {
        hasA1.push(dictionary.contains("a", 1));
      });
      box.drain();
      dictionary.add("a", 9);
      box.drain();
      assert.deepStrictEqual(hasA, [true]);
      assert.deepStrictEqual(hasB, [true]);
      assert.deepStrictEqual(hasC, [false]);
      assert.deepStrictEqual(groupA, [[1], [1, 9]]);
      assert.deepStrictEqual(groupB, [[2]]);
      assert.deepStrictEqual(hasA1, [true, true]);

      dictionary.add("c", 3);
      box.drain();
      assert.deepStrictEqual(hasA, [true]);
      assert.deepStrictEqual(hasC, [false, true]);
      assert.deepStrictEqual(groupA, [[1], [1, 9]]);
      assert.deepStrictEqual(groupB, [[2]]);
      assert.deepStrictEqual(hasA1, [true, true]);

      dictionary.remove("b", 2);
      box.drain();
      assert.deepStrictEqual(hasB, [true, false]);
      assert.deepStrictEqual(groupB, [[2], "missing"]);
      assert.deepStrictEqual(hasA, [true]);
      assert.deepStrictEqual(groupA, [[1], [1, 9]]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("subscribes a missing key and runs again when any value appears under it", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const dictionary = new ReactiveMultiDictionary();
      /** @type {boolean[]} */
      const present = [];
      /** @type {boolean[]} */
      const hasOne = [];
      let nullReads = 0;
      reactor.add(() => {
        present.push(dictionary.containsKey("a"));
      });
      reactor.add(() => {
        hasOne.push(dictionary.contains("a", 1));
      });
      reactor.add(() => {
        nullReads++;
        try {
          dictionary.containsKey(null);
          dictionary.contains(null, 1);
          dictionary.tryGetValues(null);
        } catch (error) {
          if (!(error instanceof TypeError)) throw error;
        }
      });
      box.drain();
      dictionary.add("b", 1);
      box.drain();
      assert.deepStrictEqual(present, [false]);
      assert.deepStrictEqual(hasOne, [false]);
      assert.equal(nullReads, 1);

      dictionary.add("a", 2);
      box.drain();
      assert.deepStrictEqual(present, [false, true]);
      assert.deepStrictEqual(hasOne, [false, false]);
      dictionary.add("a", 1);
      box.drain();
      assert.deepStrictEqual(present, [false, true]);
      assert.deepStrictEqual(hasOne, [false, false, true]);
      dictionary.remove("a");
      box.drain();
      assert.deepStrictEqual(present, [false, true, false]);
      assert.deepStrictEqual(hasOne, [false, false, true, false]);
      assert.equal(nullReads, 1);
      assert.equal(box.errors.length, 0);
    });
  });

  it("clear notifies keys that were present and leaves an absent key alone", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const dictionary = new ReactiveMultiDictionary([["a", 1], ["a", 2], ["b", 3]]);
      /** @type {boolean[]} */
      const hasA = [];
      /** @type {boolean[]} */
      const hasC = [];
      /** @type {number[]} */
      const counts = [];
      /** @type {Array<string | number[]>} */
      const groupC = [];
      reactor.add(() => {
        hasA.push(dictionary.containsKey("a"));
      });
      reactor.add(() => {
        hasC.push(dictionary.containsKey("c"));
      });
      reactor.add(() => {
        counts.push(dictionary.count);
      });
      reactor.add(() => {
        const found = dictionary.tryGetValues("c");
        groupC.push(found.found ? valuesOf(dictionary, "c") : "missing");
      });
      box.drain();
      dictionary.clear();
      box.drain();
      assert.deepStrictEqual(hasA, [true, false]);
      assert.deepStrictEqual(hasC, [false]);
      assert.deepStrictEqual(counts, [3, 0]);
      assert.deepStrictEqual(groupC, ["missing"]);
      dictionary.clear();
      box.drain();
      assert.deepStrictEqual(counts, [3, 0]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("notifies presence only for keys the net change adds or removes", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const first = { id: 1, n: 1 };
      const next = { id: 1, n: 2 };
      const dictionary = new ReactiveMultiDictionary([["a", first], ["b", 2]], {
        valueEquals: (candidate, stored) => (candidate?.id ?? candidate) === (stored?.id ?? stored),
      });
      /** @type {boolean[]} */
      const hasA = [];
      /** @type {boolean[]} */
      const hasB = [];
      /** @type {number[]} */
      const counts = [];
      let groupReads = 0;
      reactor.add(() => {
        hasA.push(dictionary.containsKey("a"));
      });
      reactor.add(() => {
        hasB.push(dictionary.containsKey("b"));
      });
      reactor.add(() => {
        counts.push(dictionary.count);
      });
      reactor.add(() => {
        groupReads++;
        dictionary.contains("a", first);
        dictionary.tryGetValues("a");
      });
      box.drain();
      assert.equal(dictionary.set([["a", next], ["b", 2]]), false);
      box.drain();
      assert.deepStrictEqual(hasA, [true]);
      assert.deepStrictEqual(counts, [2]);
      assert.equal(groupReads, 1);
      assert.equal(valuesOf(dictionary, "a")[0], first);

      assert.equal(dictionary.apply([
        { kind: "removed", key: "a", value: first },
        { kind: "added", key: "a", value: next },
      ]), true);
      box.drain();
      assert.deepStrictEqual(hasA, [true]);
      assert.deepStrictEqual(hasB, [true]);
      assert.deepStrictEqual(counts, [2, 2]);
      assert.equal(groupReads, 2);
      assert.equal(valuesOf(dictionary, "a")[0], next);

      dictionary.set([["b", 2], ["c", 3]]);
      box.drain();
      assert.deepStrictEqual(hasA, [true, false]);
      assert.deepStrictEqual(hasB, [true]);
      assert.deepStrictEqual(counts, [2, 2, 2]);
      assert.equal(dictionary.keyCount, 2);
      assert.equal(box.errors.length, 0);
    });
  });

  it("a group read reruns when a different value under that key changes", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const dictionary = new ReactiveMultiDictionary([["a", 1], ["a", 2], ["b", 3]]);
      /** @type {boolean[]} */
      const hasOne = [];
      /** @type {boolean[]} */
      const present = [];
      let other = 0;
      reactor.add(() => {
        hasOne.push(dictionary.contains("a", 1));
      });
      reactor.add(() => {
        present.push(dictionary.containsKey("a"));
      });
      reactor.add(() => {
        other++;
        dictionary.contains("b", 3);
      });
      box.drain();
      dictionary.remove("a", 2);
      box.drain();
      assert.deepStrictEqual(hasOne, [true, true]);
      assert.deepStrictEqual(present, [true]);
      assert.equal(other, 1);
      dictionary.add("b", 4);
      box.drain();
      assert.deepStrictEqual(hasOne, [true, true]);
      assert.equal(other, 2);
      assert.equal(box.errors.length, 0);
    });
  });

  it("enumeration and keys subscribe to the whole multi-dictionary", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const dictionary = new ReactiveMultiDictionary([["a", 1]]);
      /** @type {string[][]} */
      const seen = [];
      let early = 0;
      reactor.add(() => {
        seen.push(pairs(dictionary).map(([key]) => String(key)));
      });
      reactor.add(() => {
        early++;
        for (const [key] of dictionary) {
          if (key === "a") break;
        }
        dictionary.keys;
      });
      box.drain();
      dictionary.add("a", 2);
      box.drain();
      assert.deepStrictEqual(seen, [["a"], ["a", "a"]]);
      assert.equal(early, 2);
      assert.equal(box.errors.length, 0);
    });
  });

  it("does not subscribe when code reads a picture or the sort flags", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const dictionary = new ReactiveMultiDictionary([["a", 1], ["b", 2]], {
        keyCompare: byText,
      });
      const picture = dictionary.entries;
      let runs = 0;
      /** @type {unknown[]} */
      const seen = [];
      reactor.add(() => {
        runs++;
        seen.push(
          picture.count,
          picture.keyCount,
          picture.containsKey("b"),
          picture.contains("a", 1),
          picture.tryGetValues("a").found,
          [...picture.keys].join(","),
          pairs(picture).length,
          picture.diff(undefined).length,
          dictionary.keysSorted,
          dictionary.valuesSorted,
        );
      });
      box.drain();
      dictionary.add("c", 3);
      dictionary.remove("a", 1);
      dictionary.clear();
      box.drain();
      assert.equal(runs, 1);
      assert.deepStrictEqual(seen, [2, 2, true, true, true, "a,b", 2, 2, true, false]);
      assert.deepStrictEqual(pairs(picture), [["a", 1], ["b", 2]]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("coalesces several writes into one scheduled run and does not run them inline", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const dictionary = new ReactiveMultiDictionary();
      /** @type {Array<Array<[string, number]>>} */
      const seen = [];
      reactor.add(() => {
        seen.push(/** @type {Array<[string, number]>} */ (pairs(dictionary)));
      });
      box.drain();
      dictionary.add("a", 1);
      dictionary.add("a", 2);
      dictionary.remove("a", 1);
      dictionary.add("b", 3);
      assert.deepStrictEqual(seen, [[]]);
      box.drain();
      assert.deepStrictEqual(seen, [[], [["a", 2], ["b", 3]]]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("a reaction that writes without reading is not scheduled again", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const dictionary = new ReactiveMultiDictionary();
      let runs = 0;
      reactor.add(() => {
        runs++;
        if (runs === 1) {
          dictionary.add("a", 1);
          dictionary.add("a", 2);
          dictionary.remove("a", 1);
          dictionary.set([["b", 3]]);
          dictionary.apply([
            { kind: "removed", key: "b", value: 3 },
            { kind: "added", key: "c", value: 4 },
          ]);
          dictionary.clear();
        }
      });
      box.drain();
      assert.equal(runs, 1);
      assert.equal(dictionary.count, 0);
      assert.equal(box.errors.length, 0);
    });
  });

  it("sees the final picture when a run writes several times", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const dictionary = new ReactiveMultiDictionary();
      /** @type {Array<Array<[string, number]>>} */
      const seen = [];
      reactor.add(() => {
        seen.push(/** @type {Array<[string, number]>} */ (pairs(dictionary)));
        if (seen.length === 1) {
          dictionary.add("a", 1);
          dictionary.add("b", 2);
          dictionary.remove("a", 1);
          dictionary.add("b", 3);
        }
      });
      box.drain();
      assert.deepStrictEqual(seen, [[], [["b", 2], ["b", 3]]]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("does not subscribe a read made while recording is paused", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const dictionary = new ReactiveMultiDictionary([["a", 1]]);
      let runs = 0;
      reactor.add(() => {
        runs++;
        Reaction.pause(() => {
          dictionary.count;
          dictionary.keyCount;
          dictionary.entries;
          dictionary.keys;
          dictionary.containsKey("a");
          dictionary.containsKey("missing");
          dictionary.tryGetValues("a");
          dictionary.contains("a", 1);
          dictionary.keysSorted;
          dictionary.valuesSorted;
          for (const _pair of dictionary) {
            /* snapshot, still paused */
          }
        });
      });
      box.drain();
      dictionary.add("a", 2);
      dictionary.remove("a");
      dictionary.clear();
      box.drain();
      assert.equal(runs, 1);
      assert.equal(box.errors.length, 0);
    });
  });

  it("does not run a disposed reaction, including one already queued", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const dictionary = new ReactiveMultiDictionary();
      let runs = 0;
      const reaction = reactor.add(() => {
        runs++;
        dictionary.containsKey("a");
        dictionary.contains("a", 1);
      });
      box.drain();
      dictionary.add("a", 1);
      reaction?.dispose();
      box.drain();
      assert.equal(runs, 1);
      dictionary.remove("a", 1);
      box.drain();
      assert.equal(runs, 1);
      assert.equal(reaction?.disposed, true);
      assert.equal(box.errors.length, 0);
    });
  });

  it("does not run reactions after the reactor is disposed", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const dictionary = new ReactiveMultiDictionary([["a", 1]]);
      let runs = 0;
      reactor.add(() => {
        runs++;
        dictionary.containsKey("a");
        dictionary.tryGetValues("a");
        dictionary.count;
        dictionary.keyCount;
      });
      box.drain();
      reactor.dispose();
      dictionary.add("a", 2);
      dictionary.clear();
      box.drain();
      assert.equal(runs, 1);
      assert.equal(box.errors.length, 0);
    });
  });
});

describe("ReactiveMultiDictionary pictures", () => {
  it("keeps an old picture intact after later writes", () => {
    const key = { id: "a" };
    const dictionary = new ReactiveMultiDictionary([[key, 1], [key, 2], ["b", 3]]);
    const before = dictionary.entries;
    assert.equal(Object.isFrozen(before), true);
    assert.throws(() => {
      before.count = 9;
    }, TypeError);
    dictionary.add(key, 4);
    dictionary.remove(key, 1);
    dictionary.clear();
    assert.equal(before.count, 3);
    assert.equal(before.keyCount, 2);
    assert.equal(before.contains(key, 1), true);
    assert.equal(before.containsKey("b"), true);
    assert.equal(before.keys[0], key);
    assert.deepStrictEqual(pairs(before), [[key, 1], [key, 2], ["b", 3]]);
    assert.deepStrictEqual(pairs(dictionary), []);
    assert.notEqual(dictionary.entries, before);
    assert.equal(dictionary.entries, dictionary.entries);
  });

  it("reuses the empty picture after the last pair leaves", () => {
    const dictionary = new ReactiveMultiDictionary();
    const empty = dictionary.entries;
    dictionary.add("a", 1);
    dictionary.remove("a", 1);
    assert.equal(dictionary.entries, empty);
    dictionary.add("a", 1);
    dictionary.add("a", 2);
    dictionary.clear();
    assert.equal(dictionary.entries, empty);
    const filled = new ReactiveMultiDictionary([["a", 1], ["b", 2]]);
    const picture = filled.entries;
    assert.equal(filled.add("a", 1), false);
    assert.equal(filled.remove("missing"), false);
    filled.clear();
    const cleared = filled.entries;
    filled.clear();
    assert.equal(filled.entries, cleared);
    assert.notEqual(filled.entries, empty);
    assert.notEqual(cleared, picture);
    assert.deepStrictEqual(picture.diff(picture), []);
    assert.deepStrictEqual(empty.diff(null), []);
    assert.deepStrictEqual(empty.diff(undefined), []);
    assert.deepStrictEqual(empty.diff(), []);
    assert.equal(empty.diff(), empty.diff(null));
    assert.equal(Object.isFrozen(empty.diff()), true);
  });

  it("diffs unsorted pairs as removals then additions, in enumeration order", () => {
    const dictionary = new ReactiveMultiDictionary([["a", 1], ["a", 2], ["b", 3]]);
    const before = dictionary.entries;
    dictionary.set([["a", 2], ["a", 4], ["c", 5]]);
    const changes = dictionary.entries.diff(before);
    assert.deepStrictEqual(changes, [
      { kind: "removed", key: "a", value: 1 },
      { kind: "added", key: "a", value: 4 },
      { kind: "removed", key: "b", value: 3 },
      { kind: "added", key: "c", value: 5 },
    ]);
    assert.equal(Object.isFrozen(changes), true);
    assert.equal(Object.isFrozen(changes[0]), true);
    assert.equal(Object.hasOwn(changes[0], "previous"), false);
    assert.equal(Object.hasOwn(changes[0], "previousValue"), false);
    assert.deepStrictEqual(pairs(before), [["a", 1], ["a", 2], ["b", 3]]);
    assert.equal(ChangeKind.added, "added");
    assert.equal(ChangeKind.removed, "removed");

    const first = { id: 1, n: 1 };
    const next = { id: 1, n: 2 };
    const swapped = new ReactiveMultiDictionary([["a", first]], {
      valueEquals: (candidate, stored) => candidate.id === stored.id,
    });
    const older = swapped.entries;
    swapped.apply([
      { kind: "removed", key: "a", value: first },
      { kind: "added", key: "a", value: next },
    ]);
    assert.deepStrictEqual(swapped.entries.diff(older), [
      { kind: "removed", key: "a", value: first },
      { kind: "added", key: "a", value: next },
    ]);
    assert.equal(swapped.entries.diff(older)[0].value, first);
    assert.equal(swapped.entries.diff(older)[1].value, next);
  });

  it("diffs a sorted multi-dictionary in key order and value order", () => {
    const dictionary = new ReactiveMultiDictionary([
      ["a", 1],
      ["a", 3],
      ["c", 2],
      ["e", 5],
    ], {
      keyCompare: byText,
      valueCompare: (a, b) => a - b,
    });
    const before = dictionary.entries;
    dictionary.set([
      ["a", 1],
      ["a", 4],
      ["b", 0],
      ["c", 2],
      ["d", 9],
    ]);
    assert.deepStrictEqual(dictionary.keys, ["a", "b", "c", "d"]);
    assert.deepStrictEqual(valuesOf(dictionary, "a"), [1, 4]);
    assert.deepStrictEqual(dictionary.entries.diff(before), [
      { kind: "removed", key: "a", value: 3 },
      { kind: "added", key: "a", value: 4 },
      { kind: "added", key: "b", value: 0 },
      { kind: "added", key: "d", value: 9 },
      { kind: "removed", key: "e", value: 5 },
    ]);
  });

  it("treats a null previous as empty and rejects a picture from another multi-dictionary", () => {
    const dictionary = new ReactiveMultiDictionary([[undefined, "u"], [undefined, "v"]]);
    const other = new ReactiveMultiDictionary([[undefined, "u"], [undefined, "v"]]);
    assert.equal(dictionary.containsKey(undefined), true);
    assert.deepStrictEqual(dictionary.entries.diff(null), [
      { kind: "added", key: undefined, value: "u" },
      { kind: "added", key: undefined, value: "v" },
    ]);
    assert.deepStrictEqual(dictionary.entries.diff(), dictionary.entries.diff(null));
    assert.throws(
      () => dictionary.entries.diff(other.entries),
      (error) => error instanceof ReactiveException
        && error.message === "Versions can only be compared if they come from the same multi-dictionary.",
    );
    assert.throws(
      () => dictionary.entries.diff(/** @type {any} */ (dictionary)),
      ReactiveException,
    );
    assert.deepStrictEqual(pairs(other), [[undefined, "u"], [undefined, "v"]]);
    assert.throws(() => dictionary.entries.containsKey(null), TypeError);
    assert.equal(dictionary.entries.contains("missing", "u"), false);
  });
});
