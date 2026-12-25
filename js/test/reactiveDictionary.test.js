import { describe, it } from "node:test";
import assert from "node:assert/strict";
import {
  ChangeKind,
  DictionaryVersion,
  Reaction,
  ReactiveDictionary,
  ReactiveException,
  Register,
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

/** @param {ReactiveDictionary | DictionaryVersion} dictionary */
function pairs(dictionary) {
  return [...dictionary];
}

describe("ReactiveDictionary construction", () => {
  it("starts empty or from entries and does not need a scheduler", () => {
    const empty = new ReactiveDictionary();
    const blank = new ReactiveDictionary(undefined);
    const fromArray = new ReactiveDictionary([]);
    assert.equal(empty.count, 0);
    assert.equal(blank.count, 0);
    assert.equal(fromArray.count, 0);
    assert.equal(empty.sorted, false);
    assert.deepStrictEqual(pairs(empty), []);
    assert.deepStrictEqual(empty.keys, []);
    assert.deepStrictEqual(empty.values, []);
    assert.ok(empty instanceof Register);
    assert.equal(ReactiveDictionary.Version, DictionaryVersion);
    assert.ok(empty.entries instanceof DictionaryVersion);
    assert.equal(Object.isFrozen(empty.entries), true);
    assert.equal(empty.entries, empty.entries);

    const dictionary = new ReactiveDictionary([["a", 1], { key: "b", value: 2 }, ["a", 9]]);
    assert.equal(dictionary.count, 2);
    assert.equal(dictionary.get("a"), 1);
    assert.equal(dictionary.entries.get("b"), 2);
    assert.deepStrictEqual(pairs(dictionary), [["a", 1], ["b", 2]]);
    assert.equal(dictionary.entries.tryGetValue("missing").found, false);
  });

  it("copies an iterable and keeps later edits of the source off the dictionary", () => {
    const source = [["a", 1], ["b", 2]];
    const dictionary = new ReactiveDictionary(source);
    source.push(["c", 3]);
    source[0][1] = 9;
    assert.equal(dictionary.get("a"), 1);
    assert.equal(dictionary.containsKey("c"), false);

    function* generate() {
      yield ["a", 1];
      yield { key: "b", value: 2 };
    }
    assert.deepStrictEqual(pairs(new ReactiveDictionary(generate())), [["a", 1], ["b", 2]]);
    assert.deepStrictEqual(
      pairs(new ReactiveDictionary(new Map([["a", 1], ["b", 2]]))),
      [["a", 1], ["b", 2]],
    );
  });

  it("rejects null, a non-iterable, a bad entry, a null key, and bad options", () => {
    assert.throws(() => new ReactiveDictionary(null), TypeError);
    assert.throws(() => new ReactiveDictionary(1), TypeError);
    assert.throws(() => new ReactiveDictionary("ab"), TypeError);
    assert.throws(() => new ReactiveDictionary([["a"]]), TypeError);
    assert.throws(() => new ReactiveDictionary([[null, 1]]), TypeError);
    assert.throws(() => new ReactiveDictionary([["a", 1], [null, 2]]), TypeError);
    assert.throws(() => new ReactiveDictionary([], "options"), TypeError);
    assert.throws(() => new ReactiveDictionary([], []), TypeError);
    assert.throws(
      () => new ReactiveDictionary([], { keyEquals: /** @type {any} */ ("nope") }),
      TypeError,
    );
    assert.throws(
      () => new ReactiveDictionary([], { valueEquals: /** @type {any} */ ("nope") }),
      TypeError,
    );
    assert.throws(
      () => new ReactiveDictionary([], { compare: /** @type {any} */ ("nope") }),
      TypeError,
    );
    assert.equal(new ReactiveDictionary([], null).count, 0);
    const options = new ReactiveDictionary({ key: "a", value: 1 });
    assert.equal(options.count, 0);
  });

  it("keeps a name, the first key instance, and compares values with valueEquals", () => {
    const key = { id: "a" };
    const value = { id: 1, n: 1 };
    const dictionary = new ReactiveDictionary([[key, value], [{ id: "a" }, { id: 1, n: 9 }]], {
      name: "people",
      keyEquals: (candidate, stored) => candidate.id === stored.id,
      valueEquals: (candidate, stored) => candidate.id === stored.id,
    });
    assert.equal(dictionary.name, "people");
    assert.equal(dictionary.count, 1);
    assert.equal(dictionary.keys[0], key);
    assert.equal(dictionary.get(key), value);
    assert.equal(dictionary.set({ id: "a" }, { id: 1, n: 4 }), false);
    assert.equal(dictionary.get(key), value);
    assert.equal(dictionary.keys[0], key);
  });

  it("orders keys with compare and does not consult keyEquals", () => {
    const dictionary = new ReactiveDictionary([
      [{ id: "b", n: 1 }, 1],
      [{ id: "a", n: 2 }, 2],
      [{ id: "b", n: 9 }, 9],
    ], {
      keyEquals: () => false,
      compare: (a, b) => (a.id < b.id ? -1 : a.id > b.id ? 1 : 0),
    });
    assert.equal(dictionary.sorted, true);
    assert.equal(dictionary.count, 2);
    assert.deepStrictEqual(dictionary.keys.map((item) => item.id), ["a", "b"]);
    assert.equal(dictionary.keys[1].n, 1);
    assert.equal(dictionary.add({ id: "a", n: 5 }, 8), false);
    assert.equal(dictionary.get({ id: "a" }), 2);
    assert.equal(dictionary.set({ id: "a", n: 7 }, 4), true);
    assert.equal(dictionary.keys[0].n, 2);
    assert.equal(dictionary.get({ id: "b" }), 1);
  });

  it("does not subscribe or notify while it is constructed", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      let runs = 0;
      /** @type {ReactiveDictionary | null} */
      let created = null;
      reactor.add(() => {
        runs++;
        created = new ReactiveDictionary([["a", 1]]);
      });
      box.drain();
      assert.equal(runs, 1);
      created?.set("a", 2);
      box.drain();
      assert.equal(runs, 1);
      assert.equal(created?.get("a"), 2);
      assert.equal(box.errors.length, 0);
    });
  });
});

