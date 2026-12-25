import { describe, it } from "node:test";
import assert from "node:assert/strict";
import { Reaction, ReactiveException, Register, Signal } from "../src/index.js";
import { harness } from "../testing/helpers.js";

describe("Register", () => {
  it("stores the initial value and does not trigger", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const reg = new Register("Ada");
      let runs = 0;
      reactor.add(() => {
        runs++;
        reg.value;
      });
      assert.equal(reg.value, "Ada");
      assert.equal(runs, 0);
      box.drain();
      assert.equal(runs, 1);
      reg.value = "Ada";
      box.drain();
      assert.equal(runs, 1);
    } finally {
      box.close();
    }
  });

  it("uses undefined when no initial value is given", () => {
    const reg = new Register();
    assert.equal(reg.value, undefined);
    assert.equal(reg.setValue(undefined), false);
  });

  it("keeps its name", () => {
    const reg = new Register(1, { name: "count" });
    assert.equal(reg.name, "count");
    reg.name = "other";
    assert.equal(reg.name, "other");
  });

  it("uses Object.is, so NaN matches and -0 does not match 0", () => {
    const reg = new Register(NaN);
    assert.equal(reg.setValue(NaN), false);
    const signed = new Register(0);
    assert.equal(signed.setValue(-0), true);
    assert.equal(Object.is(signed.value, -0), true);
  });

  it("uses a custom equals function", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const reg = new Register({ id: 1, n: 0 }, {
        equals: (a, b) => a.id === b.id && a.n === b.n,
      });
      let runs = 0;
      reactor.add(() => {
        runs++;
        reg.value;
      });
      box.drain();
      reg.value = { id: 1, n: 0 };
      box.drain();
      assert.equal(runs, 1);
      reg.value = { id: 1, n: 1 };
      box.drain();
      assert.equal(runs, 2);
    } finally {
      box.close();
    }
  });

  it("lets a throwing equals reach the writer and stores nothing", () => {
    const box = harness();
    try {
      const reg = new Register(1, {
        equals: () => {
          throw new Error("bad equals");
        },
      });
      assert.throws(() => {
        reg.value = 2;
      }, (error) => error instanceof Error && error.message === "bad equals");
      assert.equal(reg.value, 1);
      assert.equal(box.errors.length, 0);
    } finally {
      box.close();
    }
  });

  it("rejects an equals option that is not a function", () => {
    assert.throws(() => new Register(1, { equals: /** @type {any} */ (1) }), ReactiveException);
  });

  it("setValue reports whether the value changed and exchange does not subscribe", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const reg = new Register(1);
      let runs = 0;
      reactor.add(() => {
        runs++;
        const result = reg.exchange(1);
        assert.equal(result.changed, false);
        assert.equal(result.oldValue, 1);
      });
      box.drain();
      assert.equal(runs, 1);
      assert.equal(reg.setValue(2), true);
      assert.equal(reg.setValue(2), false);
      const swapped = reg.exchange(3);
      assert.equal(swapped.changed, true);
      assert.equal(swapped.oldValue, 2);
      box.drain();
      assert.equal(runs, 1);
    } finally {
      box.close();
    }
  });

  it("subscribes on read and reruns readers when the value changes", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const reg = new Register(0);
      /** @type {number[]} */
      const seen = [];
      reactor.add(() => seen.push(reg.value));
      box.drain();
      reg.value = 4;
      box.drain();
      assert.deepEqual(seen, [0, 4]);
    } finally {
      box.close();
    }
  });
});

describe("Signal", () => {
  it("reruns readers when triggered and ignores a paused read", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const refresh = new Signal("refresh");
      let runs = 0;
      let pausedRuns = 0;
      const named = reactor.add("watch", () => {
        runs++;
        refresh.recordRead();
      });
      reactor.add(() => {
        pausedRuns++;
        Reaction.pause(() => refresh.recordRead());
      });
      box.drain();
      assert.equal(named?.name, "watch");
      assert.equal(runs, 1);
      assert.equal(pausedRuns, 1);
      refresh.triggerReactions();
      box.drain();
      assert.equal(runs, 2);
      assert.equal(pausedRuns, 1);
      refresh.recordRead();
      refresh.triggerReactions();
      box.drain();
      assert.equal(runs, 3);
      assert.equal(pausedRuns, 1);
    } finally {
      box.close();
    }
  });
});
