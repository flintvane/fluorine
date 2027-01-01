package org.fluorine;

import java.time.Duration;

/**
 * Internal timing state for reactions: earliest start time and minimum hold time (runNotBefore).
 */
final class Timing {

    static final double INF = Double.POSITIVE_INFINITY;
    static final double NEG_INF = Double.NEGATIVE_INFINITY;

    static final Timing UNSCHEDULED = new Timing(INF, NEG_INF);

    final double startAt;
    final double notBefore;

    Timing(double startAt, double notBefore) {
        this.startAt = startAt;
        this.notBefore = notBefore;
    }

    boolean isQueued() {
        return startAt < INF;
    }

    double effectiveStart() {
        return Math.max(startAt, notBefore);
    }

    Timing apply(TimingChange change) {
        if (change.unschedule) {
            return UNSCHEDULED;
        }
        double nextStart = Math.min(this.startAt, change.startAt);
        double nextNotBefore = Math.max(this.notBefore, change.notBefore);
        return new Timing(nextStart, nextNotBefore);
    }

    static double normalizeDelay(double millis) {
        if (!Double.isFinite(millis) || millis < 0.0) {
            throw new ReactiveException("delay must be a non-negative finite number");
        }
        return millis;
    }

    static double durationToMillis(Duration delay) {
        if (delay == null) {
            throw new ReactiveException("delay must not be null");
        }
        double ms = delay.getSeconds() * 1_000.0 + delay.getNano() / 1_000_000.0;
        if (!Double.isFinite(ms) || ms < 0.0) {
            throw new ReactiveException("delay must be non-negative");
        }
        return ms;
    }

    static final class TimingChange {
        static final TimingChange UNSCHEDULE = new TimingChange(INF, NEG_INF, true);

        final double startAt;
        final double notBefore;
        final boolean unschedule;

        private TimingChange(double startAt, double notBefore, boolean unschedule) {
            this.startAt = startAt;
            this.notBefore = notBefore;
            this.unschedule = unschedule;
        }

        static TimingChange triggerAt(double at) {
            return new TimingChange(at, NEG_INF, false);
        }

        static TimingChange notBefore(double at) {
            return new TimingChange(INF, at, false);
        }

        /** Holds until {@code at} without queueing a run by itself. */
        static TimingChange suspend(double at) {
            return new TimingChange(Timing.INF, at, false);
        }
    }
}
