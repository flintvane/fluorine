import { describe, it } from "node:test";
import assert from "node:assert/strict";
import {
  Reaction,
  ReactiveQueue,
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

/** @param {ReactiveQueue} queue */
function drainFront(queue) {
  /** @type {any[]} */
  const items = [];
  while (true) {
    const result = queue.tryPopFront();
    if (!result.taken) return items;
    items.push(result.item);
  }
}

describe("ReactiveQueue construction", () => {
  it("starts empty or from an iterable and does not need a scheduler", () => {
    const empty = new ReactiveQueue();
    const blank = new ReactiveQueue(undefined);
    const fromArray = new ReactiveQueue([]);
    assert.equal(empty.count, 0);
    assert.equal(blank.count, 0);
    assert.equal(fromArray.count, 0);
    assert.equal(empty.tryPopFront().taken, false);
    assert.ok(empty instanceof Register);
    assert.equal(ReactiveQueue.Version, undefined);
    assert.equal(empty[Symbol.iterator], undefined);

    const queue = new ReactiveQueue(["a", "b", "c"], { name: "jobs" });
    assert.equal(queue.name, "jobs");
    assert.equal(queue.count, 3);
    assert.deepStrictEqual(drainFront(queue), ["a", "b", "c"]);
    assert.equal(queue.count, 0);
  });

  it("copies an iterable, keeps duplicates, and ignores later edits of the source", () => {
    const source = ["a", "a"];
    const queue = new ReactiveQueue(source);
    source.push("c");
    source[0] = "z";
    assert.deepStrictEqual(drainFront(queue), ["a", "a"]);

    function* generate() {
      yield 1;
      yield 1;
    }
    assert.deepStrictEqual(drainFront(new ReactiveQueue(generate())), [1, 1]);
    assert.deepStrictEqual(drainFront(new ReactiveQueue("ab")), ["a", "b"]);

    const same = { id: 1 };
    const instances = new ReactiveQueue([same, same]);
    assert.equal(instances.popFront(), same);
    assert.equal(instances.popFront(), same);
  });

  it("rejects null, a non-iterable, and a bad options value", () => {
    assert.throws(() => new ReactiveQueue(null), TypeError);
    assert.throws(() => new ReactiveQueue(1), TypeError);
    assert.throws(() => new ReactiveQueue({ name: "jobs" }), TypeError);
    assert.throws(() => new ReactiveQueue([], "options"), TypeError);
    assert.throws(() => new ReactiveQueue([], []), TypeError);
    const named = new ReactiveQueue(undefined, { name: "jobs" });
    assert.equal(named.name, "jobs");
    assert.equal(new ReactiveQueue([], null).count, 0);
  });

  it("has no picture and does not compare elements", () => {
    const queue = new ReactiveQueue([1]);
    assert.throws(() => queue.value, TypeError);
    assert.throws(() => {
      queue.value = /** @type {any} */ (2);
    }, TypeError);
    assert.throws(() => queue.setValue(2), TypeError);
    assert.throws(() => queue.exchange(2), TypeError);
    assert.equal(queue.count, 1);
    queue.pushBack(1);
    assert.equal(queue.count, 2);
    assert.deepStrictEqual(drainFront(queue), [1, 1]);
  });

  it("does not subscribe or notify while it is constructed", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      let runs = 0;
      /** @type {ReactiveQueue | null} */
      let created = null;
      reactor.add(() => {
        runs++;
        created = new ReactiveQueue([1, 2]);
      });
      box.drain();
      assert.equal(runs, 1);
      created?.pushBack(3);
      box.drain();
      assert.equal(runs, 1);
      assert.deepStrictEqual(drainFront(/** @type {ReactiveQueue} */ (created)), [1, 2, 3]);
      assert.equal(box.errors.length, 0);
    });
  });
});

