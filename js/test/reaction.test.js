import { describe, it } from "node:test";
import assert from "node:assert/strict";
import { Reaction, Reactor, Register } from "../src/index.js";
import { harness } from "../testing/helpers.js";

describe("dependency recording", () => {
  it("follows the full-name example, including a branch that drops a dependency", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const first = new Register("Ada");
      const last = new Register("Lovelace");
      /** @type {string[]} */
      const shown = [];
      reactor.add(() => {
        shown.push(first.value === "" ? "Must have a first name" : `${first.value} ${last.value}`);
      });
      assert.deepEqual(shown, []);
      box.drain();
      assert.deepEqual(shown, ["Ada Lovelace"]);

      last.value = "Byron";
      first.value = "Augusta";
      box.drain();
      assert.deepEqual(shown, ["Ada Lovelace", "Augusta Byron"]);

      first.value = "Augusta";
      box.drain();
      assert.deepEqual(shown, ["Ada Lovelace", "Augusta Byron"]);

      first.value = "";
      box.drain();
      assert.deepEqual(shown, ["Ada Lovelace", "Augusta Byron", "Must have a first name"]);

      last.value = "King";
      box.drain();
      assert.deepEqual(shown, ["Ada Lovelace", "Augusta Byron", "Must have a first name"]);

      first.value = "Ada";
      box.drain();
      assert.deepEqual(shown, [
        "Ada Lovelace",
        "Augusta Byron",
        "Must have a first name",
        "Ada King",
      ]);
    } finally {
      box.close();
    }
  });

  it("keeps a subscription when the register is read both normally and paused", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const reg = new Register(0);
      let runs = 0;
      reactor.add(() => {
        runs++;
        reg.value;
        Reaction.pause(() => reg.value);
      });
      box.drain();
      reg.value = 1;
      box.drain();
      assert.equal(runs, 2);
    } finally {
      box.close();
    }
  });

  it("drops a register that is read only inside pause", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const kept = new Register(0);
      const dropped = new Register(0);
      let runs = 0;
      let phase = "both";
      reactor.add(() => {
        runs++;
        if (phase === "both") {
          kept.value;
          dropped.value;
        } else {
          kept.value;
          Reaction.pause(() => dropped.value);
        }
      });
      box.drain();
      phase = "pause";
      kept.value = 1;
      box.drain();
      assert.equal(runs, 2);
      dropped.value = 1;
      box.drain();
      assert.equal(runs, 2);
      kept.value = 2;
      box.drain();
      assert.equal(runs, 3);
    } finally {
      box.close();
    }
  });

  it("sees its own write at once and queues one later run", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const reg = new Register(0);
      /** @type {number[]} */
      const seen = [];
      reactor.add(() => {
        if (reg.value === 0) reg.value = 4;
        seen.push(reg.value);
      });
      box.drain();
      assert.deepEqual(seen, [4, 4]);
    } finally {
      box.close();
    }
  });

  it("coalesces triggers that arrive before the run and keeps the first queue position", () => {
    const box = harness();
    try {
      const scheduler = box.scheduler();
      const reactor = new Reactor(scheduler);
      /** @type {string[]} */
      const order = [];
      let record = false;
      const first = reactor.add(() => {
        if (record) order.push("r1");
      });
      const second = reactor.add(() => {
        if (record) order.push("r2");
      });
      box.drain();
      record = true;
      scheduler.queue(() => order.push("a1"));
      first?.trigger();
      reactor.queue(() => order.push("a2"));
      second?.trigger();
      scheduler.queue(() => order.push("a3"));
      first?.trigger();
      box.drain();
      assert.deepEqual(order, ["a1", "r1", "a2", "r2", "a3"]);
    } finally {
      box.close();
    }
  });

  it("sends a self-trigger to the end of the queue", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const reg = new Register(0);
      /** @type {string[]} */
      const order = [];
      let go = false;
      const second = reactor.add(() => {
        if (go) order.push("r2");
      });
      const third = reactor.add(() => {
        if (go) order.push("r3");
      });
      const first = reactor.add(() => {
        const value = reg.value;
        if (!go) return;
        order.push("r1");
        if (value === 0) {
          second?.trigger();
          third?.trigger();
        }
        if (value < 3) reg.value = value + 1;
      });
      box.drain();
      go = true;
      first?.trigger();
      box.drain();
      assert.deepEqual(order, ["r1", "r2", "r3", "r1", "r1", "r1"]);
    } finally {
      box.close();
    }
  });

  it("sees several writes from one reaction together", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const a = new Register(0);
      const b = new Register(0);
      /** @type {Array<[number, number]>} */
      const seen = [];
      let write = false;
      const writer = reactor.add(() => {
        if (!write) return;
        a.value = 1;
        b.value = 2;
      });
      reactor.add(() => {
        seen.push([a.value, b.value]);
      });
      box.drain();
      seen.length = 0;
      write = true;
      writer?.trigger();
      box.drain();
      assert.deepEqual(seen, [[1, 2]]);
    } finally {
      box.close();
    }
  });
});