describe("ReactiveDictionary edits", () => {
  it("adds, replaces, and removes keys, and keeps insertion order", () => {
    const dictionary = new ReactiveDictionary();
    assert.equal(dictionary.add("b", 1), true);
    assert.equal(dictionary.add("a", 2), true);
    assert.equal(dictionary.add("b", 9), false);
    assert.equal(dictionary.get("b"), 1);
    assert.equal(dictionary.set("b", 3), true);
    assert.equal(dictionary.setValue("c", 4), true);
    assert.deepStrictEqual(pairs(dictionary), [["b", 3], ["a", 2], ["c", 4]]);
    assert.deepStrictEqual(dictionary.exchange("a", 8), { changed: true, oldValue: 2 });
    assert.deepStrictEqual(dictionary.exchange("a", 8), { changed: false, oldValue: 8 });
    assert.deepStrictEqual(dictionary.exchange("d", undefined), { changed: true, oldValue: undefined });
    assert.equal(dictionary.tryGetValue("d").found, true);
    assert.equal(dictionary.remove("missing"), false);
    assert.equal(dictionary.remove("d"), true);
    assert.equal(dictionary.containsKey("d"), false);
    dictionary.clear();
    assert.equal(dictionary.count, 0);
    dictionary.clear();
    assert.deepStrictEqual(pairs(dictionary), []);
  });

  it("stores null and undefined, and tells a missing key from a stored undefined", () => {
    const dictionary = new ReactiveDictionary([["n", null]]);
    assert.equal(dictionary.get("n"), null);
    assert.equal(dictionary.set("u", undefined), true);
    const stored = dictionary.tryGetValue("u");
    const missing = dictionary.tryGetValue("missing");
    assert.deepStrictEqual(stored, { found: true, value: undefined });
    assert.deepStrictEqual(missing, { found: false, value: undefined });
    assert.throws(
      () => dictionary.get("missing"),
      (error) => error instanceof Error
        && !(error instanceof ReactiveException)
        && error.message === "The given key was not present in the dictionary.",
    );
    assert.throws(
      () => dictionary.entries.get("missing"),
      (error) => error instanceof Error
        && error.message === "The given key was not present in the dictionary.",
    );
  });

  it("treats NaN as one key and -0 as distinct from 0", () => {
    const dictionary = new ReactiveDictionary();
    dictionary.set(Number.NaN, "n");
    dictionary.set(Number.NaN, "n2");
    dictionary.set(0, "pos");
    dictionary.set(-0, "neg");
    assert.equal(dictionary.count, 3);
    assert.equal(dictionary.get(Number.NaN), "n2");
    assert.equal(dictionary.get(0), "pos");
    assert.equal(dictionary.get(-0), "neg");
    assert.equal(dictionary.containsKey(Number.NaN), true);
  });

  it("keeps the stored key when a value is replaced", () => {
    const key = { id: "a" };
    const dictionary = new ReactiveDictionary([[key, 1]], {
      keyEquals: (candidate, stored) => candidate.id === stored.id,
    });
    assert.equal(dictionary.set({ id: "a" }, 2), true);
    assert.equal(dictionary.keys[0], key);
    assert.equal(dictionary.get({ id: "a" }), 2);
    assert.equal(dictionary.add({ id: "a" }, 3), false);
    assert.equal(dictionary.get(key), 2);
    const calls = [];
    const compared = new ReactiveDictionary([["stored", 1]], {
      valueEquals(candidate, stored) {
        calls.push([candidate, stored]);
        return false;
      },
    });
    assert.equal(compared.set("stored", "next"), true);
    assert.deepStrictEqual(calls, [["next", 1]]);
    assert.equal(compared.set("fresh", 1), true);
    assert.deepStrictEqual(calls, [["next", 1]]);
  });

  it("rejects a null key and a bad apply without publishing", () => {
    const dictionary = new ReactiveDictionary([["a", 1]]);
    const picture = dictionary.entries;
    assert.throws(() => dictionary.set(null, 1), TypeError);
    assert.throws(() => dictionary.add(null, 1), TypeError);
    assert.throws(() => dictionary.get(null), TypeError);
    assert.throws(() => dictionary.containsKey(null), TypeError);
    assert.throws(() => dictionary.remove(null), TypeError);
    assert.throws(() => dictionary.tryGetValue(null), TypeError);
    assert.throws(() => dictionary.entries.containsKey(null), TypeError);
    assert.throws(() => dictionary.setValue("a"), TypeError);
    assert.throws(() => dictionary.exchange("a"), TypeError);
    assert.throws(
      () => dictionary.apply([{ kind: "removed", key: "missing", value: 1 }]),
      (error) => error instanceof ReactiveException
        && error.message === "Apply cannot remove a key that is not in the dictionary.",
    );
    assert.throws(
      () => dictionary.apply([{ kind: "added", key: "a", value: 2 }]),
      (error) => error instanceof ReactiveException
        && error.message === "Apply cannot add a key that is already in the dictionary.",
    );
    assert.throws(
      () => dictionary.apply([{ kind: "updated", key: "missing", value: 1 }]),
      (error) => error instanceof ReactiveException
        && error.message === "Apply cannot update a key that is not in the dictionary.",
    );
    assert.throws(
      () => dictionary.apply([{ kind: "moved", key: "a", value: 1 }]),
      (error) => error instanceof ReactiveException
        && error.message === "Apply cannot use an unrecognised change.",
    );
    assert.throws(() => dictionary.apply(null), TypeError);
    assert.throws(() => dictionary.apply([{ kind: "added", key: null, value: 1 }]), TypeError);
    assert.equal(dictionary.entries, picture);
    assert.deepStrictEqual(pairs(dictionary), [["a", 1]]);
  });

  it("applies removed, then added, then updated, as one net change", () => {
    const dictionary = new ReactiveDictionary([["a", 1], ["b", 2]]);
    assert.equal(dictionary.apply([
      { kind: "added", key: "c", value: 4 },
      { kind: "removed", key: "a", value: 1 },
      { kind: "updated", key: "b", value: 3 },
    ]), true);
    assert.deepStrictEqual(pairs(dictionary), [["b", 3], ["c", 4]]);

    const same = new ReactiveDictionary([["a", 1]]);
    const picture = same.entries;
    assert.equal(same.apply([
      { kind: "removed", key: "a", value: 1 },
      { kind: "added", key: "a", value: 1 },
    ]), false);
    assert.equal(same.values, picture.values);
    assert.equal(same.entries, picture);
    assert.equal(same.apply([{ kind: "updated", key: "a", value: 1 }]), false);
    assert.equal(same.apply([
      { kind: "removed", key: "a" },
      { kind: "added", key: "a", value: 5 },
    ]), true);
    assert.equal(same.get("a"), 5);
    assert.equal(same.keys[0], "a");

    const kept = { id: "k" };
    const added = { id: "k" };
    const keyed = new ReactiveDictionary([[kept, 1]], {
      keyEquals: (candidate, stored) => candidate.id === stored.id,
    });
    assert.equal(keyed.apply([
      { kind: "removed", key: kept },
      { kind: "added", key: added, value: 6 },
    ]), true);
    assert.equal(keyed.keys[0], added);
    assert.equal(keyed.get(kept), 6);
    assert.equal(keyed.apply([{ kind: "updated", key: { id: "k" }, value: 7 }]), true);
    assert.equal(keyed.keys[0], added);
    assert.equal(keyed.get(added), 7);
  });

  it("walks a snapshot, so a write during iteration does not change the walk", () => {
    const dictionary = new ReactiveDictionary([["a", 1], ["b", 2], ["c", 3]]);
    /** @type {Array<[string, number]>} */
    const seen = [];
    for (const pair of dictionary) {
      seen.push(pair);
      if (pair[0] === "a") dictionary.clear();
    }
    assert.deepStrictEqual(seen, [["a", 1], ["b", 2], ["c", 3]]);
    assert.equal(dictionary.count, 0);
  });

  it("refuses whole-dictionary assignment", () => {
    const dictionary = new ReactiveDictionary([["a", 1]]);
    const picture = dictionary.entries;
    assert.throws(() => dictionary.value, TypeError);
    assert.throws(() => {
      dictionary.value = /** @type {any} */ ([]);
    }, TypeError);
    assert.equal(dictionary.entries, picture);
  });

  it("lets a throwing comparer reach the writer and store nothing", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const dictionary = new ReactiveDictionary([["a", 1]], {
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
      assert.throws(() => dictionary.set("a", 2), /bad value/);
      assert.equal(dictionary.get("a"), 1);
      assert.equal(dictionary.set("b", 3), true);
      box.drain();
      assert.equal(runs, 2);

      const keys = new ReactiveDictionary({
        keyEquals() {
          throw new Error("bad key");
        },
      });
      assert.equal(keys.set("a", 1), true);
      assert.throws(() => keys.set("b", 2), /bad key/);
      assert.throws(() => keys.containsKey("a"), /bad key/);
      assert.equal(keys.count, 1);
      assert.deepStrictEqual(pairs(keys), [["a", 1]]);
      const sorted = new ReactiveDictionary([["a", 1]], {
        compare() {
          throw new Error("bad compare");
        },
      });
      assert.throws(() => sorted.set("b", 2), /bad compare/);
      assert.deepStrictEqual(pairs(sorted), [["a", 1]]);
      assert.equal(box.errors.length, 0);
    });
  });
});

