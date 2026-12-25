import { describe, it } from "node:test";
import assert from "node:assert/strict";
import {
  ChangeKind,
  ListVersion,
  Reaction,
  ReactiveException,
  ReactiveList,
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

/** @param {ReactiveList} list @param {number} index */
function readIndex(list, index) {
  try {
    return list.get(index);
  } catch (error) {
    if (error instanceof RangeError) return "missing";
    throw error;
  }
}

describe("ReactiveList construction", () => {
  it("starts empty or from an iterable and does not need a scheduler", () => {
    const empty = new ReactiveList();
    const blank = new ReactiveList(undefined);
    const fromArray = new ReactiveList([]);
    assert.equal(empty.count, 0);
    assert.equal(blank.count, 0);
    assert.equal(fromArray.count, 0);
    assert.deepStrictEqual([...empty], []);
    assert.ok(empty instanceof Register);
    assert.equal(ReactiveList.Version, ListVersion);
    assert.ok(empty.value instanceof ReactiveList.Version);
    assert.equal(Object.isFrozen(empty.value), true);

    const list = new ReactiveList(["a", "b", "c"]);
    assert.equal(list.count, 3);
    assert.equal(list.get(0), "a");
    assert.equal(list.at(2), "c");
    assert.equal(list.value.count, 3);
    assert.equal(list.value.at(1), "b");
    assert.equal(list.value.get(1), "b");
    assert.equal(Object.isFrozen(list.value), true);
    assert.equal(list.value, list.value);
  });

  it("copies an iterable and keeps later edits of the source off the list", () => {
    const source = ["a", "b"];
    const list = new ReactiveList(source);
    source.push("c");
    source[0] = "z";
    assert.deepStrictEqual([...list], ["a", "b"]);

    function* generate() {
      yield 1;
      yield 2;
    }
    assert.deepStrictEqual([...new ReactiveList(generate())], [1, 2]);
    assert.deepStrictEqual([...new ReactiveList(new Set(["a", "b"]))], ["a", "b"]);
  });

  it("rejects null, a non-iterable, and a bad options value", () => {
    assert.throws(() => new ReactiveList(null), TypeError);
    assert.throws(() => new ReactiveList(null, { name: "lines" }), TypeError);
    assert.throws(() => new ReactiveList(1), TypeError);
    assert.throws(() => new ReactiveList({ id: 1 }), TypeError);
    assert.throws(() => new ReactiveList([], "options"), TypeError);
    assert.throws(() => new ReactiveList([], []), TypeError);
    assert.throws(
      () => new ReactiveList([1], { equals: /** @type {any} */ ("nope") }),
      ReactiveException,
    );
  });

  it("keeps a name and compares elements with a custom equals", () => {
    const equals = (a, b) => a.id === b.id;
    const first = { id: 1, n: 1 };
    const same = { id: 1, n: 2 };
    const other = { id: 2, n: 3 };
    const list = new ReactiveList([first], { name: "lines", equals });
    assert.equal(list.name, "lines");
    assert.equal(list.set(0, same), false);
    assert.equal(list.get(0), first);
    assert.equal(list.contains({ id: 1 }), true);
    assert.equal(list.indexOf({ id: 1 }), 0);
    assert.equal(list.contains(other), false);
    assert.equal(list.remove(other), false);

    const before = list.value;
    assert.equal(list.set(0, other), true);
    assert.equal(list.get(0), other);
    assert.deepStrictEqual(list.value.diff(before), [
      { kind: ChangeKind.updated, index: 0, value: other, previous: first },
    ]);
    assert.equal(list.remove({ id: 2, n: 0 }), true);
    assert.deepStrictEqual([...list], []);
  });

  it("does not subscribe or notify while it is constructed", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      let runs = 0;
      /** @type {ReactiveList | null} */
      let created = null;
      reactor.add(() => {
        runs++;
        created = new ReactiveList([1, 2]);
      });
      assert.equal(runs, 0);
      box.drain();
      assert.equal(runs, 1);
      assert.deepStrictEqual(created == null ? [] : [...created], [1, 2]);
      created?.add(3);
      box.drain();
      assert.equal(runs, 1);
      assert.deepStrictEqual([.../** @type {ReactiveList} */ (created)], [1, 2, 3]);
      assert.equal(box.errors.length, 0);
    });
  });
});

