import { describe, it } from "node:test";
import assert from "node:assert/strict";
import {
  ReactiveList,
  ReactiveObject,
  Register,
  unwrap,
} from "../src/index.js";
import { harness } from "../testing/helpers.js";

describe("unwrap", () => {
  it("reads and writes a plain register property as its value", () => {
    const x = new Register(1);
    const obj = unwrap({ x, label: "a" });
    assert.equal(obj.x, 1);
    obj.x = 5;
    assert.equal(obj.x, 5);
    assert.equal(x.value, 5);
    assert.equal(obj.label, "a");
  });

  it("subscribes a reaction on read and reruns it on write", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const obj = unwrap({ x: new Register(1), label: "a" });
      /** @type {number[]} */
      const seen = [];
      reactor.add(() => seen.push(obj.x));
      box.drain();
      assert.deepEqual(seen, [1]);
      obj.x = 2;
      box.drain();
      assert.deepEqual(seen, [1, 2]);
      obj.x = 2;
      box.drain();
      assert.deepEqual(seen, [1, 2]);
    } finally {
      box.close();
    }
  });

  it("does not subscribe a write, and leaves plain fields alone", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const obj = unwrap({ x: new Register(1), label: "a", count: 0 });
      let labelRuns = 0;
      let writeRuns = 0;
      reactor.add(() => {
        labelRuns++;
        obj.label;
        obj.count;
      });
      reactor.add(() => {
        writeRuns++;
        obj.x = 99;
      });
      box.drain();
      assert.equal(labelRuns, 1);
      assert.equal(writeRuns, 1);
      assert.equal(obj.x, 99);

      obj.label = "b";
      obj.count = 1;
      box.drain();
      assert.equal(labelRuns, 1);
      assert.equal(writeRuns, 1);
      assert.equal(obj.label, "b");
      assert.equal(obj.count, 1);
    } finally {
      box.close();
    }
  });

  it("stores a register assigned to a new property and unwraps it afterwards", () => {
    const obj = unwrap(/** @type {{ x?: Register }} */ ({}));
    const x = new Register(3);
    obj.x = x;
    assert.equal(obj.x, 3);
    assert.equal(x.value, 3);
  });

  it("keeps a ReactiveList property as the list", () => {
    const list = new ReactiveList(["a"]);
    const obj = unwrap({ items: list });
    assert.equal(obj.items, list);
    assert.ok(obj.items instanceof ReactiveList);
    obj.items.add("b");
    assert.equal(obj.items.count, 2);
    assert.deepEqual([...obj.items], ["a", "b"]);
  });

  it("throws a TypeError for null, undefined, and primitives", () => {
    for (const bad of [null, undefined, 1, "text", true, 1n, Symbol("s")]) {
      assert.throws(() => unwrap(/** @type {any} */ (bad)), TypeError);
    }
  });
});

class Point extends ReactiveObject {
  /**
   * @param {number} x
   * @param {number} y
   */
  constructor(x, y) {
    super();
    this.x = new Register(x, { name: "x" });
    this.y = new Register(y, { name: "y" });
    this.moves = 0;
    this.items = new ReactiveList();
  }

  /** @param {number} dx */
  moveBy(dx) {
    this.x = this.x + dx;
    this.moves++;
    return this.x;
  }

  sum() {
    return this.x + this.y;
  }
}

describe("ReactiveObject", () => {
  it("stores registers assigned after super() and unwraps them on read", () => {
    const p = new Point(1, 2);
    assert.equal(p.x, 1);
    assert.equal(p.y, 2);
    assert.equal(p.moves, 0);
    p.x = 10;
    p.y = 20;
    assert.equal(p.x, 10);
    assert.equal(p.sum(), 30);
  });

  it("reads and writes through methods, and keeps instanceof", () => {
    const p = new Point(1, 2);
    assert.equal(p.moveBy(4), 5);
    assert.equal(p.x, 5);
    assert.equal(p.moves, 1);
    assert.ok(p instanceof Point);
    assert.ok(p instanceof ReactiveObject);
    assert.equal(p.constructor, Point);
  });

  it("subscribes reactions to reads through the object and methods", () => {
    const box = harness();
    try {
      const reactor = box.reactor();
      const p = new Point(1, 2);
      /** @type {number[]} */
      const seen = [];
      let moveReads = 0;
      reactor.add(() => seen.push(p.sum()));
      reactor.add(() => {
        moveReads++;
        p.moves;
      });
      box.drain();
      assert.deepEqual(seen, [3]);

      p.moveBy(1);
      box.drain();
      assert.deepEqual(seen, [3, 4]);
      assert.equal(moveReads, 1);

      p.y = 2;
      box.drain();
      assert.deepEqual(seen, [3, 4]);

      p.y = 7;
      box.drain();
      assert.deepEqual(seen, [3, 4, 9]);
    } finally {
      box.close();
    }
  });

  it("keeps a ReactiveList field as the list", () => {
    const p = new Point(0, 0);
    assert.ok(p.items instanceof ReactiveList);
    p.items.add("a");
    assert.equal(p.items.count, 1);
    assert.equal(p.items.get(0), "a");
  });

  it("works for a bare ReactiveObject", () => {
    const o = new ReactiveObject();
    assert.ok(o instanceof ReactiveObject);
  });
});
