import { describe, it } from "node:test";
import assert from "node:assert/strict";
import {
  ChangeKind,
  Reaction,
  ReactiveException,
  ReactiveSet,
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

/** @param {ReactiveSet} set */
function items(set) {
  return [...set];
}

describe("ReactiveSet construction", () => {
  it("starts empty or from an iterable and does not need a scheduler", () => {
    const empty = new ReactiveSet();
    const blank = new ReactiveSet(undefined);
    const fromArray = new ReactiveSet([]);
    assert.equal(empty.count, 0);
    assert.equal(blank.count, 0);
    assert.equal(fromArray.count, 0);
    assert.deepStrictEqual(items(empty), []);
    assert.equal(empty.sorted, false);
    assert.ok(empty instanceof Register);
    assert.equal(ReactiveSet.Version, SetVersion);
    assert.ok(empty.values instanceof SetVersion);
    assert.equal(Object.isFrozen(empty.values), true);
    assert.equal(empty.values, empty.values);

    const set = new ReactiveSet(["a", "b", "a"]);
    assert.equal(set.count, 2);
    assert.deepStrictEqual(items(set), ["a", "b"]);
    assert.equal(set.values.count, 2);
    assert.equal(set.values.contains("b"), true);
    assert.equal(set.values.contains("z"), false);
  });

  it("keeps the first instance, copies the iterable, and accepts an options object", () => {
    const first = { id: 1, tag: "first" };
    const second = { id: 1, tag: "second" };
    const source = [first, second, { id: 2 }];
    const set = new ReactiveSet(source, {
      name: "tags",
      equals: (candidate, stored) => candidate.id === stored.id,
    });
    source.push({ id: 3 });
    assert.equal(set.name, "tags");
    assert.equal(set.count, 2);
    assert.equal(items(set)[0], first);
    assert.equal(items(set)[1].id, 2);

    const named = new ReactiveSet({ name: "plain" });
    assert.equal(named.name, "plain");
    assert.equal(named.count, 0);
    assert.deepStrictEqual(items(new ReactiveSet(new Set(["a", "b"]))), ["a", "b"]);

    function* generate() {
      yield "a";
      yield "a";
      yield "b";
    }
    assert.deepStrictEqual(items(new ReactiveSet(generate())), ["a", "b"]);
    assert.deepStrictEqual(items(new ReactiveSet("aba")), ["a", "b"]);
  });

  it("rejects null, a non-iterable, and a bad options value", () => {
    assert.throws(() => new ReactiveSet(null), TypeError);
    assert.throws(() => new ReactiveSet(1), TypeError);
    assert.throws(() => new ReactiveSet([], "options"), TypeError);
    assert.throws(() => new ReactiveSet([], []), TypeError);
    assert.throws(
      () => new ReactiveSet([1], { equals: /** @type {any} */ ("nope") }),
      ReactiveException,
    );
    assert.throws(() => new ReactiveSet([], { compare: /** @type {any} */ ("nope") }), TypeError);
    assert.equal(new ReactiveSet([], null).count, 0);
  });

  it("orders a sorted set with compare and does not consult equals", () => {
    const set = new ReactiveSet([{ id: "b", n: 1 }, { id: "a", n: 2 }, { id: "b", n: 9 }], {
      equals: () => false,
      compare: (a, b) => (a.id < b.id ? -1 : a.id > b.id ? 1 : 0),
    });
    assert.equal(set.sorted, true);
    assert.equal(set.count, 2);
    assert.deepStrictEqual(items(set).map((item) => item.id), ["a", "b"]);
    assert.equal(items(set)[1].n, 1);
    assert.equal(set.add({ id: "a", n: 5 }), false);
    assert.equal(items(set)[0].n, 2);
    assert.equal(set.contains({ id: "b", n: 0 }), true);
  });

  it("does not subscribe or notify while it is constructed", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      let runs = 0;
      /** @type {ReactiveSet | null} */
      let created = null;
      reactor.add(() => {
        runs++;
        created = new ReactiveSet(["a", "b"]);
      });
      box.drain();
      assert.equal(runs, 1);
      created?.add("c");
      box.drain();
      assert.equal(runs, 1);
      assert.deepStrictEqual(items(/** @type {ReactiveSet} */ (created)), ["a", "b", "c"]);
      assert.equal(box.errors.length, 0);
    });
  });
});