describe("ReactiveList edits", () => {
  it("inserts at the start, middle, and end", () => {
    const list = new ReactiveList(["b", "d"]);
    list.insert(0, "a");
    list.insert(2, "c");
    list.insert(list.count, "e");
    list.add("f");
    assert.deepStrictEqual([...list], ["a", "b", "c", "d", "e", "f"]);
    assert.equal(list.indexOf("c"), 2);
    assert.equal(list.contains("f"), true);
  });

  it("rejects an insert outside 0..count and leaves the list", () => {
    const list = new ReactiveList(["a"]);
    const picture = list.value;
    assert.throws(() => list.insert(-1, "z"), RangeError);
    assert.throws(() => list.insert(2, "z"), RangeError);
    assert.throws(() => list.insert(1.5, "z"), RangeError);
    assert.equal(list.value, picture);
    assert.deepStrictEqual([...list], ["a"]);
  });

  it("removes the first match and reports a miss", () => {
    const list = new ReactiveList(["a", "b", "a"]);
    assert.equal(list.remove("missing"), false);
    assert.equal(list.remove("a"), true);
    assert.deepStrictEqual([...list], ["b", "a"]);
    assert.equal(list.indexOf("a"), 1);
    assert.equal(list.remove("a"), true);
    assert.equal(list.remove("a"), false);
    assert.deepStrictEqual([...list], ["b"]);
  });

  it("removes by index and rejects an index outside the list", () => {
    const list = new ReactiveList(["a", "b", "c"]);
    list.removeAt(1);
    assert.deepStrictEqual([...list], ["a", "c"]);
    list.removeAt(0);
    assert.deepStrictEqual([...list], ["c"]);
    const picture = list.value;
    assert.throws(() => list.removeAt(1), RangeError);
    assert.throws(() => list.removeAt(-1), RangeError);
    assert.throws(() => list.removeAt(0.5), RangeError);
    assert.equal(list.value, picture);
    assert.deepStrictEqual([...list], ["c"]);
  });

  it("replaces an element, keeps an equal write, and rejects a bad index", () => {
    const kept = { id: 1 };
    const list = new ReactiveList([kept, "b"]);
    const picture = list.value;
    assert.equal(list.set(0, kept), false);
    assert.equal(list.get(0), kept);
    assert.equal(list.value, picture);
    assert.equal(list.set(0, { id: 1 }), true);
    assert.notEqual(list.get(0), kept);
    assert.equal(list.set(1, "c"), true);
    assert.deepStrictEqual([...list].map((item) => item.id ?? item), [1, "c"]);
    const after = list.value;
    assert.throws(() => list.set(-1, "z"), RangeError);
    assert.throws(() => list.set(2, "z"), RangeError);
    assert.throws(() => list.set(Number.NaN, "z"), RangeError);
    assert.equal(list.value, after);
  });

  it("treats NaN as equal and -0 as distinct from 0", () => {
    const list = new ReactiveList([Number.NaN, 0]);
    assert.equal(list.contains(Number.NaN), true);
    assert.equal(list.indexOf(Number.NaN), 0);
    assert.equal(list.set(0, Number.NaN), false);
    assert.equal(list.contains(-0), false);
    assert.equal(list.set(1, -0), true);
    assert.equal(Object.is(list.get(1), -0), true);
    assert.equal(list.contains(0), false);
    assert.equal(list.contains(-0), true);
    assert.equal(list.set(1, -0), false);
    assert.equal(list.indexOf(-0), 1);
    assert.equal(list.indexOf(0), -1);
  });

  it("walks a snapshot, so a write during iteration does not change the walk", () => {
    const list = new ReactiveList(["a", "b", "c"]);
    /** @type {string[]} */
    const seen = [];
    for (const item of list) {
      seen.push(item);
      if (item === "a") list.removeAt(0);
    }
    assert.deepStrictEqual(seen, ["a", "b", "c"]);
    assert.deepStrictEqual([...list], ["b", "c"]);
  });
});

