import { describe, it } from "node:test";
import assert from "node:assert/strict";
import {
  FakeClock,
  Reaction,
  Reactive,
  ReactiveException,
  Reactor,
  Register,
  Scheduler,
} from "../src/index.js";
import { harness, until } from "../testing/helpers.js";

describe("scheduler selection", () => {
  it("uses the current scheduler, then the default, and throws when both are missing", () => {
    const box = harness();
    const previous = Scheduler.default;
    try {
      Scheduler.default = null;
      assert.equal(Scheduler.current, null);
      assert.throws(() => new Reactor(), ReactiveException);
      assert.throws(() => new Reactor(null), ReactiveException);
      assert.equal(box.errors.length, 0);

      const fallback = box.scheduler("fallback");
      Scheduler.default = fallback;
      Scheduler.Default = fallback;
      assert.equal(Scheduler.default, fallback);
      assert.equal(Scheduler.Default, fallback);
      const created = new Reactor();
      assert.equal(created.scheduler, fallback);

      const explicit = box.scheduler("explicit");
      assert.equal(new Reactor(explicit).scheduler, explicit);

      /** @type {Scheduler | null} */
      let seenFromTurn = null;
      /** @type {Scheduler | null} */
      let seenNullArgument = null;
      const other = box.scheduler("other");
      new Reactor(other).add(() => {
        seenFromTurn = new Reactor().scheduler;
        seenNullArgument = new Reactor(null).scheduler;
      });
      box.drain();
      assert.equal(seenFromTurn, other);
      assert.equal(seenNullArgument, fallback);
      assert.equal(Scheduler.current, null);
    } finally {
      Scheduler.default = previous;
      box.close();
    }
  });

  it("rejects an empty name and runs work passed to run", () => {
    const box = harness();
    try {
      assert.throws(() => new Scheduler({ name: "   ", clock: box.clock }), ReactiveException);
      const scheduler = box.scheduler();
      assert.equal(scheduler.run(() => 4), 4);
      assert.equal(scheduler.run(null), undefined);
      let seen = false;
      scheduler.queue(() => {
        seen = Scheduler.current === scheduler;
        assert.equal(scheduler.run(() => Scheduler.current), scheduler);
      });
      box.drain();
      assert.equal(seen, true);
      assert.equal(Scheduler.current, null);
    } finally {
      box.close();
    }
  });

  it("refuses run while another scheduler is current", () => {
    const box = harness();
    try {
      const first = box.scheduler("first");
      const second = box.scheduler("second");
      /** @type {unknown} */
      let caught = null;
      new Reactor(first).add(() => {
        try {
          second.run(() => {});
        } catch (error) {
          caught = error;
        }
      });
      box.drain();
      assert.ok(caught instanceof ReactiveException);
    } finally {
      box.close();
    }
  });
});

describe("ordering and shutdown", () => {
  it("runs the first queued reaction as a microtask and the next one on a later turn", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      /** @type {string[]} */
      const order = [];
      reactor.add(() => order.push("a"));
      reactor.add(() => order.push("b"));
      assert.deepEqual(order, []);
      box.clock.flush();
      assert.deepEqual(order, ["a"]);
      box.drain();
      assert.deepEqual(order, ["a", "b"]);
    } finally {
      box.close();
    }
  });

  it("does not run queued work after shutdown, and a second shutdown does nothing", () => {
    const box = harness();
    try {
      const scheduler = box.scheduler();
      const reactor = new Reactor(scheduler);
      const reg = new Register(0);
      let runs = 0;
      let action = 0;
      reactor.add(() => {
        runs++;
        reg.value;
      });
      box.drain();
      scheduler.queue(() => {
        action++;
      });
      reg.value = 1;
      scheduler.shutdown();
      scheduler.shutdown();
      box.drain();
      assert.equal(runs, 1);
      assert.equal(action, 0);
      assert.equal(reactor.add(() => {}), null);
      reg.value = 2;
      box.drain();
      assert.equal(runs, 1);
      assert.equal(scheduler.isFinished, true);
    } finally {
      box.close();
    }
  });

  it("lets the running reaction finish and be the last work", () => {
    const box = harness();
    try {
      const scheduler = box.scheduler();
      const reactor = new Reactor(scheduler);
      const reg = new Register(0);
      let runs = 0;
      let finishing = false;
      reactor.add(() => {
        runs++;
        reg.value;
        if (runs === 1) {
          reg.value = 1;
          scheduler.shutdown();
          finishing = scheduler.isFinishing;
          scheduler.queue(() => {
            runs += 10;
          });
        }
      });
      box.drain();
      assert.equal(finishing, true);
      assert.equal(runs, 1);
      assert.equal(scheduler.isFinished, true);
      assert.equal(Reaction.current, null);
    } finally {
      box.close();
    }
  });

  it("shuts every scheduler down and does not wait for the current one", async () => {
    const box = harness();
    try {
      const first = box.scheduler("first");
      const second = box.scheduler("second");
      /** @type {Promise<void> | null} */
      let pending = null;
      new Reactor(first).add(() => {
        pending = Reactive.shutdown();
      });
      box.drain();
      assert.equal(first.isFinished, true);
      assert.equal(second.isFinished, true);
      await pending;
    } finally {
      box.close();
    }
  });

  it("warns when no handler is attached and when a handler throws", () => {
    const box = harness();
    const previous = Reactive.unhandledException;
    /** @type {unknown[]} */
    const warnings = [];
    const original = console.warn;
    console.warn = (...args) => warnings.push(args);
    try {
      Reactive.unhandledException = null;
      const reactor = box.reactor();
      reactor.add(() => {
        throw new Error("bare");
      });
      box.drain();
      assert.equal(warnings.length, 1);
      assert.match(String(warnings[0][0]), /Fluorine warning/);

      warnings.length = 0;
      Reactive.unhandledException = () => {
        throw new Error("handler");
      };
      reactor.add(() => {
        throw new Error("again");
      });
      box.drain();
      assert.equal(warnings.length, 2);
    } finally {
      console.warn = original;
      Reactive.unhandledException = previous;
      box.close();
    }
  });
});

describe("real event loop", () => {
  it("runs a reaction on a microtask and a delay on a timer", async () => {
    const scheduler = new Scheduler("real");
    const reactor = new Reactor(scheduler);
    const reg = new Register(1);
    /** @type {number[]} */
    const seen = [];
    const reaction = reactor.add(() => {
      seen.push(reg.value);
    });
    try {
      assert.deepEqual(seen, []);
      await until(() => seen.length === 1);
      assert.deepEqual(seen, [1]);
      reg.value = 2;
      await until(() => seen.length === 2);
      assert.deepEqual(seen, [1, 2]);

      reaction?.trigger(40);
      await new Promise((resolve) => setTimeout(resolve, 15));
      assert.deepEqual(seen, [1, 2]);
      await new Promise((resolve) => setTimeout(resolve, 80));
      assert.deepEqual(seen, [1, 2, 2]);
    } finally {
      scheduler.shutdown();
      await until(() => scheduler.isFinished);
    }
  });
});

describe("FakeClock", () => {
  it("does not move time until advance is called", () => {
    const clock = new FakeClock(10);
    let fired = 0;
    clock.setTimeout(() => {
      fired++;
    }, 5);
    clock.flush();
    assert.equal(fired, 0);
    clock.advance(4);
    assert.equal(fired, 0);
    clock.advance(1);
    assert.equal(fired, 1);
    assert.equal(clock.time, 15);
    assert.throws(() => clock.advance(-1), Error);
  });
});