describe("ReactiveSet edits", () => {
  it("adds, removes, and clears, and keeps insertion order", () => {
    const set = new ReactiveSet();
    assert.equal(set.add("b"), true);
    assert.equal(set.add("a"), true);
    assert.equal(set.add("b"), false);
    assert.equal(set.add("c"), true);
    assert.deepStrictEqual(items(set), ["b", "a", "c"]);
    assert.equal(set.remove("missing"), false);
    assert.equal(set.remove("a"), true);
    assert.deepStrictEqual(items(set), ["b", "c"]);
    assert.equal(set.contains("c"), true);
    set.clear();
    assert.equal(set.count, 0);
    assert.equal(set.contains("b"), false);
    set.clear();
    assert.equal(set.add("z"), true);
    assert.deepStrictEqual(items(set), ["z"]);
  });

  it("keeps the stored instance when the element is added or set again", () => {
    const equals = (candidate, stored) => candidate.id === stored.id;
    const first = { id: 1, n: 1 };
    const again = { id: 1, n: 2 };
    const extra = { id: 2, n: 3 };
    const set = new ReactiveSet([first, extra], { equals });
    const picture = set.values;
    assert.equal(set.add(again), false);
    assert.equal(set.set([again, { id: 2, n: 9 }]), false);
    assert.equal(items(set)[0], first);
    assert.equal(items(set)[1], extra);
    assert.equal(set.values, picture);
    assert.equal(set.set([{ id: 2, n: 0 }, again]), false);
    assert.equal(items(set)[0], first);
    assert.equal(items(set)[1], extra);
    assert.equal(set.set([again]), true);
    assert.deepStrictEqual(items(set), [first]);
    assert.equal(set.set([extra, { id: 3 }]), true);
    assert.equal(items(set)[0], extra);
    assert.equal(items(set)[1].id, 3);
  });

  it("treats NaN as one element and -0 as distinct from 0", () => {
    const set = new ReactiveSet([Number.NaN, Number.NaN, 0, -0]);
    assert.equal(set.count, 3);
    assert.equal(set.contains(Number.NaN), true);
    assert.equal(set.contains(-0), true);
    assert.equal(set.add(Number.NaN), false);
    assert.equal(set.remove(0), true);
    assert.equal(set.contains(0), false);
    assert.equal(set.contains(-0), true);

    const strict = new ReactiveSet([Number.NaN, Number.NaN, 0, -0], {
      equals: (a, b) => a === b,
    });
    assert.equal(strict.count, 3);
    assert.equal(strict.contains(Number.NaN), false);
    assert.equal(strict.contains(0), true);
    assert.equal(strict.contains(-0), true);
    assert.equal(Object.is(items(strict)[0], Number.NaN), true);
    assert.equal(Object.is(items(strict)[1], Number.NaN), true);
    assert.equal(Object.is(items(strict)[2], 0), true);
  });

  it("distinguishes null and undefined", () => {
    const set = new ReactiveSet([null, undefined, null]);
    assert.equal(set.count, 2);
    assert.equal(set.contains(null), true);
    assert.equal(set.contains(undefined), true);
    assert.equal(set.remove(null), true);
    assert.equal(set.contains(null), false);
    assert.deepStrictEqual(items(set), [undefined]);
  });

  it("replaces the whole set in one write and leaves it unchanged when apply is rejected", () => {
    const set = new ReactiveSet(["a", "b"]);
    const picture = set.values;
    assert.equal(set.set(["b", "c", "c"]), true);
    assert.deepStrictEqual(items(set), ["b", "c"]);
    assert.notEqual(set.values, picture);
    assert.throws(() => set.set(null), TypeError);
    assert.equal(set.set(new Set(["b", "c"])), false);
    assert.deepStrictEqual(items(set), ["b", "c"]);

    const before = set.values;
    assert.throws(
      () => set.apply([{ kind: ChangeKind.removed, item: "missing" }]),
      (error) => error instanceof ReactiveException
        && error.message === "Apply cannot remove an element that is not in the set.",
    );
    assert.throws(
      () => set.apply([{ kind: ChangeKind.added, item: "b" }]),
      (error) => error instanceof ReactiveException
        && error.message === "Apply cannot add an element that is already in the set.",
    );
    assert.throws(
      () => set.apply([{ kind: ChangeKind.updated, item: "missing" }]),
      (error) => error instanceof ReactiveException
        && error.message === "Apply cannot update an element that is not in the set.",
    );
    assert.throws(
      () => set.apply([{ kind: "moved", item: "b" }]),
      (error) => error instanceof ReactiveException
        && error.message === "Apply cannot use an unrecognised change.",
    );
    assert.throws(() => set.apply(null), TypeError);
    assert.throws(() => set.apply(/** @type {any} */ ([null])), TypeError);
    assert.equal(set.values, before);
    assert.deepStrictEqual(items(set), ["b", "c"]);
  });

  it("runs removed, then added, then updated, and publishes one picture", () => {
    const first = { id: 1, tag: "first" };
    const replacement = { id: 1, tag: "next" };
    const set = new ReactiveSet([first, "b"], {
      equals: (candidate, stored) => (candidate?.id ?? candidate) === (stored?.id ?? stored),
    });
    assert.equal(set.apply([
      { kind: "added", item: "c" },
      { kind: "removed", item: "b" },
      { kind: "updated", item: replacement },
    ]), true);
    assert.equal(items(set)[0], replacement);
    assert.deepStrictEqual(items(set).slice(1), ["c"]);

    const same = new ReactiveSet(["a"]);
    const stable = same.values;
    assert.equal(same.apply([
      { kind: "added", item: "a" },
      { kind: "removed", item: "a" },
    ]), false);
    assert.equal(same.values, stable);

    assert.throws(
      () => set.apply([
        { kind: "removed", item: "missing" },
        { kind: "added", item: "z" },
      ]),
      ReactiveException,
    );
    assert.equal(set.contains("z"), false);
  });

  it("walks a snapshot, so a write during iteration does not change the walk", () => {
    const set = new ReactiveSet(["a", "b", "c"]);
    /** @type {string[]} */
    const seen = [];
    for (const item of set) {
      seen.push(item);
      if (item === "a") set.clear();
    }
    assert.deepStrictEqual(seen, ["a", "b", "c"]);
    assert.deepStrictEqual(items(set), []);
  });

  it("refuses whole-set assignment through value, setValue, and exchange", () => {
    const set = new ReactiveSet(["a"]);
    const picture = set.values;
    assert.throws(() => set.value, TypeError);
    assert.throws(() => {
      set.value = /** @type {any} */ (new Set());
    }, TypeError);
    assert.throws(() => set.setValue(["b"]), TypeError);
    assert.throws(() => set.exchange(["b"]), TypeError);
    assert.equal(set.values, picture);
  });

  it("lets a throwing equals or compare reach the writer and store nothing", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const set = new ReactiveSet(["a"], {
        equals() {
          throw new Error("bad equals");
        },
      });
      let runs = 0;
      reactor.add(() => {
        runs++;
        set.count;
      });
      box.drain();
      assert.throws(() => set.add("b"), /bad equals/);
      assert.throws(() => set.remove("a"), /bad equals/);
      assert.throws(() => set.contains("a"), /bad equals/);
      assert.deepStrictEqual(items(set), ["a"]);
      box.drain();
      assert.equal(runs, 1);

      const sorted = new ReactiveSet([1], {
        compare() {
          throw new Error("bad compare");
        },
      });
      assert.equal(sorted.sorted, true);
      assert.throws(() => sorted.add(2), /bad compare/);
      assert.deepStrictEqual(items(sorted), [1]);
      assert.equal(box.errors.length, 0);
    });
  });
});

