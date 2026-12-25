import { describe, it } from "node:test";
import assert from "node:assert/strict";
import { Register } from "../src/index.js";
import { harness } from "../testing/helpers.js";

describe("derived values and ordinary calls", () => {
  it("updates a computed register only when the result changes", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const source = new Register(2);
      const dest = new Register(0);
      let computedRuns = 0;
      let downstream = 0;
      const reaction = reactor.computed(dest, () => {
        computedRuns++;
        return Math.floor(source.value / 2);
      });
      reactor.add(() => {
        downstream++;
        dest.value;
      });
      box.drain();
      assert.equal(dest.value, 1);
      assert.equal(computedRuns, 1);
      assert.equal(downstream, 1);

      source.value = 3;
      box.drain();
      assert.equal(dest.value, 1);
      assert.equal(computedRuns, 2);
      assert.equal(downstream, 1);

      source.value = 4;
      box.drain();
      assert.equal(dest.value, 2);
      assert.equal(downstream, 2);

      reaction?.dispose();
      source.value = 10;
      box.drain();
      assert.equal(dest.value, 2);
      assert.equal(computedRuns, 3);
    } finally {
      box.close();
    }
  });

  it("disposes a replaced computed value after the write", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const source = new Register(1);
      /** @type {{ id: number, disposed: boolean, dispose(): void }} */
      const first = { id: 1, disposed: false, dispose() { this.disposed = true; } };
      const dest = new Register(first);
      /** @type {Array<{ id: number, disposed: boolean }>} */
      const seen = [];
      reactor.add(() => {
        const value = dest.value;
        seen.push({ id: value.id, disposed: value.disposed });
      });
      reactor.computed(dest, () => {
        const id = source.value;
        return { id, disposed: false, dispose() { this.disposed = true; } };
      }, true);
      box.drain();
      assert.equal(first.disposed, true);
      assert.equal(seen.at(-1)?.id, 1);
      assert.equal(seen.at(-1)?.disposed, false);
      source.value = 1;
      box.drain();
      assert.equal(dest.value.id, 1);
    } finally {
      box.close();
    }
  });

  it("leaves the computed register unchanged when the function throws", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const source = new Register(1);
      const dest = new Register(5);
      let fail = true;
      reactor.computed(dest, () => {
        const value = source.value;
        if (fail) throw new Error("compute");
        return value * 2;
      });
      box.drain();
      assert.equal(dest.value, 5);
      assert.equal(box.errors.length, 1);
      fail = false;
      source.value = 3;
      box.drain();
      assert.equal(dest.value, 6);
    } finally {
      box.close();
    }
  });

  it("records nothing when the same function is called outside a reaction", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const reg = new Register(0);
      let runs = 0;
      const read = () => {
        runs++;
        return reg.value;
      };
      assert.equal(read(), 0);
      reactor.add(read);
      box.drain();
      assert.equal(runs, 2);
      reg.value = 1;
      box.drain();
      assert.equal(runs, 3);
    } finally {
      box.close();
    }
  });

  it("queues a reaction created by another reaction", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      let created = 0;
      reactor.add(() => {
        if (created > 0) return;
        created++;
        reactor.add(() => {
          created++;
        });
      });
      box.drain();
      assert.equal(created, 2);
      box.drain();
      assert.equal(created, 2);
    } finally {
      box.close();
    }
  });

  it("attributes a read inside equals to the running reaction", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const other = new Register(0);
      const reg = new Register(0, {
        equals: (next, prev) => {
          other.value;
          return Object.is(next, prev);
        },
      });
      let runs = 0;
      reactor.add(() => {
        runs++;
        if (runs === 1) reg.value = 1;
      });
      box.drain();
      assert.equal(runs, 1);
      other.value = 1;
      box.drain();
      assert.equal(runs, 2);
    } finally {
      box.close();
    }
  });
});

describe("manual trigger", () => {
  it("queues every reader without changing the value", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const reg = new Register(1, { name: "shadow" });
      /** @type {number[]} */
      const seen = [];
      reactor.add(() => {
        reg.recordRead();
        seen.push(reg.value);
      });
      box.drain();
      reg.triggerReactions();
      box.drain();
      assert.deepEqual(seen, [1, 1]);
      assert.equal(reg.name, "shadow");
    } finally {
      box.close();
    }
  });

  it("does not subscribe during a trigger", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const reg = new Register(0);
      let runs = 0;
      reactor.add(() => {
        runs++;
      });
      box.drain();
      reg.triggerReactions();
      box.drain();
      assert.equal(runs, 1);
    } finally {
      box.close();
    }
  });
});