describe("ReactiveDictionary tracking", () => {
  it("reruns whole-dictionary readers when the picture changes, not on an equal write", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const dictionary = new ReactiveDictionary([["a", 1]]);
      /** @type {number[]} */
      const counts = [];
      /** @type {string[][]} */
      const keys = [];
      let sortedReads = 0;
      reactor.add(() => {
        counts.push(dictionary.count);
      });
      reactor.add(() => {
        keys.push([...dictionary.keys]);
      });
      reactor.add(() => {
        sortedReads++;
        dictionary.sorted;
      });
      box.drain();
      dictionary.set("a", 1);
      box.drain();
      assert.deepStrictEqual(counts, [1]);
      assert.deepStrictEqual(keys, [["a"]]);
      assert.equal(sortedReads, 1);
      dictionary.set("a", 2);
      assert.deepStrictEqual(counts, [1]);
      box.drain();
      assert.deepStrictEqual(counts, [1, 1]);
      assert.deepStrictEqual(keys, [["a"], ["a"]]);
      assert.equal(sortedReads, 1);
      assert.equal(box.errors.length, 0);
    });
  });

  it("splits presence from the value, and leaves another key alone", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const dictionary = new ReactiveDictionary([["a", 1], ["b", 2]]);
      /** @type {boolean[]} */
      const hasA = [];
      /** @type {boolean[]} */
      const hasB = [];
      /** @type {boolean[]} */
      const hasC = [];
      /** @type {Array<number | string>} */
      const valueA = [];
      /** @type {Array<number | string>} */
      const valueB = [];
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
        valueA.push(dictionary.tryGetValue("a").value ?? "missing");
      });
      reactor.add(() => {
        const found = dictionary.tryGetValue("b");
        valueB.push(found.found ? found.value : "missing");
      });
      box.drain();
      dictionary.set("a", 9);
      box.drain();
      assert.deepStrictEqual(hasA, [true]);
      assert.deepStrictEqual(hasB, [true]);
      assert.deepStrictEqual(hasC, [false]);
      assert.deepStrictEqual(valueA, [1, 9]);
      assert.deepStrictEqual(valueB, [2]);

      dictionary.add("c", 3);
      box.drain();
      assert.deepStrictEqual(hasA, [true]);
      assert.deepStrictEqual(hasB, [true]);
      assert.deepStrictEqual(hasC, [false, true]);
      assert.deepStrictEqual(valueB, [2]);

      dictionary.remove("b");
      box.drain();
      assert.deepStrictEqual(hasB, [true, false]);
      assert.deepStrictEqual(valueB, [2, "missing"]);
      assert.deepStrictEqual(hasA, [true]);
      assert.deepStrictEqual(valueA, [1, 9]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("subscribes a missing key and runs again when that key appears", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const dictionary = new ReactiveDictionary();
      /** @type {boolean[]} */
      const present = [];
      /** @type {Array<number | string>} */
      const values = [];
      let nullReads = 0;
      reactor.add(() => {
        present.push(dictionary.containsKey("a"));
      });
      reactor.add(() => {
        const found = dictionary.tryGetValue("a");
        values.push(found.found ? found.value : "missing");
      });
      reactor.add(() => {
        nullReads++;
        try {
          dictionary.containsKey(null);
        } catch (error) {
          if (!(error instanceof TypeError)) throw error;
        }
      });
      box.drain();
      dictionary.set("b", 1);
      box.drain();
      assert.deepStrictEqual(present, [false]);
      assert.deepStrictEqual(values, ["missing"]);
      assert.equal(nullReads, 1);

      dictionary.set("a", 4);
      box.drain();
      assert.deepStrictEqual(present, [false, true]);
      assert.deepStrictEqual(values, ["missing", 4]);
      dictionary.set("a", 5);
      box.drain();
      assert.deepStrictEqual(present, [false, true]);
      assert.deepStrictEqual(values, ["missing", 4, 5]);
      assert.equal(nullReads, 1);
      assert.equal(box.errors.length, 0);
    });
  });

  it("subscribes get before it throws for a missing key", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const dictionary = new ReactiveDictionary();
      let runs = 0;
      /** @type {Array<number | string>} */
      const seen = [];
      reactor.add(() => {
        runs++;
        seen.push(dictionary.get("a"));
      });
      box.drain();
      assert.equal(runs, 1);
      assert.equal(box.errors.length, 1);
      assert.match(/** @type {Error} */ (box.errors[0]).message, /not present/);
      dictionary.set("a", 4);
      box.drain();
      assert.equal(runs, 2);
      assert.deepStrictEqual(seen, [4]);
      dictionary.remove("a");
      box.drain();
      assert.equal(runs, 3);
      assert.equal(box.errors.length, 2);
    });
  });

  it("clear notifies keys that were present and leaves an absent key alone", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const dictionary = new ReactiveDictionary([["a", 1], ["b", 2]]);
      /** @type {boolean[]} */
      const hasA = [];
      /** @type {boolean[]} */
      const hasC = [];
      /** @type {number[]} */
      const counts = [];
      reactor.add(() => {
        hasA.push(dictionary.containsKey("a"));
      });
      reactor.add(() => {
        hasC.push(dictionary.containsKey("c"));
      });
      reactor.add(() => {
        counts.push(dictionary.count);
      });
      box.drain();
      dictionary.clear();
      box.drain();
      assert.deepStrictEqual(hasA, [true, false]);
      assert.deepStrictEqual(hasC, [false]);
      assert.deepStrictEqual(counts, [2, 0]);
      dictionary.clear();
      box.drain();
      assert.deepStrictEqual(counts, [2, 0]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("apply notifies presence only for keys the net change adds or removes", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const dictionary = new ReactiveDictionary([["a", 1], ["b", 2]]);
      /** @type {boolean[]} */
      const hasA = [];
      /** @type {boolean[]} */
      const hasB = [];
      /** @type {Array<number | string>} */
      const valueB = [];
      let wholes = 0;
      reactor.add(() => {
        hasA.push(dictionary.containsKey("a"));
      });
      reactor.add(() => {
        hasB.push(dictionary.containsKey("b"));
      });
      reactor.add(() => {
        const found = dictionary.tryGetValue("b");
        valueB.push(found.found ? found.value : "missing");
      });
      reactor.add(() => {
        wholes++;
        dictionary.count;
      });
      box.drain();
      assert.equal(dictionary.apply([
        { kind: "removed", key: "b" },
        { kind: "added", key: "b", value: 9 },
      ]), true);
      box.drain();
      assert.deepStrictEqual(hasA, [true]);
      assert.deepStrictEqual(hasB, [true]);
      assert.deepStrictEqual(valueB, [2, 9]);
      assert.equal(wholes, 2);

      dictionary.apply([
        { kind: "removed", key: "a" },
        { kind: "added", key: "c", value: 3 },
      ]);
      box.drain();
      assert.deepStrictEqual(hasA, [true, false]);
      assert.deepStrictEqual(hasB, [true]);
      assert.equal(wholes, 3);
      assert.equal(dictionary.count, 2);
      assert.equal(box.errors.length, 0);
    });
  });

  it("enumeration and keys subscribe to the whole dictionary", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const dictionary = new ReactiveDictionary([["a", 1]]);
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
        dictionary.values;
      });
      box.drain();
      dictionary.set("b", 2);
      box.drain();
      assert.deepStrictEqual(seen, [["a"], ["a", "b"]]);
      assert.equal(early, 2);
      assert.equal(box.errors.length, 0);
    });
  });

  it("does not subscribe when code reads a picture", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const dictionary = new ReactiveDictionary([["a", 1], ["b", 2]]);
      const picture = dictionary.entries;
      let runs = 0;
      /** @type {unknown[]} */
      const seen = [];
      reactor.add(() => {
        runs++;
        seen.push(
          picture.count,
          picture.containsKey("b"),
          picture.get("a"),
          picture.tryGetValue("missing").found,
          pairs(picture).length,
          picture.keys.join(","),
          picture.diff(undefined).length,
        );
      });
      box.drain();
      dictionary.set("a", 9);
      dictionary.clear();
      box.drain();
      assert.equal(runs, 1);
      assert.deepStrictEqual(seen, [2, true, 1, false, 2, "a,b", 2]);
      assert.deepStrictEqual(pairs(picture), [["a", 1], ["b", 2]]);
      assert.equal(Object.isFrozen(picture.keys), true);
      assert.throws(() => {
        picture.keys.push("z");
      }, TypeError);
      assert.equal(box.errors.length, 0);
    });
  });

  it("coalesces several writes into one scheduled run and does not run them inline", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const dictionary = new ReactiveDictionary();
      /** @type {Array<Array<[string, number]>>} */
      const seen = [];
      reactor.add(() => {
        seen.push(/** @type {Array<[string, number]>} */ (pairs(dictionary)));
      });
      box.drain();
      dictionary.add("a", 1);
      dictionary.set("b", 2);
      dictionary.set("a", 3);
      dictionary.remove("b");
      assert.deepStrictEqual(seen, [[]]);
      box.drain();
      assert.deepStrictEqual(seen, [[], [["a", 3]]]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("a reaction that writes without reading is not scheduled again", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const dictionary = new ReactiveDictionary();
      let runs = 0;
      reactor.add(() => {
        runs++;
        if (runs === 1) {
          dictionary.add("a", 1);
          dictionary.set("a", 2);
          dictionary.remove("a");
          dictionary.apply([{ kind: "added", key: "b", value: 1 }]);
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
      const dictionary = new ReactiveDictionary();
      /** @type {Array<Array<[string, number]>>} */
      const seen = [];
      reactor.add(() => {
        seen.push(/** @type {Array<[string, number]>} */ (pairs(dictionary)));
        if (seen.length === 1) {
          dictionary.set("a", 1);
          dictionary.set("b", 2);
          dictionary.set("a", 3);
        }
      });
      box.drain();
      assert.deepStrictEqual(seen, [[], [["a", 3], ["b", 2]]]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("does not subscribe a read made while recording is paused", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const dictionary = new ReactiveDictionary([["a", 1]]);
      let runs = 0;
      reactor.add(() => {
        runs++;
        Reaction.pause(() => {
          dictionary.count;
          dictionary.entries;
          dictionary.keys;
          dictionary.values;
          dictionary.containsKey("a");
          dictionary.tryGetValue("missing");
          dictionary.get("a");
          for (const _pair of dictionary) {
            /* snapshot, still paused */
          }
        });
      });
      box.drain();
      dictionary.set("a", 2);
      dictionary.add("b", 3);
      dictionary.clear();
      box.drain();
      assert.equal(runs, 1);
      assert.equal(box.errors.length, 0);
    });
  });

  it("does not run a disposed reaction, including one already queued", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const dictionary = new ReactiveDictionary();
      let runs = 0;
      const reaction = reactor.add(() => {
        runs++;
        dictionary.containsKey("a");
      });
      box.drain();
      dictionary.set("a", 1);
      reaction?.dispose();
      box.drain();
      assert.equal(runs, 1);
      dictionary.remove("a");
      box.drain();
      assert.equal(runs, 1);
      assert.equal(reaction?.disposed, true);
      assert.equal(box.errors.length, 0);
    });
  });

  it("does not run reactions after the reactor is disposed", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const dictionary = new ReactiveDictionary([["a", 1]]);
      let runs = 0;
      reactor.add(() => {
        runs++;
        dictionary.get("a");
        dictionary.containsKey("a");
        dictionary.count;
      });
      box.drain();
      reactor.dispose();
      dictionary.set("a", 2);
      dictionary.clear();
      box.drain();
      assert.equal(runs, 1);
      assert.equal(box.errors.length, 0);
    });
  });
});

