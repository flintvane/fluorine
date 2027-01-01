package org.fluorine;

/**
 * Thread-local ambient state for the active scheduler and reaction.
 *
 * <p>The recording slot holds a {@link RunToken} for one activation of a reaction run.
 * The token is deactivated when that activation ends, and a read only records while the
 * token is active and the read happens on the thread that started the activation.
 * Asynchronous work started inside a reaction therefore never records
 * ({@code spec/semantics.md} 10.2), even if it runs later on the same thread.
 */
final class Ambient {
    static final ThreadLocal<Scheduler> CURRENT_SCHEDULER = new ThreadLocal<>();
    static final ThreadLocal<Reaction> CURRENT_REACTION = new ThreadLocal<>();
    static final ThreadLocal<RunToken> RECORDING_RUN = new ThreadLocal<>();

    private Ambient() {}

    /** Identifies one activation of a reaction run on one thread. */
    static final class RunToken {
        final Reaction reaction;
        final Thread thread;
        volatile boolean active = true;

        RunToken(Reaction reaction) {
            this.reaction = reaction;
            this.thread = Thread.currentThread();
        }

        boolean isCurrent() {
            return active && thread == Thread.currentThread();
        }
    }

    /** Returns the reaction recording reads on the current thread's call stack, or {@code null}. */
    static Reaction recordingReaction() {
        RunToken token = RECORDING_RUN.get();
        if (token == null || !token.isCurrent()) {
            return null;
        }
        return token.reaction;
    }

    /** Returns the active recording token on this thread, or {@code null}. */
    static RunToken recordingToken() {
        RunToken token = RECORDING_RUN.get();
        if (token == null || !token.isCurrent()) {
            return null;
        }
        return token;
    }
}
