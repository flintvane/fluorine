import { describe, it } from "node:test";
import assert from "node:assert/strict";
import { Reaction, ReactiveException, Reactor, Register } from "../src/index.js";
import { harness } from "../testing/helpers.js";

describe("execute", () => {
  it("runs inline and returns before queued work", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      /** @type {string[]} */
      const order = [];
      let record = false;
      const other = reactor.add(() => {
        if (record) order.push("other");
      });
      const reaction = reactor.add(() => {
        if (record) order.push("inline");
      });
      box.drain();
      record = true;
      other?.trigger();
      reaction?.execute();
      assert.deepEqual(order, ["inline"]);
      box.drain();
      assert.deepEqual(order, ["inline", "other"]);
    } finally {
      box.close();
    }
  });

  it("runs inside a paused reaction and restores the outer pause", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      let innerRuns = 0;
      const inner = reactor.add(() => {
        innerRuns++;
      });
      let before = -1;
      let after = -1;
      /** @type {Reaction | null} */
      let currentAfter = null;
      let recordingAfter = true;
      let done = false;
      const outer = reactor.add(() => {
        if (done) return;
        done = true;
        before = innerRuns;
        Reaction.pause(() => {
          inner?.execute();
          after = innerRuns;
          currentAfter = Reaction.current;
          recordingAfter = Reaction.isRecording;
        });
      });
      box.drain();
      assert.equal(before, 1);
      assert.equal(after, 2);
      assert.equal(currentAfter, outer);
      assert.equal(recordingAfter, false);
      box.drain();
      assert.equal(innerRuns, 2);
    } finally {
      box.close();
    }
  });

  it("refuses to run while another reaction is recording", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      let targetRuns = 0;
      const target = reactor.add(() => {
        targetRuns++;
      });
      /** @type {unknown} */
      let caught = null;
      let after = -1;
      let done = false;
      reactor.add(() => {
        if (done) return;
        done = true;
        try {
          target?.execute();
        } catch (error) {
          caught = error;
        }
        after = targetRuns;
      });
      box.drain();
      assert.equal(targetRuns, 1);
      assert.equal(after, 1);
      assert.ok(caught instanceof ReactiveException);
      assert.equal(box.errors.length, 0);
    } finally {
      box.close();
    }
  });

  it("refuses to run while another scheduler is current", () => {
    const box = harness();
    try {
      const home = box.reactor("home");
      const other = box.reactor("other");
      let runs = 0;
      const reaction = home.add(() => {
        runs++;
      });
      box.drain();
      /** @type {unknown} */
      let caught = null;
      other.add(() => {
        try {
          reaction?.execute();
        } catch (error) {
          caught = error;
        }
      });
      box.drain();
      assert.ok(caught instanceof ReactiveException);
      assert.equal(runs, 1);
    } finally {
      box.close();
    }
  });

  it("does nothing once shutdown has begun", () => {
    const box = harness();
    try {
      const scheduler = box.scheduler();
      const reactor = new Reactor(scheduler);
      let runs = 0;
      const reaction = reactor.add(() => {
        runs++;
      });
      box.drain();
      let finishing = false;
      /** @type {unknown} */
      let caught = "not called";
      let after = -1;
      scheduler.queue(() => {
        scheduler.shutdown();
        finishing = scheduler.isFinishing;
        try {
          reaction?.execute();
          caught = null;
        } catch (error) {
          caught = error;
        }
        after = runs;
      });
      box.drain();
      assert.equal(finishing, true);
      assert.equal(caught, null);
      assert.equal(after, 1);
      assert.equal(box.errors.length, 0);
    } finally {
      box.close();
    }
  });

  it("records reads, logs exceptions, and starts unpaused", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const reg = new Register(0);
      let runs = 0;
      let recording = false;
      let armed = false;
      const reaction = reactor.add(() => {
        runs++;
        if (!armed) return;
        recording = Reaction.isRecording;
        reg.value;
        throw new Error("inline");
      });
      box.drain();
      box.errors.length = 0;
      armed = true;
      assert.doesNotThrow(() => reaction?.execute());
      assert.equal(runs, 2);
      assert.equal(recording, true);
      assert.equal(box.errors.length, 1);
      assert.equal(Reaction.current, null);
      reg.value = 1;
      box.drain();
      assert.equal(runs, 3);
    } finally {
      box.close();
    }
  });

  it("restores the outer reaction after an inner exception", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      let armed = false;
      const inner = reactor.add(() => {
        if (armed) throw new Error("inner");
      });
      box.drain();
      box.errors.length = 0;
      /** @type {Reaction | null} */
      let currentAfter = null;
      let recordingAfter = true;
      /** @type {unknown} */
      let caught = "not called";
      let done = false;
      const outer = reactor.add(() => {
        if (done) return;
        done = true;
        armed = true;
        Reaction.pause(() => {
          try {
            inner?.execute();
            caught = null;
          } catch (error) {
            caught = error;
          }
          currentAfter = Reaction.current;
          recordingAfter = Reaction.isRecording;
        });
      });
      box.drain();
      assert.equal(caught, null);
      assert.equal(currentAfter, outer);
      assert.equal(recordingAfter, false);
      assert.equal(box.errors.length, 1);
    } finally {
      box.close();
    }
  });

  it("merges a nested run of the same reaction into the outer run", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const a = new Register(0);
      const b = new Register(0);
      const c = new Register(0);
      let runs = 0;
      let stage = 0;
      /** @type {import("../src/index.js").Reaction | null} */
      let reaction = null;
      reaction = reactor.add(() => {
        runs++;
        if (stage === 0) {
          c.value;
        } else if (stage === 1) {
          a.value;
          Reaction.pause(() => {
            stage = 2;
            reaction?.execute();
            stage = 1;
          });
        } else if (stage === 2) {
          b.value;
        } else {
          a.value;
          b.value;
        }
      });
      box.drain();
      assert.equal(runs, 1);
      stage = 1;
      reaction?.execute();
      assert.equal(runs, 3);
      stage = 3;
      c.value = 1;
      box.drain();
      assert.equal(runs, 3);
      b.value = 1;
      box.drain();
      assert.equal(runs, 4);
      a.value = 1;
      box.drain();
      assert.equal(runs, 5);
    } finally {
      box.close();
    }
  });

  it("keeps a different inline reaction's reads separate", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const x = new Register(0);
      const y = new Register(0);
      let innerRuns = 0;
      let readY = false;
      const inner = reactor.add(() => {
        innerRuns++;
        if (readY) y.value;
      });
      let outerRuns = 0;
      let nest = false;
      reactor.add(() => {
        outerRuns++;
        x.value;
        if (nest) {
          nest = false;
          Reaction.pause(() => {
            readY = true;
            inner?.execute();
          });
        }
      });
      box.drain();
      assert.equal(outerRuns, 1);
      assert.equal(innerRuns, 1);
      nest = true;
      box.drain();
      assert.equal(outerRuns, 1);
      nest = true;
      x.value = 1;
      box.drain();
      assert.equal(outerRuns, 2);
      assert.equal(innerRuns, 2);
      y.value = 1;
      box.drain();
      assert.equal(innerRuns, 3);
      assert.equal(outerRuns, 2);
    } finally {
      box.close();
    }
  });

  it("runs the lambda once per nested call and queues one run after the outermost", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      let runs = 0;
      let depth = 0;
      /** @type {import("../src/index.js").Reaction | null} */
      let reaction = null;
      reaction = reactor.add(() => {
        runs++;
        if (depth > 0) {
          depth--;
          Reaction.pause(() => reaction?.execute());
          depth++;
        }
      });
      box.drain();
      depth = 2;
      reaction?.execute();
      assert.equal(runs, 4);

      runs = 0;
      let stage = 0;
      let nestedOnce = false;
      /** @type {import("../src/index.js").Reaction | null} */
      let again = null;
      again = reactor.add(() => {
        runs++;
        if (stage === 1 && !nestedOnce) {
          nestedOnce = true;
          Reaction.pause(() => {
            stage = 2;
            again?.execute();
            stage = 1;
          });
          stage = 0;
        } else if (stage === 2) {
          again?.trigger();
        }
      });
      box.drain();
      assert.equal(runs, 1);
      stage = 1;
      again?.execute();
      assert.equal(runs, 3);
      box.drain();
      assert.equal(runs, 4);
      box.drain();
      assert.equal(runs, 4);
    } finally {
      box.close();
    }
  });

  it("replaces a waiting run, then a later trigger queues one new run", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      let runs = 0;
      const reaction = reactor.add(() => {
        runs++;
      });
      box.drain();
      reaction?.trigger();
      reaction?.execute();
      assert.equal(runs, 2);
      box.drain();
      assert.equal(runs, 2);
      reaction?.execute();
      reaction?.trigger();
      reaction?.trigger();
      assert.equal(runs, 3);
      box.drain();
      assert.equal(runs, 4);
    } finally {
      box.close();
    }
  });

  it("runs nothing when the reaction is disposed", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      let runs = 0;
      const reaction = reactor.add(() => {
        runs++;
      });
      box.drain();
      reaction?.dispose();
      box.drain();
      assert.doesNotThrow(() => reaction?.execute());
      box.drain();
      assert.equal(runs, 1);
      assert.equal(box.errors.length, 0);
    } finally {
      box.close();
    }
  });
});
