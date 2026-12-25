import { ambient } from "./ambient.js";
import { snapshotSchedulers } from "./registry.js";

/**
 * Library-wide entry points: where exceptions with no caller are reported,
 * and a shutdown of every scheduler.
 */
export class Reactive {
  /**
   * Receives every exception that has no caller: a reaction lambda, a queued action,
   * or a rejection from a promise a lambda returned.
   * Assign a function `(error) => { ... }`. Without one, a warning is written to the console.
   * A handler that throws is reported and the loop continues.
   * @type {((error: unknown) => void) | null}
   */
  static unhandledException = null;

  /**
   * Reports `error` through {@link Reactive.unhandledException}.
   * @param {unknown} error
   */
  static report(error) {
    if (error == null) return;
    try {
      const handler = Reactive.unhandledException;
      if (handler == null) {
        console.warn("Fluorine warning:", error);
      } else {
        handler(error);
      }
    } catch (handlerError) {
      console.warn("Fluorine warning:", error);
      console.warn("Fluorine warning: handler threw:", handlerError);
    }
  }

  /**
   * Requests shutdown of every scheduler and resolves when every scheduler except the
   * one whose turn is running has finished. The current scheduler finishes when its
   * turn returns, and this promise does not wait for it.
   * @returns {Promise<void>}
   */
  static shutdown() {
    const current = ambient.current;
    const all = snapshotSchedulers();
    for (const scheduler of all) scheduler.shutdown();
    const pending = all.filter((scheduler) => scheduler !== current).map((scheduler) => scheduler.finished);
    return Promise.all(pending).then(() => {});
  }
}

/**
 * Runs user work and logs anything it throws.
 * @param {(() => void) | null | undefined} action
 */
export function safeInvoke(action) {
  if (action == null) return;
  try {
    const result = action();
    if (result && typeof result.then === "function") {
      result.then(null, (error) => Reactive.report(error));
    }
  } catch (error) {
    Reactive.report(error);
  }
}
