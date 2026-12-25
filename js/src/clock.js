/**
 * Monotonic milliseconds. `performance.now()` where the host has it.
 * @returns {number}
 */
export function realNow() {
  if (typeof performance !== "undefined" && typeof performance.now === "function") {
    return performance.now();
  }
  return Date.now();
}

/**
 * The host event loop: microtasks for work that is already due, timers for delays.
 */
export const realClock = {
  now: realNow,
  queueMicrotask(fn) {
    queueMicrotask(fn);
  },
  setTimeout(fn, ms) {
    return setTimeout(fn, ms);
  },
  clearTimeout(id) {
    clearTimeout(id);
  },
};

/**
 * A clock whose time moves only when tests say so.
 * `flush` runs queued microtasks. `drain` also fires timers that are already due,
 * including zero-delay timers. `advance` moves time forward and runs what comes due.
 */
export class FakeClock {
  /**
   * @param {number} [start]
   */
  constructor(start = 0) {
    this._time = start;
    /** @type {Array<() => void>} */
    this._micro = [];
    /** @type {Array<{ id: number, due: number, fn: () => void, cancelled: boolean }>} */
    this._timers = [];
    this._nextId = 1;
  }

  /** @returns {number} */
  now() {
    return this._time;
  }

  /** @returns {number} */
  get time() {
    return this._time;
  }

  /** @param {() => void} fn */
  queueMicrotask(fn) {
    this._micro.push(fn);
  }

  /**
   * @param {() => void} fn
   * @param {number} ms
   * @returns {number}
   */
  setTimeout(fn, ms) {
    const delay = ms < 0 ? 0 : ms;
    const id = this._nextId++;
    this._timers.push({
      id,
      due: this._time + delay,
      fn,
      cancelled: false,
    });
    return id;
  }

  /** @param {number} id */
  clearTimeout(id) {
    for (const timer of this._timers) {
      if (timer.id === id) {
        timer.cancelled = true;
        return;
      }
    }
  }

  /** Run queued microtasks, including microtasks they queue. Does not fire timers. */
  flush() {
    let steps = 0;
    while (this._micro.length > 0) {
      if (++steps > 100000) {
        throw new Error("FakeClock microtasks did not settle");
      }
      const fn = this._micro.shift();
      fn();
    }
  }

  /**
   * Run every microtask and every timer whose due time is at or before now.
   * Zero-delay timers count as due.
   */
  drain() {
    this._settle(this._time);
    this._compact();
  }

  /**
   * Move time forward by `ms` milliseconds and run everything that comes due,
   * in due order, flushing microtasks after each timer.
   * @param {number} ms
   */
  advance(ms) {
    if (typeof ms !== "number" || !Number.isFinite(ms) || ms < 0) {
      throw new Error("advance expects a non-negative finite number of milliseconds");
    }
    const target = this._time + ms;
    this._settle(target);
    this._time = target;
    this._compact();
  }

  /**
   * @param {number} limit
   */
  _settle(limit) {
    let steps = 0;
    while (true) {
      if (++steps > 100000) {
        throw new Error("FakeClock did not settle (possible reaction cycle)");
      }
      if (this._micro.length > 0) {
        const fn = this._micro.shift();
        fn();
        continue;
      }
      const timer = this._takeDue(limit);
      if (timer == null) return;
      if (timer.due > this._time) this._time = timer.due;
      timer.fn();
    }
  }

  /**
   * @param {number} limit
   */
  _takeDue(limit) {
    let bestIndex = -1;
    /** @type {{ id: number, due: number, fn: () => void, cancelled: boolean } | null} */
    let best = null;
    for (let i = 0; i < this._timers.length; i++) {
      const timer = this._timers[i];
      if (timer.cancelled || timer.due > limit) continue;
      if (best == null || timer.due < best.due || (timer.due === best.due && timer.id < best.id)) {
        best = timer;
        bestIndex = i;
      }
    }
    if (best == null) return null;
    this._timers.splice(bestIndex, 1);
    return best;
  }

  _compact() {
    if (this._timers.some((timer) => timer.cancelled)) {
      this._timers = this._timers.filter((timer) => !timer.cancelled);
    }
  }
}
