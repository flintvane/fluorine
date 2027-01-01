package org.fluorine;

/**
 * Thread-local ambient state for the active scheduler and reaction.
 */
final class Ambient {
    static final ThreadLocal<Scheduler> CURRENT_SCHEDULER = new ThreadLocal<>();
    static final ThreadLocal<Reaction> CURRENT_REACTION = new ThreadLocal<>();
    static final ThreadLocal<Reaction> RECORDING_REACTION = new ThreadLocal<>();

    private Ambient() {}
}