describe("ReactiveSet tracking", () => {
  it("reruns whole-set readers when the picture changes, not on an equal write", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const set = new ReactiveSet(["a"]);
      /** @type {number[]} */
      const counts = [];
      /** @type {string[][]} */
      const pictures = [];
      let sortedReads = 0;
      reactor.add(() => {
        counts.push(set.count);
      });
      reactor.add(() => {
        pictures.push(items(set.values));
      });
      reactor.add(() => {
        sortedReads++;
        set.sorted;
      });
      box.drain();
      set.add("a");
      box.drain();
      assert.deepStrictEqual(counts, [1]);
      assert.deepStrictEqual(pictures, [["a"]]);
      assert.equal(sortedReads, 1);

      set.add("b");
      assert.deepStrictEqual(pictures, [["a"]]);
      box.drain();
      assert.deepStrictEqual(counts, [1, 2]);
      assert.deepStrictEqual(pictures, [["a"], ["a", "b"]]);
      assert.equal(sortedReads, 1);
      assert.equal(box.errors.length, 0);
    });
  });

  it("notifies presence only for the element that was added or removed", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const set = new ReactiveSet(["a"]);
      /** @type {boolean[]} */
      const hasA = [];
      /** @type {boolean[]} */
      const hasB = [];
      /** @type {boolean[]} */
      const hasC = [];
      reactor.add(() => {
        hasA.push(set.contains("a"));
      });
      reactor.add(() => {
        hasB.push(set.contains("b"));
      });
      reactor.add(() => {
        hasC.push(set.contains("c"));
      });
      box.drain();
      set.add("b");
      box.drain();
      assert.deepStrictEqual(hasA, [true]);
      assert.deepStrictEqual(hasB, [false, true]);
      assert.deepStrictEqual(hasC, [false]);

      set.remove("a");
      box.drain();
      assert.deepStrictEqual(hasA, [true, false]);
      assert.deepStrictEqual(hasB, [false, true]);
      set.add("a");
      set.remove("b");
      box.drain();
      assert.deepStrictEqual(hasA, [true, false, true]);
      assert.deepStrictEqual(hasB, [false, true, false]);
      assert.deepStrictEqual(hasC, [false]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("clear notifies elements that were present and leaves an absent element alone", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const set = new ReactiveSet(["a", "a"]);
      /** @type {boolean[]} */
      const hasA = [];
      /** @type {boolean[]} */
      const hasB = [];
      /** @type {number[]} */
      const counts = [];
      reactor.add(() => {
        hasA.push(set.contains("a"));
      });
      reactor.add(() => {
        hasB.push(set.contains("b"));
      });
      reactor.add(() => {
        counts.push(set.count);
      });
      box.drain();
      set.clear();
      box.drain();
      assert.deepStrictEqual(hasA, [true, false]);
      assert.deepStrictEqual(hasB, [false]);
      assert.deepStrictEqual(counts, [1, 0]);
      set.clear();
      box.drain();
      assert.deepStrictEqual(counts, [1, 0]);
      assert.deepStrictEqual(hasA, [true, false]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("an instance update notifies the whole set and not presence", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const equals = (candidate, stored) => candidate.id === stored.id;
      const first = { id: 1, tag: "first" };
      const next = { id: 1, tag: "next" };
      const set = new ReactiveSet([first], { equals });
      /** @type {boolean[]} */
      const present = [];
      /** @type {number[]} */
      const counts = [];
      /** @type {string[]} */
      const tags = [];
      reactor.add(() => {
        present.push(set.contains({ id: 1 }));
      });
      reactor.add(() => {
        counts.push(set.count);
      });
      reactor.add(() => {
        tags.push(items(set)[0]?.tag ?? "none");
      });
      box.drain();
      assert.equal(set.apply([{ kind: ChangeKind.updated, item: next }]), true);
      box.drain();
      assert.deepStrictEqual(present, [true]);
      assert.deepStrictEqual(counts, [1, 1]);
      assert.deepStrictEqual(tags, ["first", "next"]);
      assert.equal(items(set)[0], next);
      assert.equal(box.errors.length, 0);
    });
  });

  it("set notifies presence only for elements the membership change added or removed", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const set = new ReactiveSet(["a", "b"]);
      /** @type {boolean[]} */
      const hasA = [];
      /** @type {boolean[]} */
      const hasB = [];
      /** @type {boolean[]} */
      const hasC = [];
      let wholes = 0;
      reactor.add(() => {
        hasA.push(set.contains("a"));
      });
      reactor.add(() => {
        hasB.push(set.contains("b"));
      });
      reactor.add(() => {
        hasC.push(set.contains("c"));
      });
      reactor.add(() => {
        wholes++;
        set.count;
      });
      box.drain();
      assert.equal(set.set(["b", "c"]), true);
      box.drain();
      assert.deepStrictEqual(hasA, [true, false]);
      assert.deepStrictEqual(hasB, [true]);
      assert.deepStrictEqual(hasC, [false, true]);
      assert.equal(wholes, 2);
      assert.equal(set.set(["c", "b"]), false);
      box.drain();
      assert.equal(wholes, 2);
      assert.deepStrictEqual(items(set), ["b", "c"]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("enumeration subscribes to the whole set, even when the walk is empty or stops early", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const set = new ReactiveSet();
      /** @type {string[][]} */
      const seen = [];
      reactor.add(() => {
        seen.push(items(set));
      });
      box.drain();
      set.add("a");
      box.drain();
      assert.deepStrictEqual(seen, [[], ["a"]]);

      const filled = new ReactiveSet(["a", "b"]);
      let runs = 0;
      reactor.add(() => {
        runs++;
        for (const item of filled) {
          if (item === "a") break;
        }
      });
      box.drain();
      filled.add("c");
      box.drain();
      assert.equal(runs, 2);
      assert.equal(box.errors.length, 0);
    });
  });

  it("does not subscribe when code reads a picture", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const set = new ReactiveSet(["a", "b"]);
      const picture = set.values;
      let runs = 0;
      /** @type {unknown[]} */
      const seen = [];
      reactor.add(() => {
        runs++;
        seen.push(picture.count, picture.contains("b"), items(picture).join(","), picture.diff(undefined).length);
      });
      box.drain();
      set.add("c");
      set.remove("a");
      set.clear();
      box.drain();
      assert.equal(runs, 1);
      assert.deepStrictEqual(seen, [2, true, "a,b", 2]);
      assert.deepStrictEqual(items(picture), ["a", "b"]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("coalesces several writes into one scheduled run and does not run them inline", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const set = new ReactiveSet();
      /** @type {string[][]} */
      const seen = [];
      reactor.add(() => {
        seen.push(items(set));
      });
      box.drain();
      set.add("a");
      set.add("b");
      set.remove("a");
      set.add("c");
      assert.deepStrictEqual(seen, [[]]);
      box.drain();
      assert.deepStrictEqual(seen, [[], ["b", "c"]]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("a reaction that writes without reading is not scheduled again", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const set = new ReactiveSet();
      let runs = 0;
      reactor.add(() => {
        runs++;
        if (runs === 1) {
          set.add(1);
          set.add(2);
          set.remove(1);
          set.set([3]);
          set.apply([{ kind: "added", item: 4 }, { kind: "removed", item: 3 }]);
          set.clear();
        }
      });
      box.drain();
      assert.equal(runs, 1);
      assert.deepStrictEqual(items(set), []);
      assert.equal(box.errors.length, 0);
    });
  });

  it("sees the final picture when a run writes several times", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const set = new ReactiveSet();
      /** @type {string[][]} */
      const seen = [];
      reactor.add(() => {
        seen.push(items(set));
        if (seen.length === 1) {
          set.add("a");
          set.add("b");
          set.remove("a");
        }
      });
      box.drain();
      assert.deepStrictEqual(seen, [[], ["b"]]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("does not subscribe a read made while recording is paused", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const set = new ReactiveSet(["a"]);
      let runs = 0;
      reactor.add(() => {
        runs++;
        Reaction.pause(() => {
          set.count;
          set.values;
          set.contains("a");
          set.contains("missing");
          for (const _item of set) {
            /* snapshot, still paused */
          }
        });
      });
      box.drain();
      set.add("b");
      set.remove("a");
      set.clear();
      box.drain();
      assert.equal(runs, 1);
      assert.equal(box.errors.length, 0);
    });
  });

  it("does not run a disposed reaction, including one already queued", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const set = new ReactiveSet();
      let runs = 0;
      const reaction = reactor.add(() => {
        runs++;
        set.contains("a");
      });
      box.drain();
      set.add("a");
      reaction?.dispose();
      box.drain();
      assert.equal(runs, 1);
      set.remove("a");
      box.drain();
      assert.equal(runs, 1);
      assert.equal(reaction?.disposed, true);
      assert.equal(box.errors.length, 0);
    });
  });

  it("does not run reactions after the reactor is disposed", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const set = new ReactiveSet(["a"]);
      let runs = 0;
      reactor.add(() => {
        runs++;
        set.contains("a");
        set.count;
        set.values;
      });
      box.drain();
      reactor.dispose();
      set.add("b");
      set.clear();
      box.drain();
      assert.equal(runs, 1);
      assert.equal(box.errors.length, 0);
    });
  });
});

