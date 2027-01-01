package org.fluorine;

import java.util.List;
import java.util.function.Consumer;
import java.util.logging.Level;
import java.util.logging.Logger;

/**
 * Global Fluorine hooks: unhandled exception reporting and global shutdown.
 */
public final class Reactive {

    private static final Logger LOGGER = Logger.getLogger("org.fluorine");
    private static volatile Consumer<Throwable> unhandledException;

    private Reactive() {}

    /**
     * Returns the current unhandled exception handler, or {@code null} if using default logging.
     */
    public static Consumer<Throwable> getUnhandledException() {
        return unhandledException;
    }

    /**
     * Sets the handler called whenever a reaction or queued action throws an exception.
     * Pass {@code null} to restore default {@link java.util.logging.Logger} warnings.
     *
     * <p>If the handler itself throws, both exceptions are logged and the scheduler continues.
     */
    public static void setUnhandledException(Consumer<Throwable> handler) {
        unhandledException = handler;
    }

    /**
     * Reports {@code error} through {@link #getUnhandledException()} (or logs it if no handler is set).
     */
    public static void report(Throwable error) {
        if (error == null) {
            return;
        }
        Consumer<Throwable> handler = unhandledException;
        if (handler == null) {
            LOGGER.log(Level.WARNING, "Fluorine warning", error);
            return;
        }
        try {
            handler.accept(error);
        } catch (Throwable handlerError) {
            LOGGER.log(Level.WARNING, "Fluorine warning", error);
            LOGGER.log(Level.WARNING, "Fluorine warning: unhandledException handler threw", handlerError);
        }
    }

    /**
     * Requests shutdown of every live scheduler and waits for all other threaded schedulers to finish.
     *
     * <p>The scheduler whose turn is currently running (if any) finishes when its turn returns;
     * {@code shutdown()} does not deadlock waiting for it. {@link FakeClock} schedulers finish
     * when their clock is next flushed or drained.
     */
    public static void shutdown() {
        Scheduler current = Ambient.CURRENT_SCHEDULER.get();
        List<Scheduler> all = Registry.snapshot();
        for (Scheduler s : all) {
            s.shutdown();
        }
        for (Scheduler s : all) {
            if (s == current) {
                continue;
            }
            if (s.usesThread()) {
                s.waitFinished();
            }
        }
    }

    /**
     * Runs user code and routes any {@link Exception} (and non-fatal {@link Throwable}) through {@link #report}.
     * VirtualMachineError / LinkageError / ThreadDeath are not swallowed.
     */
    static void safeInvoke(Runnable action) {
        if (action == null) {
            return;
        }
        try {
            action.run();
        } catch (Error err) {
            if (err instanceof AssertionError) {
                report(err);
            } else {
                throw err;
            }
        } catch (Throwable t) {
            report(t);
        }
    }
}
