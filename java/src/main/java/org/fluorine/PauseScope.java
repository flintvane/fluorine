package org.fluorine;

/**
 * A reentrant handle returned by {@link Reaction#pause()} that resumes dependency
 * recording when closed.
 *
 * <p>Intended for use with try-with-resources:
 * <pre>{@code
 * try (PauseScope ignored = Reaction.pause()) {
 *     // reads here do not subscribe the current reaction
 * }
 * }</pre>
 *
 * <p>Closing a scope more than once, or closing it after the reaction run that created it
 * has ended, is a no-op.
 */
public final class PauseScope implements AutoCloseable {

    static final PauseScope NOOP = new PauseScope(null);

    private Runnable resume;

    PauseScope(Runnable resume) {
        this.resume = resume;
    }

    @Override
    public void close() {
        Runnable r = this.resume;
        if (r != null) {
            this.resume = null;
            r.run();
        }
    }
}