describe("ReactiveQueue edits", () => {
  it("is first in, first out, and can add or take at either end", () => {
    const queue = new ReactiveQueue();
    queue.pushBack("report");
    queue.pushBack("backup");
    queue.pushFront("urgent");
    assert.equal(queue.count, 3);
    assert.equal(queue.popFront(), "urgent");
    assert.equal(queue.popBack(), "backup");
    assert.equal(queue.popFront(), "report");
    assert.equal(queue.count, 0);

    const stack = new ReactiveQueue();
    stack.pushBack("typed a");
    stack.pushBack("typed b");
    stack.pushBack("deleted");
    assert.deepStrictEqual(
      [stack.popBack(), stack.popBack(), stack.popBack()],
      ["deleted", "typed b", "typed a"],
    );
  });

  it("distinguishes an empty pop from a stored undefined, null, NaN, or -0", () => {
    const queue = new ReactiveQueue([undefined, null, Number.NaN, -0, 0]);
    const first = queue.tryPopFront();
    assert.deepStrictEqual(first, { taken: true, item: undefined });
    assert.equal(queue.popFront(), null);
    assert.equal(Object.is(queue.popFront(), Number.NaN), true);
    assert.equal(Object.is(queue.popFront(), -0), true);
    assert.equal(Object.is(queue.popFront(), 0), true);
    const missed = queue.tryPopFront();
    const missedBack = queue.tryPopBack();
    assert.equal(missed, missedBack);
    assert.equal(missed.taken, false);
    assert.equal(missed.item, undefined);
    assert.equal(Object.isFrozen(missed), true);
    assert.throws(() => {
      missed.taken = true;
    }, TypeError);
    assert.throws(
      () => queue.popFront(),
      (error) => error instanceof Error && error.message === "The queue is empty.",
    );
    assert.throws(
      () => queue.popBack(),
      (error) => error instanceof Error && error.message === "The queue is empty.",
    );
    assert.equal(queue.count, 0);
  });

  it("clears every element and leaves an empty queue alone", () => {
    const queue = new ReactiveQueue([1, 2, 3]);
    queue.clear();
    assert.equal(queue.count, 0);
    assert.equal(queue.tryPopFront().taken, false);
    queue.clear();
    queue.pushFront(4);
    assert.equal(queue.popBack(), 4);
    queue.pushBack(5);
    queue.pushBack(6);
    queue.clear();
    assert.deepStrictEqual(drainFront(queue), []);
  });

  it("takes each element once from either end", () => {
    const queue = new ReactiveQueue([1, 2, 3, 4, 5, 6]);
    /** @type {number[]} */
    const taken = [];
    taken.push(queue.popFront());
    taken.push(queue.popBack());
    taken.push(queue.popFront());
    taken.push(queue.popBack());
    taken.push(queue.popFront());
    taken.push(queue.popBack());
    assert.deepStrictEqual(taken.sort((a, b) => a - b), [1, 2, 3, 4, 5, 6]);
    assert.equal(queue.count, 0);
  });
});