describe("ReactiveDictionary pictures", () => {
  it("keeps an old picture intact after later writes", () => {
    const key = { id: "a" };
    const dictionary = new ReactiveDictionary([[key, 1], ["b", 2]]);
    const before = dictionary.entries;
    assert.equal(Object.isFrozen(before), true);
    assert.throws(() => {
      before.count = 9;
    }, TypeError);
    dictionary.set(key, 9);
    dictionary.clear();
    assert.equal(before.count, 2);
    assert.equal(before.get(key), 1);
    assert.equal(before.keys[0], key);
    assert.deepStrictEqual(pairs(before), [[key, 1], ["b", 2]]);
    assert.deepStrictEqual(pairs(dictionary), []);
    assert.notEqual(dictionary.entries, before);
    assert.equal(dictionary.entries, dictionary.entries);
  });

  it("reuses the picture when a write is equal", () => {
    const dictionary = new ReactiveDictionary();
    const empty = dictionary.entries;
    dictionary.set("a", 1);
    dictionary.remove("a");
    assert.equal(dictionary.entries, empty);
    dictionary.set("a", 1);
    dictionary.clear();
    assert.equal(dictionary.entries, empty);
    const filled = new ReactiveDictionary([["a", 1], ["b", 2]]);
    const picture = filled.entries;
    assert.equal(filled.set("b", 2), false);
    assert.equal(filled.add("a", 9), false);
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
    assert.equal(Object.isFrozen(empty.diff()), true);
  });

  it("diffs unsorted changes as removals and updates, then additions", () => {
    const dictionary = new ReactiveDictionary([["a", 1], ["b", 2], ["c", 3]]);
    const before = dictionary.entries;
    dictionary.apply([
      { kind: "removed", key: "a" },
      { kind: "updated", key: "b", value: 9 },
      { kind: "added", key: "d", value: 4 },
    ]);
    const changes = dictionary.entries.diff(before);
    assert.deepStrictEqual(changes, [
      { kind: "removed", key: "a", value: 1 },
      { kind: "updated", key: "b", value: 9, previousValue: 2 },
      { kind: "added", key: "d", value: 4 },
    ]);
    assert.equal(Object.isFrozen(changes), true);
    assert.equal(Object.isFrozen(changes[1]), true);
    assert.equal(Object.hasOwn(changes[0], "previousValue"), false);
    assert.equal(Object.hasOwn(changes[1], "previousValue"), true);
    assert.equal(Object.hasOwn(changes[2], "previousValue"), false);
    assert.deepStrictEqual(pairs(before), [["a", 1], ["b", 2], ["c", 3]]);
    assert.equal(ChangeKind.updated, "updated");
  });

  it("diffs a sorted dictionary in key order", () => {
    const dictionary = new ReactiveDictionary([["a", 1], ["c", 3], ["e", 5]], {
      compare: (a, b) => (a < b ? -1 : a > b ? 1 : 0),
    });
    const before = dictionary.entries;
    dictionary.set("b", 2);
    dictionary.set("c", 9);
    dictionary.set("d", 4);
    dictionary.remove("e");
    assert.deepStrictEqual(dictionary.keys, ["a", "b", "c", "d"]);
    assert.deepStrictEqual(dictionary.entries.diff(before), [
      { kind: "added", key: "b", value: 2 },
      { kind: "updated", key: "c", value: 9, previousValue: 3 },
      { kind: "added", key: "d", value: 4 },
      { kind: "removed", key: "e", value: 5 },
    ]);
  });

  it("treats a null previous as empty and rejects a picture from another dictionary", () => {
    const dictionary = new ReactiveDictionary([[undefined, "u"]]);
    const other = new ReactiveDictionary([[undefined, "u"]]);
    assert.equal(dictionary.containsKey(undefined), true);
    assert.deepStrictEqual(dictionary.entries.diff(null), [
      { kind: "added", key: undefined, value: "u" },
    ]);
    assert.throws(
      () => dictionary.entries.diff(other.entries),
      (error) => error instanceof ReactiveException
        && error.message === "Versions can only be compared if they come from the same dictionary.",
    );
    assert.throws(() => dictionary.entries.diff(/** @type {any} */ (dictionary)), ReactiveException);
    assert.deepStrictEqual(pairs(other), [[undefined, "u"]]);
  });
});
