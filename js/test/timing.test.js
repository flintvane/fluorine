import { describe, it } from "node:test";
import assert from "node:assert/strict";
import { Reaction, ReactiveException, Register } from "../src/index.js";
import { harness } from "../testing/helpers.js";

describe("timed runs", () => {
  it("runs a delayed trigger at the earliest requested time", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      let runs = 0;
      const reaction = reactor.add(() => {
        runs++;
      });
      box.drain();
      reaction?.trigger(5000);
      reaction?.trigger(800);
      reaction?.trigger(8000);
      box.advance(799);
      assert.equal(runs, 1);
      box.advance(1);
      assert.equal(runs, 2);
      box.advance(10000);
      assert.equal(runs, 2);
    } finally {
      box.close();
    }
  });

  it("moves a future start to now when an ordinary trigger or a write arrives", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const reg = new Register(0);
      let runs = 0;
      const reaction = reactor.add(() => {
        runs++;
        reg.value;
      });
      box.drain();
      reaction?.trigger(5000);
      reaction?.trigger();
      box.drain();
      assert.equal(runs, 2);

      reaction?.trigger(5000);
      reg.value = 1;
      box.drain();
      assert.equal(runs, 3);
      box.advance(5000);
      assert.equal(runs, 3);
    } finally {
      box.close();
    }
  });

  it("holds a queued reaction until the later suspension", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      let runs = 0;
      const reaction = reactor.add(() => {
        runs++;
      });
      box.drain();
      reaction?.suspend(800);
      reaction?.suspend(100);
      reaction?.trigger();
      box.advance(799);
      assert.equal(runs, 1);
      box.advance(1);
      assert.equal(runs, 2);
      box.advance(1000);
      assert.equal(runs, 2);
    } finally {
      box.close();
    }
  });

  it("does not run a reaction that is only suspended", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      let runs = 0;
      const reaction = reactor.add(() => {
        runs++;
      });
      box.drain();
      reaction?.suspend(200);
      box.advance(500);
      assert.equal(runs, 1);
      reaction?.trigger();
      box.drain();
      assert.equal(runs, 2);
    } finally {
      box.close();
    }
  });

  it("lets a run schedule its own next time, and a hold remembers a trigger", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const reg = new Register(0);
      let after = 0;
      let held = 0;
      reactor.add(() => {
        after++;
        if (after === 1) Reaction.runAfter(300);
      });
      reactor.add(() => {
        held++;
        reg.value;
        Reaction.runNotBefore(500);
      });
      box.drain();
      assert.equal(after, 1);
      assert.equal(held, 1);
      box.advance(299);
      assert.equal(after, 1);
      box.advance(1);
      assert.equal(after, 2);
      reg.value = 1;
      box.advance(199);
      assert.equal(held, 1);
      box.advance(1);
      assert.equal(held, 2);
    } finally {
      box.close();
    }
  });

  it("runs at the later of a future start and a suspension", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      let runs = 0;
      reactor.add(() => {
        runs++;
        if (runs === 1) {
          Reaction.runAfter(1000);
          Reaction.runNotBefore(500);
        }
      });
      box.drain();
      box.advance(499);
      assert.equal(runs, 1);
      box.advance(1);
      assert.equal(runs, 1);
      box.advance(500);
      assert.equal(runs, 2);
    } finally {
      box.close();
    }
  });

  it("clears a suspension when the reaction is disposed", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const reg = new Register(0);
      let runs = 0;
      const reaction = reactor.add(() => {
        runs++;
        reg.value;
      });
      box.drain();
      reaction?.suspend(10000);
      reaction?.dispose();
      box.drain();
      reg.value = 1;
      box.drain();
      assert.equal(runs, 1);
    } finally {
      box.close();
    }
  });

  it("waits to run a delayed action and drops it when shutdown begins", () => {
    const box = harness();
    try {
      const scheduler = box.scheduler();
      const reactor = box.reactor();
      let a = 0;
      let b = 0;
      let dropped = 0;
      scheduler.queue(800, () => {
        a = 1;
      });
      reactor.queue(800, () => {
        b = 1;
      });
      box.advance(799);
      assert.equal(a, 0);
      assert.equal(b, 0);
      box.advance(1);
      assert.equal(a, 1);
      assert.equal(b, 1);

      scheduler.queue(5000, () => {
        dropped++;
      });
      scheduler.shutdown();
      box.advance(10000);
      assert.equal(dropped, 0);
      assert.equal(scheduler.isFinished, true);
    } finally {
      box.close();
    }
  });

  it("rejects a negative delay", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const reaction = reactor.add(() => {});
      box.drain();
      assert.throws(() => reaction?.trigger(-1), ReactiveException);
      assert.throws(() => reactor.queue(Number.NaN, () => {}), ReactiveException);
    } finally {
      box.close();
    }
  });
});