describe("ReactiveSet pictures", () => {
  it("keeps an old picture intact after later writes", () => {
    const kept = { id: 1 };
    const set = new ReactiveSet([kept, "b"]);
    const before = set.values;
    assert.equal(Object.isFrozen(before), true);
    assert.throws(() => {
      before.count = 9;
    }, TypeError);
    set.add("c");
    set.remove(kept);
    set.clear();
    assert.equal(before.count, 2);
    assert.equal(before.contains(kept), true);
    assert.deepStrictEqual(items(before), [kept, "b"]);
    assert.deepStrictEqual(items(set), []);
    assert.notEqual(set.values, before);
  });

  it("reuses the empty picture and the current picture when nothing changes", () => {
    const set = new ReactiveSet();
    const empty = set.values;
    set.add("a");
    set.remove("a");
    assert.equal(set.values, empty);
    set.add("a");
    set.clear();
    assert.equal(set.values, empty);
    set.clear();
    assert.equal(set.values, empty);
    const filled = new ReactiveSet(["a", "b"]);
    const picture = filled.values;
    assert.equal(filled.add("a"), false);
    assert.equal(filled.remove("missing"), false);
    assert.equal(filled.set(["b", "a"]), false);
    assert.equal(filled.values, picture);
    assert.deepStrictEqual(picture.diff(picture), []);
    assert.deepStrictEqual(empty.diff(null), []);
    assert.deepStrictEqual(empty.diff(undefined), []);
    assert.deepStrictEqual(empty.diff(), []);
    assert.equal(Object.isFrozen(empty.diff()), true);
  });

  it("diffs unsorted changes as removals and updates, then additions", () => {
    const first = { id: "b", n: 1 };
    const next = { id: "b", n: 2 };
    const set = new ReactiveSet(["a", first, "c"], {
      equals: (candidate, stored) => (candidate?.id ?? candidate) === (stored?.id ?? stored),
    });
    const before = set.values;
    set.apply([
      { kind: "removed", item: "a" },
      { kind: "updated", item: next },
      { kind: "added", item: "d" },
    ]);
    const changes = set.values.diff(before);
    assert.deepStrictEqual(changes, [
      { kind: "removed", item: "a" },
      { kind: "updated", item: next, previous: first },
      { kind: "added", item: "d" },
    ]);
    assert.equal(Object.isFrozen(changes), true);
    assert.equal(Object.isFrozen(changes[1]), true);
    assert.equal(Object.hasOwn(changes[0], "previous"), false);
    assert.equal(Object.hasOwn(changes[1], "previous"), true);
    assert.deepStrictEqual(items(before), ["a", first, "c"]);
    assert.deepStrictEqual(set.values.diff(null).map((change) => change.kind), ["added", "added", "added"]);
    assert.equal(ChangeKind.added, "added");
  });

  it("diffs a sorted set in compare order", () => {
    const set = new ReactiveSet([1, 3, 5], { compare: (a, b) => a - b });
    const before = set.values;
    assert.equal(set.set([4, 2, 3]), true);
    assert.deepStrictEqual(items(set), [2, 3, 4]);
    assert.deepStrictEqual(set.values.diff(before), [
      { kind: "removed", item: 1 },
      { kind: "added", item: 2 },
      { kind: "added", item: 4 },
      { kind: "removed", item: 5 },
    ]);
  });

  it("treats a null previous as empty and rejects a picture from another set", () => {
    const set = new ReactiveSet(["a"]);
    const other = new ReactiveSet(["a"]);
    assert.deepStrictEqual(set.values.diff(null), [{ kind: "added", item: "a" }]);
    assert.throws(
      () => set.values.diff(other.values),
      (error) => error instanceof ReactiveException
        && error.message === "Versions can only be compared if they come from the same set.",
    );
    assert.throws(() => set.values.diff(/** @type {any} */ (set)), ReactiveException);
    assert.throws(() => set.values.diff(/** @type {any} */ ([])), ReactiveException);
    assert.deepStrictEqual(items(other), ["a"]);
  });
});
