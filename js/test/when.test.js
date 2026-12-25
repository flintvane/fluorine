import { describe, it } from "node:test";
import assert from "node:assert/strict";
import { Reaction, Reactor, Register, Scheduler } from "../src/index.js";
import { harness } from "../testing/helpers.js";

describe("reactor.when", () => {
  it("runs the action once when the predicate is already true, but not inline", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const ready = new Register(true);
      let checks = 0;
      let fired = 0;
      const result = reactor.when(() => {
        checks++;
        return ready.value;
      }, () => {
        fired++;
      });
      assert.equal(result, undefined);
      assert.equal(checks, 0);
      assert.equal(fired, 0);
      box.drain();
      assert.equal(checks, 1);
      assert.equal(fired, 1);
      assert.equal(reactor._reactions.size, 0);

      ready.value = false;
      ready.value = true;
      box.drain();
      assert.equal(checks, 1);
      assert.equal(fired, 1);
    } finally {
      box.close();
    }
  });

  it("waits until a later write makes the predicate true", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const count = new Register(0);
      let fired = 0;
      reactor.when(() => count.value >= 3, () => {
        fired++;
      });
      box.drain();
      assert.equal(fired, 0);

      count.value = 1;
      box.drain();
      assert.equal(fired, 0);

      count.value = 2;
      box.drain();
      assert.equal(fired, 0);

      count.value = 3;
      box.drain();
      assert.equal(fired, 1);
    } finally {
      box.close();
    }
  });

  it("checks a predicate over several registers and ignores changes that leave it false", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const x = new Register(0);
      const y = new Register(0);
      const enabled = new Register(false);
      let checks = 0;
      let fired = 0;
      reactor.when(() => {
        checks++;
        const sum = x.value + y.value;
        const on = enabled.value;
        return on && sum > 10;
      }, () => {
        fired++;
      });
      box.drain();
      assert.equal(checks, 1);

      x.value = 6;
      box.drain();
      y.value = 6;
      box.drain();
      assert.equal(fired, 0);
      assert.equal(checks, 3);

      enabled.value = true;
      box.drain();
      assert.equal(fired, 1);
      assert.equal(checks, 4);
    } finally {
      box.close();
    }
  });

  it("does not subscribe to a register the predicate stopped reading", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const useA = new Register(true);
      const a = new Register(0);
      const b = new Register(0);
      let checks = 0;
      let fired = 0;
      reactor.when(() => {
        checks++;
        return useA.value ? a.value > 5 : b.value > 5;
      }, () => {
        fired++;
      });
      box.drain();
      useA.value = false;
      box.drain();
      assert.equal(checks, 2);

      a.value = 9;
      box.drain();
      assert.equal(checks, 2);
      assert.equal(fired, 0);

      b.value = 9;
      box.drain();
      assert.equal(fired, 1);
    } finally {
      box.close();
    }
  });

  it("fires only once and drops its reaction, so later writes do not check again", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const count = new Register(0);
      let checks = 0;
      let fired = 0;
      reactor.when(() => {
        checks++;
        return count.value > 0;
      }, () => {
        fired++;
      });
      box.drain();
      assert.equal(reactor._reactions.size, 1);

      count.value = 1;
      box.drain();
      assert.equal(fired, 1);
      assert.equal(checks, 2);
      assert.equal(reactor._reactions.size, 0);

      for (const v of [2, 0, 3, 0, 4]) {
        count.value = v;
        box.drain();
      }
      assert.equal(fired, 1);
      assert.equal(checks, 2);
    } finally {
      box.close();
    }
  });

  it("does not run again when the action writes a register the predicate read", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const count = new Register(0);
      let fired = 0;
      reactor.when(() => count.value >= 1, () => {
        fired++;
        count.value = count.value + 1;
      });
      box.drain();
      count.value = 1;
      box.drain();
      box.drain();
      assert.equal(fired, 1);
      assert.equal(count.value, 2);
    } finally {
      box.close();
    }
  });

  it("runs the action paused, so registers it reads do not become dependencies", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const ready = new Register(true);
      const other = new Register(0);
      let recordingDuringAction = null;
      reactor.when(() => ready.value, () => {
        recordingDuringAction = Reaction.isRecording;
        other.value;
      });
      box.drain();
      assert.equal(recordingDuringAction, false);
      assert.equal(Reaction.isRecording, false);
    } finally {
      box.close();
    }
  });

  it("treats a truthy predicate result as true", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const name = new Register("");
      let fired = 0;
      reactor.when(() => name.value, () => {
        fired++;
      });
      box.drain();
      assert.equal(fired, 0);
      name.value = "Ada";
      box.drain();
      assert.equal(fired, 1);
    } finally {
      box.close();
    }
  });

  it("accepts a null action and still discards the waiting reaction", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const ready = new Register(false);
      let checks = 0;
      reactor.when(() => {
        checks++;
        return ready.value;
      }, null);
      box.drain();
      ready.value = true;
      box.drain();
      assert.equal(checks, 2);
      assert.equal(reactor._reactions.size, 0);
      assert.equal(box.errors.length, 0);
      ready.value = false;
      box.drain();
      assert.equal(checks, 2);
    } finally {
      box.close();
    }
  });

  it("is cancelled by disposing the reactor before the condition holds", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const ready = new Register(false);
      let fired = 0;
      reactor.when(() => ready.value, () => {
        fired++;
      });
      box.drain();
      reactor.dispose();
      ready.value = true;
      box.drain();
      assert.equal(fired, 0);
    } finally {
      box.close();
    }
  });

  it("is cancelled by clearing the reactor, and by disposal before the first check", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const ready = new Register(false);
      let fired = 0;
      reactor.when(() => ready.value, () => {
        fired++;
      });
      box.drain();
      reactor.clear();
      assert.equal(reactor._reactions.size, 0);
      ready.value = true;
      box.drain();
      assert.equal(fired, 0);

      const early = box.reactor();
      const soon = new Register(true);
      early.when(() => soon.value, () => {
        fired++;
      });
      early.dispose();
      box.drain();
      assert.equal(fired, 0);
    } finally {
      box.close();
    }
  });

  it("creates nothing on a disposed reactor", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      reactor.dispose();
      let checks = 0;
      reactor.when(() => {
        checks++;
        return true;
      }, () => {});
      box.drain();
      assert.equal(checks, 0);
    } finally {
      box.close();
    }
  });

  it("reports an exception from the predicate and keeps waiting", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const count = new Register(0);
      let fired = 0;
      reactor.when(() => {
        const v = count.value;
        if (v === 1) throw new Error("predicate failed");
        return v >= 2;
      }, () => {
        fired++;
      });
      box.drain();

      count.value = 1;
      box.drain();
      assert.equal(box.errors.length, 1);
      assert.equal(box.errors[0].message, "predicate failed");
      assert.equal(fired, 0);
      assert.equal(reactor._reactions.size, 1);

      count.value = 2;
      box.drain();
      assert.equal(fired, 1);
      assert.equal(reactor._reactions.size, 0);
    } finally {
      box.close();
    }
  });

  it("reports an exception from the action, which has already been discarded", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const ready = new Register(false);
      let calls = 0;
      reactor.when(() => ready.value, () => {
        calls++;
        throw new Error("action failed");
      });
      box.drain();
      ready.value = true;
      box.drain();
      assert.equal(calls, 1);
      assert.equal(box.errors.length, 1);
      assert.equal(box.errors[0].message, "action failed");
      assert.equal(reactor._reactions.size, 0);

      ready.value = false;
      ready.value = true;
      box.drain();
      assert.equal(calls, 1);
    } finally {
      box.close();
    }
  });

  it("runs on the reactor's explicit scheduler, not on another one", () => {
    const box = harness();
    try {
      const worker = box.scheduler("worker");
      const other = box.scheduler("other");
      Scheduler.default = other;
      const reactor = new Reactor(worker);
      assert.equal(reactor.scheduler, worker);
      const ready = new Register(false);
      /** @type {Scheduler[]} */
      const ranOn = [];
      reactor.when(() => ready.value, () => {
        ranOn.push(Scheduler.current);
      });
      box.drain();
      ready.value = true;
      box.drain();
      assert.deepEqual(ranOn, [worker]);
    } finally {
      box.close();
    }
  });

  it("uses the default scheduler when the reactor is created without one", () => {
    const box = harness();
    try {
      const fallback = box.scheduler("fallback");
      Scheduler.default = fallback;
      const reactor = new Reactor();
      assert.equal(reactor.scheduler, fallback);
      const ready = new Register(true);
      let fired = 0;
      let ranOn = null;
      reactor.when(() => ready.value, () => {
        fired++;
        ranOn = Scheduler.current;
      });
      assert.equal(fired, 0);
      box.drain();
      assert.equal(fired, 1);
      assert.equal(ranOn, fallback);
    } finally {
      box.close();
    }
  });

  it("uses the ambient scheduler when the reactor is created during its turn", () => {
    const box = harness();
    try {
      const fallback = box.scheduler("fallback");
      const ambientScheduler = box.scheduler("ambient");
      Scheduler.default = fallback;
      const ready = new Register(false);
      let fired = 0;
      let ranOn = null;
      /** @type {Reactor | null} */
      let reactor = null;
      ambientScheduler.queue(() => {
        reactor = new Reactor();
        reactor.when(() => ready.value, () => {
          fired++;
          ranOn = Scheduler.current;
        });
      });
      box.drain();
      assert.equal(reactor.scheduler, ambientScheduler);
      ready.value = true;
      box.drain();
      assert.equal(fired, 1);
      assert.equal(ranOn, ambientScheduler);
    } finally {
      box.close();
    }
  });
});
