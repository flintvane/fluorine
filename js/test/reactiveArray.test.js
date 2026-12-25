import { describe, it } from "node:test";
import assert from "node:assert/strict";
import {
  ArrayVersion,
  ChangeKind,
  Reaction,
  ReactiveArray,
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

describe("ReactiveArray construction", () => {
  it("starts from a length or an iterable and does not need a scheduler", () => {
    const zeros = new ReactiveArray(3);
    assert.equal(zeros.count, 3);
    assert.equal(zeros.length, 3);
    assert.deepStrictEqual([...zeros], [undefined, undefined, undefined]);
    assert.equal(zeros.get(0), undefined);
    assert.equal(zeros.at(2), undefined);
    assert.ok(zeros instanceof Register);
    assert.equal(ReactiveArray.Version, ArrayVersion);
    assert.ok(zeros.value instanceof ArrayVersion);
    assert.equal(Object.isFrozen(zeros.value), true);
    assert.equal(zeros.value.count, 3);
    assert.equal(zeros.value, zeros.value);

    const seeded = new ReactiveArray(["a", "b", "c"]);
    assert.equal(seeded.length, 3);
    assert.equal(seeded.get(0), "a");
    assert.equal(seeded.value.at(1), "b");
    assert.equal(seeded.value.get(2), "c");
    assert.equal(Object.isFrozen(seeded.value), true);

    const empty = new ReactiveArray(0);
    const blank = new ReactiveArray([]);
    const negativeZero = new ReactiveArray(-0);
    assert.equal(empty.count, 0);
    assert.equal(blank.length, 0);
    assert.equal(negativeZero.length, 0);
    assert.deepStrictEqual([...empty], []);
    assert.notEqual(empty.value, blank.value);
    assert.deepStrictEqual(empty.value.diff(blank.value), []);
  });

  it("copies an iterable and keeps later edits of the source off the array", () => {
    const source = ["a", "b"];
    const array = new ReactiveArray(source);
    source.push("c");
    source[0] = "z";
    assert.deepStrictEqual([...array], ["a", "b"]);

    function* generate() {
      yield 1;
      yield 2;
    }
    assert.deepStrictEqual([...new ReactiveArray(generate())], [1, 2]);
    assert.deepStrictEqual([...new ReactiveArray(new Set(["a", "b"]))], ["a", "b"]);
    assert.deepStrictEqual([...new ReactiveArray("ab")], ["a", "b"]);
  });

  it("rejects a missing source, null, a non-iterable, a bad length, and bad options", () => {
    assert.throws(() => new ReactiveArray(), TypeError);
    assert.throws(() => new ReactiveArray(undefined), TypeError);
    assert.throws(() => new ReactiveArray(null), TypeError);
    assert.throws(() => new ReactiveArray({ length: 3 }), TypeError);
    assert.throws(() => new ReactiveArray(1.5), RangeError);
    assert.throws(() => new ReactiveArray(Number.NaN), RangeError);
    assert.throws(() => new ReactiveArray(Number.POSITIVE_INFINITY), RangeError);
    assert.throws(() => new ReactiveArray(-1), RangeError);
    assert.throws(() => new ReactiveArray([], "options"), TypeError);
    assert.throws(() => new ReactiveArray(1, []), TypeError);
    assert.throws(
      () => new ReactiveArray([1], { equals: /** @type {any} */ ("nope") }),
      ReactiveException,
    );
    assert.deepStrictEqual([...new ReactiveArray([], null)], []);
    assert.equal(new ReactiveArray(0, null).length, 0);
  });

  it("keeps a name and compares slots with a custom equals", () => {
    const equals = (candidate, stored) => candidate.id === stored.id;
    const first = { id: 1, n: 1 };
    const same = { id: 1, n: 2 };
    const other = { id: 2, n: 3 };
    const array = new ReactiveArray([first], { name: "slots", equals });
    assert.equal(array.name, "slots");
    assert.equal(array.set(0, same), false);
    assert.equal(array.get(0), first);
    const before = array.value;
    assert.equal(array.set(0, other), true);
    assert.equal(array.get(0), other);
    assert.deepStrictEqual(array.value.diff(before), [
      { kind: ChangeKind.updated, index: 0, value: other, previous: first },
    ]);
  });

  it("does not subscribe or notify while it is constructed", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      let runs = 0;
      /** @type {ReactiveArray | null} */
      let created = null;
      reactor.add(() => {
        runs++;
        created = new ReactiveArray(["a", "b"]);
      });
      assert.equal(runs, 0);
      box.drain();
      assert.equal(runs, 1);
      assert.deepStrictEqual(created == null ? [] : [...created], ["a", "b"]);
      created?.set(0, "z");
      box.drain();
      assert.equal(runs, 1);
      assert.equal(box.errors.length, 0);
    });
  });
});