describe("pause", () => {
  it("reports current and recording around a pause", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      /** @type {Reaction | null} */
      let seen = null;
      let before = false;
      let paused = true;
      let after = false;
      const created = reactor.add(() => {
        before = Reaction.isRecording;
        seen = Reaction.pause(() => {
          paused = Reaction.isRecording;
          return Reaction.current;
        });
        after = Reaction.isRecording;
      });
      box.drain();
      assert.equal(seen, created);
      assert.equal(before, true);
      assert.equal(paused, false);
      assert.equal(after, true);
      assert.equal(Reaction.current, null);
      assert.equal(Reaction.isRecording, false);
    } finally {
      box.close();
    }
  });

  it("resumes after a scope is disposed and ignores a second dispose", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const reg = new Register(0);
      let runs = 0;
      let recordingAfter = false;
      let stayedPaused = false;
      reactor.add(() => {
        runs++;
        const scope = Reaction.pause();
        reg.value;
        scope.dispose();
        scope.dispose();
        recordingAfter = Reaction.isRecording;
        const inner = Reaction.pause();
        scope.dispose();
        stayedPaused = !Reaction.isRecording;
        inner.dispose();
      });
      box.drain();
      assert.equal(recordingAfter, true);
      assert.equal(stayedPaused, true);
      reg.value = 1;
      box.drain();
      assert.equal(runs, 1);
    } finally {
      box.close();
    }
  });

  it("returns a paused read and restores recording when the function throws", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const tracked = new Register(0);
      const hidden = new Register(1);
      let runs = 0;
      let peeked = 0;
      reactor.add(() => {
        runs++;
        peeked = Reaction.pause(() => hidden.value);
        try {
          Reaction.pause(() => {
            throw new Error("x");
          });
        } catch (error) {
          assert.equal(error.message, "x");
        }
        tracked.value;
      });
      box.drain();
      assert.equal(peeked, 1);
      assert.equal(box.errors.length, 0);
      hidden.value = 5;
      box.drain();
      assert.equal(runs, 1);
      tracked.value = 1;
      box.drain();
      assert.equal(runs, 2);
    } finally {
      box.close();
    }
  });

  it("nests pauses and ends an undisposed pause with the run", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const inner = new Register(0);
      const outer = new Register(0);
      let runs = 0;
      const reaction = reactor.add(() => {
        runs++;
        if (runs === 1) {
          Reaction.pause(() => {
            Reaction.pause(() => {});
            inner.value;
          });
          outer.value;
          return;
        }
        if (runs === 2) Reaction.pause();
        else outer.value;
      });
      box.drain();
      inner.value = 1;
      box.drain();
      assert.equal(runs, 1);
      outer.value = 1;
      box.drain();
      assert.equal(runs, 2);
      reaction?.trigger();
      box.drain();
      assert.equal(runs, 3);
      outer.value = 2;
      box.drain();
      assert.equal(runs, 4);

      let laterRecording = false;
      reactor.add(() => {
        laterRecording = Reaction.isRecording;
      });
      box.drain();
      assert.equal(laterRecording, true);
    } finally {
      box.close();
    }
  });

  it("does nothing outside a reaction", () => {
    const box = harness();
    try {
      const scope = Reaction.pause();
      scope.dispose();
      scope.dispose();
      assert.equal(Reaction.pause(() => 7), 7);
      assert.equal(Reaction.isRecording, false);
      Reaction.runAfter(10);
      Reaction.runNotBefore(10);
      assert.equal(box.errors.length, 0);
    } finally {
      box.close();
    }
  });

  it("still triggers writes made while paused", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const reg = new Register(0);
      let runs = 0;
      reactor.add(() => {
        runs++;
        const value = reg.value;
        Reaction.pause(() => {
          if (value === 0) reg.value = 1;
        });
      });
      box.drain();
      assert.equal(reg.value, 1);
      assert.equal(runs, 2);
    } finally {
      box.close();
    }
  });
});

