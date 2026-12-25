import { FakeClock, Reactive, Reactor, Scheduler } from "../src/index.js";

/**
 * @param {string} [name]
 */
export function harness(name = "test") {
  const clock = new FakeClock();
  /** @type {import("../src/index.js").Scheduler[]} */
  const schedulers = [];
  const previousDefault = Scheduler.default;
  const previousHandler = Reactive.unhandledException;
  /** @type {unknown[]} */
  const errors = [];
  Reactive.unhandledException = (error) => errors.push(error);

  return {
    clock,
    errors,
    /** @param {string} [schedulerName] */
    reactor(schedulerName = name) {
      return new Reactor(this.scheduler(schedulerName));
    },
    /**
     * @param {string} [schedulerName]
     */
    scheduler(schedulerName = name) {
      const scheduler = new Scheduler({ name: schedulerName, clock });
      schedulers.push(scheduler);
      return scheduler;
    },
    drain() {
      clock.drain();
    },
    /** @param {number} ms */
    advance(ms) {
      clock.advance(ms);
    },
    close() {
      for (const scheduler of schedulers) {
        if (!scheduler.isFinished) scheduler.shutdown();
      }
      clock.drain();
      Scheduler.default = previousDefault;
      Reactive.unhandledException = previousHandler;
    },
  };
}

/** @param {number} [turns] */
export function nextMacrotask() {
  return new Promise((resolve) => {
    setTimeout(resolve, 0);
  });
}

/**
 * Wait until `predicate` is true, yielding a macrotask between tries.
 * @param {() => boolean} predicate
 * @param {number} [turns]
 */
export async function until(predicate, turns = 30) {
  for (let i = 0; i < turns; i++) {
    if (predicate()) return;
    await nextMacrotask();
  }
  if (!predicate()) throw new Error("condition was not met");
}