describe("ReactiveList tracking", () => {
  it("reruns count and value readers when the picture changes, not on an equal write", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const list = new ReactiveList(["a"]);
      /** @type {number[]} */
      const counts = [];
      /** @type {string[][]} */
      const pictures = [];
      reactor.add(() => {
        counts.push(list.count);
      });
      reactor.add(() => {
        pictures.push([...list.value]);
      });
      box.drain();
      list.set(0, "a");
      box.drain();
      list.set(0, "b");
      list.add("c");
      assert.deepStrictEqual(counts, [1]);
      assert.deepStrictEqual(pictures, [["a"]]);
      box.drain();
      assert.deepStrictEqual(counts, [1, 2]);
      assert.deepStrictEqual(pictures, [["a"], ["b", "c"]]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("follows indexes across an insert and leaves earlier positions alone", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const list = new ReactiveList(["a", "b", "c"]);
      /** @type {unknown[][]} */
      const seen = [[], [], [], []];
      /** @type {string[][]} */
      const wholes = [];
      for (const index of [0, 1, 2, 3]) {
        reactor.add(() => {
          seen[index].push(readIndex(list, index));
        });
      }
      reactor.add(() => {
        wholes.push([...list]);
      });
      box.drain();
      list.insert(1, "x");
      assert.deepStrictEqual(wholes, [["a", "b", "c"]]);
      box.drain();
      assert.deepStrictEqual([...list], ["a", "x", "b", "c"]);
      assert.deepStrictEqual(seen[0], ["a"]);
      assert.deepStrictEqual(seen[1], ["b", "x"]);
      assert.deepStrictEqual(seen[2], ["c", "b"]);
      assert.deepStrictEqual(seen[3], ["missing", "c"]);
      assert.deepStrictEqual(wholes, [["a", "b", "c"], ["a", "x", "b", "c"]]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("follows indexes across a removal, including a position that becomes absent", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const list = new ReactiveList(["a", "b", "c"]);
      /** @type {unknown[][]} */
      const seen = [[], [], []];
      for (const index of [0, 1, 2]) {
        reactor.add(() => {
          seen[index].push(readIndex(list, index));
        });
      }
      box.drain();
      list.removeAt(1);
      box.drain();
      assert.deepStrictEqual([...list], ["a", "c"]);
      assert.deepStrictEqual(seen[0], ["a"]);
      assert.deepStrictEqual(seen[1], ["b", "c"]);
      assert.deepStrictEqual(seen[2], ["c", "missing"]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("skips a shifted position whose value is still equal", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const list = new ReactiveList(["a", "b", "b"]);
      /** @type {unknown[][]} */
      const seen = [[], [], []];
      let whole = 0;
      for (const index of [0, 1, 2]) {
        reactor.add(() => {
          seen[index].push(readIndex(list, index));
        });
      }
      reactor.add(() => {
        whole++;
        list.count;
      });
      box.drain();
      list.removeAt(1);
      box.drain();
      assert.deepStrictEqual([...list], ["a", "b"]);
      assert.deepStrictEqual(seen[0], ["a"]);
      assert.deepStrictEqual(seen[1], ["b"]);
      assert.deepStrictEqual(seen[2], ["b", "missing"]);
      assert.equal(whole, 2);

      list.insert(0, "a");
      box.drain();
      assert.deepStrictEqual([...list], ["a", "a", "b"]);
      assert.deepStrictEqual(seen[0], ["a"]);
      assert.deepStrictEqual(seen[1], ["b", "a"]);
      assert.deepStrictEqual(seen[2], ["b", "missing", "b"]);
      assert.equal(whole, 3);
      assert.equal(box.errors.length, 0);
    });
  });

  it("notifies only the replaced position, and presence only when a count crosses", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const list = new ReactiveList(["a", "b", "b"]);
      /** @type {unknown[][]} */
      const seen = [[], [], []];
      /** @type {boolean[]} */
      const hasA = [];
      /** @type {boolean[]} */
      const hasB = [];
      /** @type {boolean[]} */
      const hasZ = [];
      let whole = 0;
      for (const index of [0, 1, 2]) {
        reactor.add(() => {
          seen[index].push(readIndex(list, index));
        });
      }
      reactor.add(() => {
        hasA.push(list.contains("a"));
      });
      reactor.add(() => {
        hasB.push(list.contains("b"));
      });
      reactor.add(() => {
        hasZ.push(list.contains("z"));
      });
      reactor.add(() => {
        whole++;
        list.count;
      });
      box.drain();
      assert.equal(list.set(1, "b"), false);
      box.drain();
      assert.equal(whole, 1);
      assert.deepStrictEqual(seen[1], ["b"]);

      assert.equal(list.set(1, "z"), true);
      box.drain();
      assert.deepStrictEqual([...list], ["a", "z", "b"]);
      assert.deepStrictEqual(seen[0], ["a"]);
      assert.deepStrictEqual(seen[1], ["b", "z"]);
      assert.deepStrictEqual(seen[2], ["b"]);
      assert.deepStrictEqual(hasA, [true]);
      assert.deepStrictEqual(hasB, [true]);
      assert.deepStrictEqual(hasZ, [false, true]);
      assert.equal(whole, 2);

      assert.equal(list.set(2, "z"), true);
      box.drain();
      assert.deepStrictEqual(seen[0], ["a"]);
      assert.deepStrictEqual(seen[1], ["b", "z"]);
      assert.deepStrictEqual(seen[2], ["b", "z"]);
      assert.deepStrictEqual(hasB, [true, false]);
      assert.deepStrictEqual(hasZ, [false, true]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("runs a past-end read when a later write makes that position present", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const list = new ReactiveList(["a"]);
      /** @type {unknown[]} */
      const seen = [];
      let other = 0;
      reactor.add(() => {
        seen.push(readIndex(list, 2));
      });
      reactor.add(() => {
        other++;
        seen.push(readIndex(list, 5));
      });
      box.drain();
      assert.deepStrictEqual(seen, ["missing", "missing"]);
      list.insert(0, "z");
      box.drain();
      assert.equal(other, 1);
      assert.deepStrictEqual(seen, ["missing", "missing"]);
      list.add("b");
      box.drain();
      assert.deepStrictEqual(seen, ["missing", "missing", "b"]);
      assert.equal(other, 1);
      list.add("c");
      list.add("d");
      list.add("e");
      box.drain();
      assert.equal(other, 2);
      assert.equal(box.errors.length, 0);
    });
  });

  it("subscribes a past-end read that the reaction does not catch", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const list = new ReactiveList();
      let runs = 0;
      /** @type {string[]} */
      const seen = [];
      reactor.add(() => {
        runs++;
        seen.push(list.get(0));
      });
      box.drain();
      assert.equal(runs, 1);
      assert.equal(box.errors.length, 1);
      assert.ok(box.errors[0] instanceof RangeError);
      list.add("a");
      box.drain();
      assert.equal(runs, 2);
      assert.deepStrictEqual(seen, ["a"]);
      assert.equal(box.errors.length, 1);
    });
  });

  it("does not subscribe a negative index", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const list = new ReactiveList(["a"]);
      let runs = 0;
      let whole = 0;
      reactor.add(() => {
        runs++;
        try {
          list.get(-1);
        } catch (error) {
          if (!(error instanceof RangeError)) throw error;
        }
      });
      reactor.add(() => {
        whole++;
        list.count;
      });
      box.drain();
      assert.equal(list._indexes.has(-1), false);
      assert.equal(list._indexes.size, 0);
      list.add("b");
      list.set(0, "z");
      list.clear();
      box.drain();
      assert.equal(runs, 1);
      assert.equal(whole, 2);
      assert.equal(box.errors.length, 0);
    });
  });

  it("tracks presence across copies, replacement, and clear", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const list = new ReactiveList(["a", "a"]);
      /** @type {boolean[]} */
      const hasA = [];
      /** @type {boolean[]} */
      const hasB = [];
      /** @type {number[]} */
      const counts = [];
      reactor.add(() => {
        hasA.push(list.contains("a"));
      });
      reactor.add(() => {
        hasB.push(list.contains("b"));
      });
      reactor.add(() => {
        counts.push(list.count);
      });
      box.drain();
      list.add("a");
      box.drain();
      assert.deepStrictEqual(hasA, [true]);
      assert.deepStrictEqual(counts, [2, 3]);

      assert.equal(list.remove("a"), true);
      box.drain();
      assert.deepStrictEqual(hasA, [true]);
      list.remove("a");
      box.drain();
      assert.deepStrictEqual(hasA, [true]);
      list.remove("a");
      box.drain();
      assert.deepStrictEqual(hasA, [true, false]);
      assert.deepStrictEqual(hasB, [false]);

      list.add("b");
      box.drain();
      assert.deepStrictEqual(hasB, [false, true]);
      list.add("a");
      list.add("a");
      box.drain();
      list.clear();
      assert.deepStrictEqual(hasA, [true, false, true]);
      box.drain();
      assert.deepStrictEqual(hasA, [true, false, true, false]);
      assert.deepStrictEqual(hasB, [false, true, false]);
      assert.equal(list.count, 0);
      list.clear();
      box.drain();
      assert.deepStrictEqual(hasA, [true, false, true, false]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("clear notifies the whole list, occupied positions, and values that were present", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const list = new ReactiveList(["a", "a", "b"]);
      /** @type {unknown[][]} */
      const seen = [[], [], [], [], []];
      /** @type {boolean[]} */
      const hasA = [];
      /** @type {boolean[]} */
      const hasB = [];
      /** @type {boolean[]} */
      const hasC = [];
      /** @type {number[]} */
      const counts = [];
      for (const index of [0, 1, 2, 4]) {
        reactor.add(() => {
          seen[index].push(readIndex(list, index));
        });
      }
      reactor.add(() => {
        hasA.push(list.contains("a"));
      });
      reactor.add(() => {
        hasB.push(list.contains("b"));
      });
      reactor.add(() => {
        hasC.push(list.contains("c"));
      });
      reactor.add(() => {
        counts.push(list.count);
      });
      box.drain();
      list.clear();
      assert.deepStrictEqual(counts, [3]);
      box.drain();
      assert.deepStrictEqual(seen[0], ["a", "missing"]);
      assert.deepStrictEqual(seen[1], ["a", "missing"]);
      assert.deepStrictEqual(seen[2], ["b", "missing"]);
      assert.deepStrictEqual(seen[4], ["missing"]);
      assert.deepStrictEqual(hasA, [true, false]);
      assert.deepStrictEqual(hasB, [true, false]);
      assert.deepStrictEqual(hasC, [false]);
      assert.deepStrictEqual(counts, [3, 0]);
      list.clear();
      box.drain();
      assert.deepStrictEqual(counts, [3, 0]);
      assert.deepStrictEqual(seen[0], ["a", "missing"]);
      list.add("z");
      box.drain();
      assert.deepStrictEqual(seen[0], ["a", "missing", "z"]);
      assert.deepStrictEqual(seen[1], ["a", "missing"]);
      assert.deepStrictEqual(hasC, [false]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("does nothing when clear is called on an empty list", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const list = new ReactiveList();
      let runs = 0;
      reactor.add(() => {
        runs++;
        list.value;
        list.contains("a");
        readIndex(list, 0);
      });
      box.drain();
      list.clear();
      box.drain();
      assert.equal(runs, 1);
      assert.equal(box.errors.length, 0);
    });
  });

  it("reads the whole list from indexOf, including when that index does not move", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const list = new ReactiveList(["a", "b"]);
      /** @type {number[]} */
      const found = [];
      /** @type {boolean[]} */
      const present = [];
      reactor.add(() => {
        found.push(list.indexOf("a"));
      });
      reactor.add(() => {
        present.push(list.contains("a"));
      });
      box.drain();
      list.set(1, "c");
      box.drain();
      assert.deepStrictEqual(found, [0, 0]);
      assert.deepStrictEqual(present, [true]);
      list.remove("a");
      box.drain();
      assert.deepStrictEqual(found, [0, 0, -1]);
      assert.deepStrictEqual(present, [true, false]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("enumeration subscribes to the whole list, even when the walk is empty or stops early", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const list = new ReactiveList();
      /** @type {string[][]} */
      const seen = [];
      reactor.add(() => {
        /** @type {string[]} */
        const copy = [];
        for (const item of list) copy.push(item);
        seen.push(copy);
      });
      box.drain();
      list.add("a");
      box.drain();
      assert.deepStrictEqual(seen, [[], ["a"]]);

      const filled = new ReactiveList(["a", "a"]);
      let runs = 0;
      reactor.add(() => {
        runs++;
        for (const item of filled) {
          if (item === "a") break;
        }
      });
      box.drain();
      filled.insert(0, "a");
      box.drain();
      assert.equal(runs, 2);
      assert.equal(box.errors.length, 0);
    });
  });

  it("does not subscribe when code reads a picture", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const list = new ReactiveList(["a", "b"]);
      const picture = list.value;
      let runs = 0;
      /** @type {unknown[]} */
      const seen = [];
      reactor.add(() => {
        runs++;
        /** @type {string[]} */
        const copy = [];
        for (const item of picture) copy.push(item);
        seen.push(
          picture.count,
          picture.at(0),
          picture.get(1),
          picture.contains("b"),
          picture.indexOf("missing"),
          copy.join(","),
          picture.diff(undefined).length,
        );
      });
      box.drain();
      list.add("c");
      list.set(0, "z");
      list.clear();
      box.drain();
      assert.equal(runs, 1);
      assert.deepStrictEqual(seen, [2, "a", "b", true, -1, "a,b", 2]);
      assert.deepStrictEqual([...picture], ["a", "b"]);
      assert.throws(() => picture.at(-1), RangeError);
      assert.throws(() => picture.get(2), RangeError);
      assert.equal(box.errors.length, 0);
    });
  });

  it("coalesces several writes into one scheduled run and does not run them inline", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const list = new ReactiveList();
      /** @type {string[][]} */
      const seen = [];
      reactor.add(() => {
        seen.push([...list]);
      });
      box.drain();
      list.add("a");
      list.insert(0, "b");
      list.set(1, "c");
      list.remove("b");
      assert.deepStrictEqual(seen, [[]]);
      assert.deepStrictEqual([...list], ["c"]);
      box.drain();
      assert.deepStrictEqual(seen, [[], ["c"]]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("a reaction that writes without reading is not scheduled again", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const list = new ReactiveList();
      let runs = 0;
      reactor.add(() => {
        runs++;
        if (runs === 1) {
          list.add(1);
          list.insert(0, 0);
          list.set(0, 2);
          list.remove(1);
          list.removeAt(0);
          list.clear();
        }
      });
      box.drain();
      assert.equal(runs, 1);
      assert.deepStrictEqual([...list], []);
      assert.equal(box.errors.length, 0);
    });
  });

  it("sees the final picture when a run writes several times", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const list = new ReactiveList();
      /** @type {string[][]} */
      const seen = [];
      reactor.add(() => {
        const copy = [...list];
        seen.push(copy);
        if (seen.length === 1) {
          list.add("a");
          list.add("b");
          list.set(0, "c");
        }
      });
      box.drain();
      assert.deepStrictEqual(seen, [[], ["c", "b"]]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("does not subscribe a read made while recording is paused", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const list = new ReactiveList();
      let runs = 0;
      reactor.add(() => {
        runs++;
        Reaction.pause(() => {
          list.count;
          list.value;
          list.indexOf("a");
          list.contains("a");
          readIndex(list, 0);
          for (const _item of list) {
            /* snapshot, still paused */
          }
        });
      });
      box.drain();
      list.add("a");
      list.set(0, "b");
      list.clear();
      box.drain();
      assert.equal(runs, 1);
      assert.equal(box.errors.length, 0);
    });
  });

  it("does not run a disposed reaction, including one already queued", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const list = new ReactiveList();
      let runs = 0;
      const reaction = reactor.add(() => {
        runs++;
        list.count;
      });
      box.drain();
      list.add("a");
      reaction?.dispose();
      box.drain();
      assert.equal(runs, 1);
      list.add("b");
      box.drain();
      assert.equal(runs, 1);
      assert.deepStrictEqual([...list], ["a", "b"]);
      assert.equal(reaction?.disposed, true);
      assert.equal(box.errors.length, 0);
    });
  });

  it("does not run reactions after the reactor is disposed", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const list = new ReactiveList(["a"]);
      let runs = 0;
      reactor.add(() => {
        runs++;
        list.get(0);
        list.contains("a");
        list.count;
      });
      box.drain();
      reactor.dispose();
      list.set(0, "b");
      list.add("c");
      list.clear();
      box.drain();
      assert.equal(runs, 1);
      assert.equal(box.errors.length, 0);
    });
  });
});