describe("ReactiveArray edits", () => {
  it("replaces one slot and leaves the others where they are", () => {
    const array = new ReactiveArray(["a", "b", "c"]);
    assert.equal(array.set(1, "x"), true);
    assert.deepStrictEqual([...array], ["a", "x", "c"]);
    assert.equal(array.length, 3);
    const swapped = array.exchange(2, "z");
    assert.deepStrictEqual(swapped, { changed: true, oldValue: "c" });
    assert.equal(array.setValue(0, "q"), true);
    assert.deepStrictEqual([...array], ["q", "x", "z"]);
  });

  it("keeps an equal write and the stored instance", () => {
    const kept = { id: 1 };
    const array = new ReactiveArray([kept, "b"]);
    const picture = array.value;
    assert.equal(array.set(0, kept), false);
    assert.deepStrictEqual(array.exchange(1, "b"), { changed: false, oldValue: "b" });
    assert.equal(array.get(0), kept);
    assert.equal(array.value, picture);
    assert.equal(array.set(0, { id: 1 }), true);
    assert.notEqual(array.get(0), kept);
  });

  it("treats NaN as equal and -0 as distinct from 0", () => {
    const array = new ReactiveArray([Number.NaN, 0]);
    assert.equal(array.set(0, Number.NaN), false);
    assert.equal(array.set(1, -0), true);
    assert.equal(Object.is(array.get(1), -0), true);
    assert.equal(array.set(1, -0), false);
    assert.equal(array.set(-0, "zero"), true);
    assert.equal(array.get(0), "zero");

    const strict = new ReactiveArray([Number.NaN, 0], { equals: (a, b) => a === b });
    assert.equal(strict.set(0, Number.NaN), true);
    assert.equal(strict.set(1, -0), false);
    assert.equal(Object.is(strict.get(1), 0), true);
  });

  it("rejects an index outside the array and publishes nothing", () => {
    const array = new ReactiveArray(["a", "b"]);
    const picture = array.value;
    const bad = [-1, -2, 1.5, Number.NaN, Number.POSITIVE_INFINITY, 2, 3];
    for (const index of bad) {
      assert.throws(() => array.get(index), RangeError);
      assert.throws(() => array.at(index), RangeError);
      assert.throws(() => array.set(index, "z"), RangeError);
      assert.throws(() => array.setValue(index, "z"), RangeError);
      assert.throws(() => array.exchange(index, "z"), RangeError);
    }
    assert.throws(() => array.get(/** @type {any} */ ("0")), RangeError);
    assert.throws(() => array.setValue(0), TypeError);
    assert.throws(() => array.exchange(0), TypeError);
    assert.equal(array.value, picture);
    assert.deepStrictEqual([...array], ["a", "b"]);
    assert.equal(array._indexes.size, 0);
  });

  it("walks a snapshot, so a write during iteration does not change the walk", () => {
    const array = new ReactiveArray(["a", "b", "c"]);
    /** @type {string[]} */
    const seen = [];
    for (const item of array) {
      seen.push(item);
      if (item === "a") array.set(0, "z");
    }
    assert.deepStrictEqual(seen, ["a", "b", "c"]);
    assert.deepStrictEqual([...array], ["z", "b", "c"]);
  });

  it("refuses whole-array assignment", () => {
    const array = new ReactiveArray(["a"]);
    const picture = array.value;
    assert.throws(() => {
      array.value = /** @type {any} */ (["b"]);
    }, TypeError);
    assert.equal(array.value, picture);
    assert.deepStrictEqual([...array], ["a"]);
  });

  it("lets a throwing equals reach the writer and store nothing", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      let checks = 0;
      const array = new ReactiveArray(["a"], {
        equals() {
          checks++;
          throw new Error("bad equals");
        },
      });
      let runs = 0;
      reactor.add(() => {
        runs++;
        array.count;
      });
      box.drain();
      assert.throws(
        () => array.set(0, "b"),
        (error) => error instanceof Error && error.message === "bad equals",
      );
      assert.equal(checks, 1);
      assert.deepStrictEqual([...array], ["a"]);
      box.drain();
      assert.equal(runs, 1);
      assert.equal(box.errors.length, 0);
    });
  });
});

