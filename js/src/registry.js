/** Schedulers that have not finished shutting down. */
const schedulers = new Set();

/** @param {import("./scheduler.js").Scheduler} scheduler */
export function registerScheduler(scheduler) {
  schedulers.add(scheduler);
}

/** @param {import("./scheduler.js").Scheduler} scheduler */
export function unregisterScheduler(scheduler) {
  schedulers.delete(scheduler);
}

export function snapshotSchedulers() {
  return [...schedulers];
}
