import { ReactiveException } from "./errors.js";

/**
 * When a reaction may next run.
 * `startAt === Infinity` means it is not queued.
 * `suspendUntil === -Infinity` means it is not suspended.
 * The effective due time is the later of the two.
 */
export class Timing {
  /**
   * @param {number} startAt
   * @param {number} suspendUntil
   */
  constructor(startAt, suspendUntil) {
    this.startAt = startAt;
    this.suspendUntil = suspendUntil;
  }

  /** @returns {number} */
  get effectiveStart() {
    return Math.max(this.startAt, this.suspendUntil);
  }

  /** @returns {boolean} */
  get queued() {
    return this.startAt < Infinity;
  }

  /**
   * Returns a timing representing an unqueued, unsuspended reaction.
   * @returns {Timing}
   */
  static unscheduled() {
    return new Timing(Infinity, -Infinity);
  }

  /**
   * @param {TimingChange} change
   * @returns {Timing}
   */
  apply(change) {
    let startAt = change.startAt;
    let suspendUntil = change.suspendUntil;
    if (change.merge) {
      startAt = Math.min(this.startAt, startAt);
      suspendUntil = Math.max(suspendUntil, this.suspendUntil);
    }
    return new Timing(startAt, suspendUntil);
  }
}

/**
 * A request to change a reaction's timing.
 * Merge keeps the earliest start and the latest suspension.
 * A non-merge change replaces both.
 */
export class TimingChange {
  /**
   * @param {boolean} merge
   * @param {number} startAt
   * @param {number} suspendUntil
   */
  constructor(merge, startAt, suspendUntil) {
    this.merge = merge;
    this.startAt = startAt;
    this.suspendUntil = suspendUntil;
  }

  /**
   * Queue a run `delayMs` from `now`. An earlier start already stored is kept.
   * @param {number} now
   * @param {number} delayMs
   */
  static startIn(now, delayMs) {
    return new TimingChange(true, now + delayMs, -Infinity);
  }

  /**
   * Hold the reaction until `delayMs` from `now`. A later hold already stored is kept.
   * Does not queue a run by itself.
   * @param {number} now
   * @param {number} delayMs
   */
  static suspendFor(now, delayMs) {
    return new TimingChange(true, Infinity, now + delayMs);
  }

  /** Queue immediately and clear any suspension. Used to detach a disposed reaction. */
  static immediate() {
    return new TimingChange(false, -Infinity, -Infinity);
  }

  /** Drop a queued run and clear any suspension. */
  static unschedule() {
    return new TimingChange(false, Infinity, -Infinity);
  }
}

/**
 * @param {number | null | undefined} delayMs
 * @returns {number}
 */
export function normalizeDelay(delayMs) {
  if (delayMs == null) return 0;
  if (typeof delayMs !== "number" || !Number.isFinite(delayMs) || delayMs < 0) {
    throw new ReactiveException("delay must be a non-negative finite number of milliseconds");
  }
  return delayMs;
}