describe("ReactiveArray tracking", () => {
  it("reruns whole-array readers when a slot changes, not on an equal write", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const array = new ReactiveArray(["a", "b"]);
      /** @type {number[]} */
      const counts = [];
      /** @type {number[]} */
      const lengths = [];
      /** @type {string[][]} */
      const pictures = [];
      reactor.add(() => {
        counts.push(array.count);
      });
      reactor.add(() => {
        lengths.push(array.length);
      });
      reactor.add(() => {
        pictures.push([...array.value]);
      });
      box.drain();
      array.set(0, "a");
      box.drain();
      assert.deepStrictEqual(counts, [2]);
      assert.deepStrictEqual(lengths, [2]);
      assert.deepStrictEqual(pictures, [["a", "b"]]);

      array.set(1, "z");
      assert.deepStrictEqual(pictures, [["a", "b"]]);
      box.drain();
      assert.deepStrictEqual(counts, [2, 2]);
      assert.deepStrictEqual(lengths, [2, 2]);
      assert.deepStrictEqual(pictures, [["a", "b"], ["a", "z"]]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("notifies only the slot that changed", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const array = new ReactiveArray(["a", "b", "c"]);
      /** @type {unknown[][]} */
      const seen = [[], [], []];
      for (const index of [0, 1, 2]) {
        reactor.add(() => {
          seen[index].push(array.get(index));
        });
      }
      box.drain();
      assert.equal(array.set(1, "b"), false);
      box.drain();
      assert.deepStrictEqual(seen[1], ["b"]);

      array.set(1, "z");
      box.drain();
      assert.deepStrictEqual(seen[0], ["a"]);
      assert.deepStrictEqual(seen[1], ["b", "z"]);
      assert.deepStrictEqual(seen[2], ["c"]);
      array.set(0, "q");
      array.set(2, "r");
      box.drain();
      assert.deepStrictEqual(seen[0], ["a", "q"]);
      assert.deepStrictEqual(seen[1], ["b", "z"]);
      assert.deepStrictEqual(seen[2], ["c", "r"]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("treats -0 as slot 0 and does not subscribe an index that can never exist", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const array = new ReactiveArray(["a", "b"]);
      /** @type {unknown[]} */
      const zero = [];
      let outside = 0;
      let negative = 0;
      reactor.add(() => {
        zero.push(array.get(-0));
      });
      reactor.add(() => {
        outside++;
        try {
          array.get(5);
        } catch (error) {
          if (!(error instanceof RangeError)) throw error;
        }
      });
      reactor.add(() => {
        negative++;
        try {
          array.get(-1);
        } catch (error) {
          if (!(error instanceof RangeError)) throw error;
        }
      });
      box.drain();
      assert.equal(array._indexes.has(0), true);
      assert.equal(array._indexes.has(5), false);
      assert.equal(array._indexes.has(-1), false);
      array.set(0, "z");
      array.set(1, "y");
      box.drain();
      assert.deepStrictEqual(zero, ["a", "z"]);
      assert.equal(outside, 1);
      assert.equal(negative, 1);
      assert.equal(box.errors.length, 0);
    });
  });

  it("reports an uncaught out-of-range read and does not subscribe it", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const array = new ReactiveArray(["a"]);
      let runs = 0;
      reactor.add(() => {
        runs++;
        array.get(3);
      });
      box.drain();
      assert.equal(runs, 1);
      assert.equal(box.errors.length, 1);
      assert.ok(box.errors[0] instanceof RangeError);
      array.set(0, "z");
      box.drain();
      assert.equal(runs, 1);
      assert.equal(box.errors.length, 1);
    });
  });

  it("enumeration subscribes to the whole array, even when the walk stops early", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const array = new ReactiveArray(["a", "b"]);
      /** @type {string[][]} */
      const seen = [];
      let early = 0;
      reactor.add(() => {
        /** @type {string[]} */
        const copy = [];
        for (const item of array) copy.push(item);
        seen.push(copy);
      });
      reactor.add(() => {
        early++;
        for (const item of array) {
          if (item === "a") break;
        }
      });
      box.drain();
      array.set(1, "z");
      box.drain();
      assert.deepStrictEqual(seen, [["a", "b"], ["a", "z"]]);
      assert.equal(early, 2);
      assert.equal(box.errors.length, 0);
    });
  });

  it("does not subscribe when code reads a picture", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const array = new ReactiveArray(["a", "b"]);
      const picture = array.value;
      let runs = 0;
      /** @type {unknown[]} */
      const seen = [];
      reactor.add(() => {
        runs++;
        seen.push(picture.count, picture.at(0), picture.get(1), [...picture].join(","), picture.diff(undefined).length);
      });
      box.drain();
      array.set(0, "z");
      box.drain();
      assert.equal(runs, 1);
      assert.deepStrictEqual(seen, [2, "a", "b", "a,b", 2]);
      assert.deepStrictEqual([...picture], ["a", "b"]);
      assert.throws(() => picture.at(-1), RangeError);
      assert.throws(() => picture.get(2), RangeError);
      assert.throws(() => picture.at(0.5), RangeError);
      assert.equal(box.errors.length, 0);
    });
  });

  it("coalesces several writes into one scheduled run and does not run them inline", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const array = new ReactiveArray(["a", "b", "c"]);
      /** @type {string[][]} */
      const seen = [];
      reactor.add(() => {
        seen.push([...array]);
      });
      box.drain();
      array.set(0, "x");
      array.set(1, "y");
      array.set(2, "z");
      assert.deepStrictEqual(seen, [["a", "b", "c"]]);
      box.drain();
      assert.deepStrictEqual(seen, [["a", "b", "c"], ["x", "y", "z"]]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("a reaction that writes without reading is not scheduled again", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const array = new ReactiveArray([0, 0]);
      let runs = 0;
      reactor.add(() => {
        runs++;
        if (runs === 1) {
          array.set(0, 1);
          array.setValue(1, 2);
          array.exchange(0, 3);
        }
      });
      box.drain();
      assert.equal(runs, 1);
      assert.deepStrictEqual([...array], [3, 2]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("sees the final picture when a run writes several times", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const array = new ReactiveArray(["a", "b"]);
      /** @type {string[][]} */
      const seen = [];
      reactor.add(() => {
        seen.push([...array]);
        if (seen.length === 1) {
          array.set(0, "c");
          array.set(1, "d");
          array.set(0, "e");
        }
      });
      box.drain();
      assert.deepStrictEqual(seen, [["a", "b"], ["e", "d"]]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("does not subscribe a read made while recording is paused", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const array = new ReactiveArray(["a", "b"]);
      let runs = 0;
      reactor.add(() => {
        runs++;
        Reaction.pause(() => {
          array.count;
          array.length;
          array.value;
          array.get(0);
          array.at(1);
          for (const _item of array) {
            /* snapshot, still paused */
          }
        });
      });
      box.drain();
      array.set(0, "z");
      array.set(1, "y");
      box.drain();
      assert.equal(runs, 1);
      assert.equal(box.errors.length, 0);
    });
  });

  it("does not run a disposed reaction, including one already queued", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const array = new ReactiveArray(["a"]);
      let runs = 0;
      const reaction = reactor.add(() => {
        runs++;
        array.get(0);
      });
      box.drain();
      array.set(0, "b");
      reaction?.dispose();
      box.drain();
      assert.equal(runs, 1);
      array.set(0, "c");
      box.drain();
      assert.equal(runs, 1);
      assert.equal(array.get(0), "c");
      assert.equal(reaction?.disposed, true);
      assert.equal(box.errors.length, 0);
    });
  });

  it("does not run reactions after the reactor is disposed", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const array = new ReactiveArray(["a", "b"]);
      let runs = 0;
      reactor.add(() => {
        runs++;
        array.get(0);
        array.length;
        array.value;
      });
      box.drain();
      reactor.dispose();
      array.set(0, "z");
      array.set(1, "y");
      box.drain();
      assert.equal(runs, 1);
      assert.equal(box.errors.length, 0);
    });
  });
});