describe("ReactiveList pictures", () => {
  it("keeps an old picture intact after later writes", () => {
    const list = new ReactiveList(["a", "b"]);
    const before = list.value;
    assert.equal(Object.isFrozen(before), true);
    assert.throws(() => {
      before.count = 9;
    }, TypeError);
    list.insert(1, "x");
    list.clear();
    assert.deepStrictEqual([...before], ["a", "b"]);
    assert.equal(before.count, 2);
    assert.equal(before.at(1), "b");
    assert.deepStrictEqual([...list], []);
    assert.notEqual(list.value, before);
    assert.equal(Object.isFrozen(list.value), true);

    const kept = { n: 1 };
    const objects = new ReactiveList([kept]);
    const shot = objects.value;
    objects.set(0, { n: 2 });
    assert.equal(shot.at(0), kept);
    assert.equal(shot.diff(null)[0].value, kept);
  });

  it("reuses the picture when a write is equal", () => {
    const list = new ReactiveList(["a", "b"]);
    const before = list.value;
    assert.equal(list.set(1, "b"), false);
    assert.equal(list.remove("missing"), false);
    list.clear();
    const empty = list.value;
    list.clear();
    assert.equal(list.value, empty);
    assert.notEqual(empty, before);
    assert.deepStrictEqual(before.diff(before), []);
    assert.deepStrictEqual(empty.diff(null), []);
    assert.deepStrictEqual(empty.diff(undefined), []);
    assert.deepStrictEqual(empty.diff(), []);
  });

  it("diffs updated, added, and removed entries in index order", () => {
    const list = new ReactiveList(["a", "b", "c"]);
    const before = list.value;
    list.set(0, "z");
    list.removeAt(2);
    assert.deepStrictEqual([...list], ["z", "b"]);
    assert.deepStrictEqual(list.value.diff(before), [
      { kind: "updated", index: 0, value: "z", previous: "a" },
      { kind: "removed", index: 2, value: "c" },
    ]);
    assert.equal(Object.hasOwn(list.value.diff(before)[1], "previous"), false);
    assert.deepStrictEqual([...before], ["a", "b", "c"]);

    const grown = new ReactiveList(["a"]);
    const head = grown.value;
    grown.add("b");
    const added = grown.value.diff(head);
    assert.deepStrictEqual(added, [{ kind: "added", index: 1, value: "b" }]);
    assert.equal(Object.hasOwn(added[0], "previous"), false);
    assert.deepStrictEqual(head.diff(grown.value), [
      { kind: "removed", index: 1, value: "b" },
    ]);

    const same = new ReactiveList(["a", "b"]);
    const original = same.value;
    same.removeAt(1);
    same.add("b");
    assert.deepStrictEqual(same.value.diff(original), []);
    assert.notEqual(same.value, original);
  });

  it("shows a middle insert as updates at the shifted indexes and an add at the tail", () => {
    const list = new ReactiveList(["a", "c"]);
    const before = list.value;
    list.insert(1, "b");
    assert.deepStrictEqual(list.value.diff(before), [
      { kind: ChangeKind.updated, index: 1, value: "b", previous: "c" },
      { kind: ChangeKind.added, index: 2, value: "c" },
    ]);
    assert.deepStrictEqual([...before], ["a", "c"]);
    assert.equal(ChangeKind.added, "added");
    assert.equal(ChangeKind.removed, "removed");
    assert.equal(ChangeKind.updated, "updated");
  });

  it("treats a null previous as empty and rejects a foreign value", () => {
    const list = new ReactiveList([undefined]);
    const before = list.value;
    assert.deepStrictEqual(before.diff(null), [
      { kind: "added", index: 0, value: undefined },
    ]);
    list.set(0, null);
    const change = list.value.diff(before)[0];
    assert.equal(change.kind, "updated");
    assert.equal(change.value, null);
    assert.equal(Object.hasOwn(change, "previous"), true);
    assert.equal(change.previous, undefined);
    assert.throws(() => list.value.diff(/** @type {any} */ (list)), TypeError);
    assert.throws(() => list.value.diff(/** @type {any} */ ([])), TypeError);
    assert.throws(() => before.at(1), RangeError);
  });
});