describe("disposal and errors", () => {
  it("treats a null lambda as empty and ignores null actions", () => {
    const box = harness();
    try {
      const scheduler = box.scheduler();
      const reactor = new Reactor(scheduler);
      const reaction = reactor.add(null);
      scheduler.queue(null);
      scheduler.queue(10, null);
      reactor.queue(null);
      box.drain();
      assert.equal(reaction?.executionCount, 1);
      assert.equal(box.errors.length, 0);
    } finally {
      box.close();
    }
  });

  it("detaches a disposed reaction, including a run that was already queued", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const a = new Register(0);
      const b = new Register(0);
      let runs = 0;
      const reaction = reactor.add(() => {
        runs++;
        a.value;
        b.value;
      });
      box.drain();
      reaction?.trigger();
      reaction?.dispose();
      reaction?.dispose();
      reaction?.trigger();
      reaction?.trigger(50);
      reaction?.suspend(50);
      box.drain();
      box.advance(100);
      assert.equal(runs, 1);
      a.value = 1;
      b.value = 1;
      box.drain();
      assert.equal(runs, 1);
      assert.equal(reaction?.disposed, true);
    } finally {
      box.close();
    }
  });

  it("finishes a run that disposes itself and ignores reads after that", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const a = new Register(0);
      const b = new Register(0);
      let runs = 0;
      /** @type {import("../src/index.js").Reaction | null} */
      let self = null;
      self = reactor.add(() => {
        a.value;
        self?.dispose();
        b.value;
        runs++;
      });
      box.drain();
      assert.equal(runs, 1);
      a.value = 1;
      b.value = 1;
      box.drain();
      assert.equal(runs, 1);
    } finally {
      box.close();
    }
  });

  it("keeps registers read before an exception and keeps the loop going", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const a = new Register(0);
      const b = new Register(0);
      let fail = true;
      let runs = 0;
      let other = 0;
      reactor.add(() => {
        runs++;
        a.value;
        if (fail) throw new Error("boom");
        b.value;
      });
      reactor.add(() => {
        other++;
      });
      box.drain();
      assert.equal(runs, 1);
      assert.equal(other, 1);
      assert.equal(box.errors.length, 1);
      assert.equal(box.errors[0].message, "boom");
      b.value = 1;
      box.drain();
      assert.equal(runs, 1);
      a.value = 1;
      box.drain();
      assert.equal(runs, 2);
      fail = false;
      a.value = 2;
      box.drain();
      b.value = 2;
      box.drain();
      assert.equal(runs, 4);
    } finally {
      box.close();
    }
  });

  it("logs a rejected promise returned by a lambda", async () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      reactor.add(() => Promise.reject(new Error("later")));
      box.drain();
      await new Promise((resolve) => setTimeout(resolve, 0));
      assert.equal(box.errors.length, 1);
      assert.equal(box.errors[0].message, "later");
    } finally {
      box.close();
    }
  });

  it("logs a queued action and continues with the next item", () => {
    const box = harness();
    try {
      const scheduler = box.scheduler();
      let ran = false;
      scheduler.queue(() => {
        throw new Error("action");
      });
      scheduler.queue(() => {
        ran = true;
      });
      box.drain();
      assert.equal(ran, true);
      assert.equal(box.errors[0].message, "action");
    } finally {
      box.close();
    }
  });

  it("disposes every reaction on clear and on reactor dispose", () => {
    const box = harness();
    try {
      const scheduler = box.scheduler();
      const reactor = new Reactor(scheduler);
      const reg = new Register(0);
      let first = 0;
      let second = 0;
      reactor.add(() => {
        first++;
        reg.value;
      });
      box.drain();
      reactor.clear();
      reg.value = 1;
      box.drain();
      assert.equal(first, 1);
      reactor.add(() => {
        second++;
        reg.value;
      });
      box.drain();
      reactor.dispose();
      reactor.dispose();
      reg.value = 2;
      box.drain();
      assert.equal(second, 1);
      assert.equal(reactor.add(() => {}), null);
      assert.equal(reactor.disposed, true);
    } finally {
      box.close();
    }
  });
});