describe("ReactiveArray pictures", () => {
  it("keeps an old picture intact after later writes", () => {
    const kept = { n: 1 };
    const array = new ReactiveArray([kept, "b"]);
    const before = array.value;
    assert.equal(Object.isFrozen(before), true);
    assert.throws(() => {
      before.count = 9;
    }, TypeError);
    array.set(0, { n: 2 });
    array.set(1, "z");
    assert.equal(before.at(0), kept);
    assert.equal(before.get(1), "b");
    assert.equal(before.count, 2);
    assert.deepStrictEqual([...array], [{ n: 2 }, "z"]);
    assert.notEqual(array.value, before);
    assert.equal(before.diff(null)[0].value, kept);
  });

  it("reuses the picture when a write is equal", () => {
    const array = new ReactiveArray(["a", "b"]);
    const before = array.value;
    assert.equal(array.set(1, "b"), false);
    assert.equal(array.setValue(0, "a"), false);
    assert.equal(array.value, before);
    assert.deepStrictEqual(before.diff(before), []);
    assert.deepStrictEqual(before.diff(null).length, 2);
    assert.deepStrictEqual(before.diff(undefined).length, 2);
    assert.deepStrictEqual(before.diff().length, 2);
    assert.equal(Object.isFrozen(before.diff(before)), true);
  });

  it("diffs updated slots in index order, and added or removed only across lengths", () => {
    const array = new ReactiveArray(["a", "b", "c"]);
    const before = array.value;
    array.set(0, "z");
    array.set(2, "y");
    const changes = array.value.diff(before);
    assert.deepStrictEqual(changes, [
      { kind: "updated", index: 0, value: "z", previous: "a" },
      { kind: "updated", index: 2, value: "y", previous: "c" },
    ]);
    assert.equal(Object.isFrozen(changes), true);
    assert.equal(Object.isFrozen(changes[0]), true);
    assert.equal(Object.hasOwn(changes[0], "previous"), true);
    assert.deepStrictEqual([...before], ["a", "b", "c"]);

    const longer = new ReactiveArray(["z", "b", "y", "tail"]);
    const grown = longer.value.diff(array.value);
    assert.deepStrictEqual(grown, [
      { kind: "added", index: 3, value: "tail" },
    ]);
    assert.equal(Object.hasOwn(grown[0], "previous"), false);
    const shrunk = array.value.diff(longer.value);
    assert.deepStrictEqual(shrunk, [
      { kind: "removed", index: 3, value: "tail" },
    ]);
    assert.equal(Object.hasOwn(shrunk[0], "previous"), false);

    const separate = new ReactiveArray([1, 2, 3]);
    const twin = new ReactiveArray([1, 2, 3]);
    assert.deepStrictEqual(separate.value.diff(twin.value), []);
    const byId = (candidate, stored) => candidate.id === stored.id;
    const left = new ReactiveArray([{ id: 1 }], { equals: byId });
    const right = new ReactiveArray([{ id: 1, extra: true }], { equals: byId });
    assert.deepStrictEqual(left.value.diff(right.value), []);
  });

  it("treats a null previous as empty and rejects a foreign value", () => {
    const array = new ReactiveArray([undefined]);
    assert.deepStrictEqual(array.value.diff(null), [
      { kind: "added", index: 0, value: undefined },
    ]);
    array.set(0, null);
    const change = array.value.diff(array.value) ;
    assert.deepStrictEqual(change, []);
    const updated = new ReactiveArray([null]).value.diff(new ReactiveArray([undefined]).value);
    assert.equal(updated[0].kind, "updated");
    assert.equal(updated[0].value, null);
    assert.equal(updated[0].previous, undefined);
    assert.throws(() => array.value.diff(/** @type {any} */ (array)), TypeError);
    assert.throws(() => array.value.diff(/** @type {any} */ ([])), TypeError);
    assert.equal(ChangeKind.added, "added");
    assert.equal(ChangeKind.removed, "removed");
    assert.equal(ChangeKind.updated, "updated");
  });
});