describe("ReactiveList edges", () => {
  it("distinguishes null and undefined, including presence", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const list = new ReactiveList([null, undefined, null]);
      assert.equal(list.indexOf(null), 0);
      assert.equal(list.indexOf(undefined), 1);
      assert.equal(list.contains(null), true);
      /** @type {boolean[]} */
      const nulls = [];
      /** @type {boolean[]} */
      const holes = [];
      reactor.add(() => {
        nulls.push(list.contains(null));
      });
      reactor.add(() => {
        holes.push(list.contains(undefined));
      });
      box.drain();
      assert.equal(list.remove(null), true);
      box.drain();
      assert.deepStrictEqual([...list], [undefined, null]);
      assert.deepStrictEqual(nulls, [true]);
      assert.equal(list.remove(undefined), true);
      box.drain();
      assert.deepStrictEqual(holes, [true, false]);
      assert.deepStrictEqual(nulls, [true]);
      assert.equal(list.remove(null), true);
      box.drain();
      assert.deepStrictEqual(nulls, [true, false]);
      assert.deepStrictEqual([...list], []);
      assert.equal(box.errors.length, 0);
    });
  });

  it("removes only the first of several equal elements", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const equals = (a, b) => a.id === b.id;
      const first = { id: 1, tag: "first" };
      const second = { id: 1, tag: "second" };
      const other = { id: 2, tag: "other" };
      const list = new ReactiveList([other, first, second], { equals });
      /** @type {boolean[]} */
      const present = [];
      reactor.add(() => {
        present.push(list.contains({ id: 1 }));
      });
      box.drain();
      assert.equal(list.indexOf({ id: 1, tag: "query" }), 1);
      assert.equal(list.remove({ id: 1, tag: "query" }), true);
      box.drain();
      assert.equal(list.get(0), other);
      assert.equal(list.get(1), second);
      assert.deepStrictEqual(present, [true]);
      assert.equal(list.remove({ id: 1 }), true);
      box.drain();
      assert.deepStrictEqual(present, [true, false]);
      assert.deepStrictEqual([...list], [other]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("rejects negative and non-integer indexes without publishing", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const list = new ReactiveList(["a", "b"]);
      const picture = list.value;
      let runs = 0;
      reactor.add(() => {
        runs++;
        list.count;
      });
      box.drain();
      const bad = [-1, -2, 1.5, Number.NaN, Number.POSITIVE_INFINITY, Number.NEGATIVE_INFINITY];
      for (const index of bad) {
        assert.throws(() => list.get(index), RangeError);
        assert.throws(() => list.at(index), RangeError);
        assert.throws(() => list.set(index, "z"), RangeError);
        assert.throws(() => list.insert(index, "z"), RangeError);
        assert.throws(() => list.removeAt(index), RangeError);
      }
      assert.throws(() => list.get(/** @type {any} */ ("0")), RangeError);
      assert.throws(() => list.insert(3, "z"), RangeError);
      assert.throws(() => list.set(2, "z"), RangeError);
      assert.throws(() => list.removeAt(2), RangeError);
      box.drain();
      assert.equal(runs, 1);
      assert.equal(list.value, picture);
      assert.equal(list.get(-0), "a");
      assert.equal(list.set(-0, "z"), true);
      assert.equal(list.get(0), "z");
      box.drain();
      assert.equal(runs, 2);
      assert.equal(box.errors.length, 0);
    });
  });

  it("refuses whole-list assignment", () => {
    const list = new ReactiveList(["a"]);
    const picture = list.value;
    assert.throws(() => {
      list.value = /** @type {any} */ ([]);
    }, TypeError);
    assert.throws(() => list.setValue(0, "b"), TypeError);
    assert.throws(() => list.exchange("b"), TypeError);
    assert.equal(list.value, picture);
    assert.deepStrictEqual([...list], ["a"]);
  });

  it("lets a throwing equals reach the writer and store nothing", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      let checks = 0;
      const list = new ReactiveList(["a"], {
        equals() {
          checks++;
          throw new Error("bad equals");
        },
      });
      let runs = 0;
      reactor.add(() => {
        runs++;
        list.count;
      });
      box.drain();
      assert.throws(() => list.set(0, "b"), (error) => error instanceof Error && error.message === "bad equals");
      assert.equal(checks, 1);
      assert.deepStrictEqual([...list], ["a"]);
      box.drain();
      assert.equal(runs, 1);
      assert.equal(box.errors.length, 0);
    });
  });
});