describe("ReactiveQueue tracking", () => {
  it("wakes the head only when that end changes, and the tail and count on their own", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const queue = new ReactiveQueue(["x", "y"]);
      let head = 0;
      let tail = 0;
      /** @type {number[]} */
      const counts = [];
      reactor.add(() => {
        head++;
        queue._head.recordRead();
      });
      reactor.add(() => {
        tail++;
        queue._tail.recordRead();
      });
      reactor.add(() => {
        counts.push(queue.count);
      });
      box.drain();
      assert.equal(head, 1);
      assert.equal(tail, 1);
      assert.deepStrictEqual(counts, [2]);

      queue.pushBack("z");
      box.drain();
      assert.equal(head, 1);
      assert.equal(tail, 2);
      assert.deepStrictEqual(counts, [2, 3]);

      queue.pushFront("w");
      box.drain();
      assert.equal(head, 2);
      assert.equal(tail, 2);
      assert.deepStrictEqual(counts, [2, 3, 4]);

      assert.equal(queue.popFront(), "w");
      box.drain();
      assert.equal(head, 3);
      assert.equal(tail, 2);
      assert.deepStrictEqual(counts, [2, 3, 4, 3]);

      assert.equal(queue.popBack(), "z");
      box.drain();
      assert.equal(head, 3);
      assert.equal(tail, 3);
      assert.deepStrictEqual(counts, [2, 3, 4, 3, 2]);

      queue.popFront();
      queue.popFront();
      box.drain();
      assert.equal(queue.count, 0);
      assert.equal(head, 4);
      assert.equal(tail, 4);
      assert.equal(counts.at(-1), 0);

      queue.clear();
      assert.equal(queue.tryPopFront().taken, false);
      assert.equal(queue.tryPopBack().taken, false);
      assert.throws(() => queue.popFront(), /The queue is empty/);
      box.drain();
      assert.equal(head, 4);
      assert.equal(tail, 4);
      assert.equal(counts.length, 6);

      queue.pushBack("again");
      box.drain();
      assert.equal(head, 5);
      assert.equal(tail, 5);
      queue.clear();
      box.drain();
      assert.equal(head, 6);
      assert.equal(tail, 6);
      assert.equal(counts.at(-1), 0);
      assert.equal(box.errors.length, 0);
    });
  });

  it("takes buffered items one per run and runs once more when the pop finds the queue empty", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const queue = new ReactiveQueue([1, 2, 3]);
      let runs = 0;
      /** @type {number[]} */
      const seen = [];
      reactor.add(() => {
        runs++;
        const result = queue.tryPopFront();
        if (result.taken) seen.push(result.item);
      });
      box.drain();
      assert.deepStrictEqual(seen, [1, 2, 3]);
      assert.equal(runs, 4);
      box.drain();
      assert.equal(runs, 4);

      queue.pushBack(1);
      box.drain();
      assert.deepStrictEqual(seen, [1, 2, 3, 1]);
      assert.equal(runs, 6);
      assert.equal(box.errors.length, 0);
    });
  });

  it("follows the same run counts at the tail", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const onePerRun = new ReactiveQueue([1, 2, 3]);
      const drained = new ReactiveQueue([1, 2, 3]);
      let oneRuns = 0;
      let drainRuns = 0;
      /** @type {number[]} */
      const oneSeen = [];
      /** @type {number[]} */
      const drainSeen = [];
      reactor.add(() => {
        oneRuns++;
        const result = onePerRun.tryPopBack();
        if (result.taken) oneSeen.push(result.item);
      });
      reactor.add(() => {
        drainRuns++;
        while (true) {
          const result = drained.tryPopBack();
          if (!result.taken) break;
          drainSeen.push(result.item);
        }
      });
      box.drain();
      assert.deepStrictEqual(oneSeen, [3, 2, 1]);
      assert.equal(oneRuns, 4);
      assert.deepStrictEqual(drainSeen, [3, 2, 1]);
      assert.equal(drainRuns, 2);
      box.drain();
      assert.equal(oneRuns, 4);
      assert.equal(drainRuns, 2);
      assert.equal(box.errors.length, 0);
    });
  });

  it("drains a queue in one run and follows up once", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const queue = new ReactiveQueue([1, 2, 3]);
      let runs = 0;
      /** @type {number[]} */
      const seen = [];
      reactor.add(() => {
        runs++;
        while (true) {
          const result = queue.tryPopFront();
          if (!result.taken) break;
          seen.push(result.item);
        }
      });
      box.drain();
      assert.deepStrictEqual(seen, [1, 2, 3]);
      assert.equal(runs, 2);
      queue.pushBack(4);
      queue.pushBack(5);
      box.drain();
      assert.deepStrictEqual(seen, [1, 2, 3, 4, 5]);
      assert.equal(runs, 4);
      assert.equal(box.errors.length, 0);
    });
  });

  it("wakes a waiting reader at either end when an element is added to an empty queue", () => {
    withHarness((box) => {
      /** @type {Array<{ readTail: boolean, addTail: boolean }>} */
      const cases = [
        { readTail: false, addTail: true },
        { readTail: false, addTail: false },
        { readTail: true, addTail: true },
        { readTail: true, addTail: false },
      ];
      for (const entry of cases) {
        const reactor = box.reactor();
        const queue = new ReactiveQueue();
        let runs = 0;
        /** @type {number[]} */
        const seen = [];
        reactor.add(() => {
          runs++;
          const result = entry.readTail ? queue.tryPopBack() : queue.tryPopFront();
          if (result.taken) seen.push(result.item);
        });
        box.drain();
        assert.equal(runs, 1);
        if (entry.addTail) queue.pushBack(9);
        else queue.pushFront(9);
        box.drain();
        assert.deepStrictEqual(seen, [9]);
        assert.equal(runs, 3);
      }
      assert.equal(box.errors.length, 0);
    });
  });

  it("subscribes count, including while the queue is empty, and again on every size change", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const queue = new ReactiveQueue();
      let runs = 0;
      /** @type {number[]} */
      const seen = [];
      reactor.add(() => {
        runs++;
        seen.push(queue.count);
      });
      box.drain();
      assert.deepStrictEqual(seen, [0]);

      const step = (/** @type {() => void} */ write, /** @type {number} */ expected) => {
        const before = runs;
        write();
        box.drain();
        assert.equal(runs, before + 1);
        assert.equal(seen.at(-1), expected);
      };
      step(() => queue.pushBack(1), 1);
      step(() => queue.pushFront(2), 2);
      step(() => queue.pushBack(3), 3);
      step(() => queue.popFront(), 2);
      step(() => queue.popBack(), 1);
      step(() => {
        queue.tryPopFront();
      }, 0);
      step(() => queue.pushFront(4), 1);
      step(() => {
        queue.tryPopBack();
      }, 0);
      queue.pushBack(5);
      queue.pushBack(6);
      box.drain();
      step(() => queue.clear(), 0);
      queue.clear();
      box.drain();
      assert.equal(seen.at(-1), 0);
      assert.equal(box.errors.length, 0);
    });
  });

  it("subscribes an empty pop that throws, then delivers the next push", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const queue = new ReactiveQueue();
      let runs = 0;
      let got = -1;
      reactor.add(() => {
        runs++;
        got = queue.popFront();
      });
      box.drain();
      assert.equal(runs, 1);
      assert.equal(got, -1);
      assert.equal(box.errors.length, 1);
      assert.equal(box.errors[0] instanceof Error, true);
      assert.equal(/** @type {Error} */ (box.errors[0]).message, "The queue is empty.");

      queue.pushBack(4);
      box.drain();
      assert.equal(got, 4);
      assert.equal(runs, 3);
      assert.equal(box.errors.length, 2);
      box.drain();
      assert.equal(runs, 3);
    });
  });

  it("still schedules a follow-up when the same run pushes and then pops", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const queue = new ReactiveQueue();
      let runs = 0;
      reactor.add(() => {
        runs++;
        if (runs === 1) {
          queue.pushBack("a");
          const result = queue.tryPopFront();
          assert.equal(result.taken, true);
          assert.equal(result.item, "a");
        }
      });
      box.drain();
      assert.equal(runs, 2);
      assert.equal(queue.tryPopFront().taken, false);
      assert.equal(box.errors.length, 0);
    });
  });

  it("drops the head watch when a later run does not pop", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const queue = new ReactiveQueue();
      let watch = true;
      let runs = 0;
      /** @type {string[]} */
      const seen = [];
      reactor.add(() => {
        runs++;
        if (!watch) return;
        const result = queue.tryPopFront();
        if (result.taken) seen.push(result.item);
      });
      box.drain();
      assert.equal(runs, 1);
      queue.pushBack("a");
      queue.pushBack("b");
      watch = false;
      box.drain();
      assert.equal(runs, 2);
      assert.deepStrictEqual(seen, []);
      queue.pushBack("c");
      box.drain();
      assert.equal(runs, 2);
      assert.deepStrictEqual(drainFront(queue), ["a", "b", "c"]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("a paused pop consumes the element and does not subscribe", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const queue = new ReactiveQueue();
      queue.pushBack("hidden");
      let runs = 0;
      /** @type {any} */
      let paused = null;
      reactor.add(() => {
        runs++;
        Reaction.pause(() => {
          const result = queue.tryPopFront();
          paused = result.taken ? result.item : null;
          queue.count;
        });
      });
      box.drain();
      assert.equal(runs, 1);
      assert.equal(paused, "hidden");
      queue.pushBack("later");
      box.drain();
      assert.equal(runs, 1);
      assert.equal(queue.popFront(), "later");
      assert.equal(box.errors.length, 0);
    });
  });

  it("does not run a disposed reaction, including one already queued", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const queue = new ReactiveQueue();
      let runs = 0;
      const reaction = reactor.add(() => {
        runs++;
        queue.tryPopFront();
      });
      box.drain();
      assert.equal(runs, 1);
      queue.pushBack("z");
      reaction?.dispose();
      box.drain();
      assert.equal(runs, 1);
      assert.equal(queue.popFront(), "z");
      assert.equal(reaction?.disposed, true);

      const waiting = new ReactiveQueue();
      let waitingRuns = 0;
      const queued = reactor.add(() => {
        waitingRuns++;
        waiting.count;
      });
      box.drain();
      waiting.pushBack("a");
      queued?.dispose();
      box.drain();
      assert.equal(waitingRuns, 1);
      assert.equal(box.errors.length, 0);
    });
  });

  it("does not run reactions after the reactor is disposed", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const queue = new ReactiveQueue();
      let runs = 0;
      reactor.add(() => {
        runs++;
        queue.tryPopFront();
        queue.count;
      });
      box.drain();
      reactor.dispose();
      queue.pushBack("a");
      queue.clear();
      box.drain();
      assert.equal(runs, 1);
      assert.equal(queue.count, 0);
      assert.equal(box.errors.length, 0);
    });
  });

  it("writes record nothing, so a reaction that only writes is not scheduled again", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const queue = new ReactiveQueue();
      let runs = 0;
      reactor.add(() => {
        runs++;
        if (runs === 1) {
          queue.pushBack(1);
          queue.pushFront(2);
          queue.clear();
        }
      });
      box.drain();
      assert.equal(runs, 1);
      assert.equal(queue.count, 0);
      queue.pushBack(5);
      queue.pushFront(6);
      queue.popBack();
      queue.popFront();
      queue.clear();
      box.drain();
      assert.equal(runs, 1);
      assert.equal(box.errors.length, 0);
    });
  });

  it("sees the final count when a run changes the size several times", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const queue = new ReactiveQueue();
      /** @type {number[]} */
      const seen = [];
      reactor.add(() => {
        seen.push(queue.count);
        if (seen.length === 1) {
          queue.pushBack("a");
          queue.pushBack("b");
          queue.pushFront("c");
        }
      });
      box.drain();
      assert.deepStrictEqual(seen, [0, 3]);
      assert.deepStrictEqual(drainFront(queue), ["c", "a", "b"]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("coalesces several writes into one scheduled run and does not run them inline", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const queue = new ReactiveQueue();
      /** @type {number[]} */
      const seen = [];
      reactor.add(() => {
        seen.push(queue.count);
      });
      box.drain();
      queue.pushBack(1);
      queue.pushFront(2);
      queue.pushBack(3);
      assert.deepStrictEqual(seen, [0]);
      box.drain();
      assert.deepStrictEqual(seen, [0, 3]);
      assert.equal(box.errors.length, 0);
    });
  });

  it("lets an outside pop take the element a waiting reaction would have taken", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const queue = new ReactiveQueue();
      let runs = 0;
      /** @type {string[]} */
      const seen = [];
      reactor.add(() => {
        runs++;
        const result = queue.tryPopFront();
        if (result.taken) seen.push(result.item);
      });
      box.drain();
      queue.pushBack("a");
      queue.pushBack("b");
      assert.equal(queue.popFront(), "a");
      box.drain();
      assert.deepStrictEqual(seen, ["b"]);
      assert.equal(runs, 3);
      assert.equal(queue.count, 0);
      assert.equal(box.errors.length, 0);
    });
  });

  it("shares items between reactions so each element is taken once", () => {
    withHarness((box) => {
      const reactor = box.reactor();
      const queue = new ReactiveQueue([1, 2, 3, 4]);
      /** @type {number[]} */
      const taken = [];
      reactor.add(() => {
        const result = queue.tryPopFront();
        if (result.taken) taken.push(result.item);
      });
      reactor.add(() => {
        const result = queue.tryPopBack();
        if (result.taken) taken.push(result.item);
      });
      box.drain();
      assert.deepStrictEqual([...taken].sort((a, b) => a - b), [1, 2, 3, 4]);
      assert.equal(new Set(taken).size, 4);
      assert.equal(queue.count, 0);
      assert.equal(box.errors.length, 0);
    });
  });
});
