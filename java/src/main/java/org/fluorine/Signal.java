package org.fluorine;

import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;
import java.util.Set;

/**
 * A reactive signal with no stored value.
 *
 * <p>Calling {@link #recordRead()} subscribes the currently recording reaction, if any.
 * Calling {@link #triggerReactions()} queues every subscribed reaction without running
 * anything inline.
 */
public class Signal {

    private final String name;
    private final Object lock = new Object();
    private final Set<Reaction> listeners = new HashSet<>();

    /** Creates an unnamed signal. */
    public Signal() {
        this(null);
    }

    /** Creates a signal with an optional diagnostic name. */
    public Signal(String name) {
        this.name = name;
    }

    /** Returns the optional diagnostic name of this signal, or {@code null}. */
    public String name() {
        return name;
    }

    /** Subscribes the currently recording reaction (if any) to this signal. */
    public void recordRead() {
        Reaction rec = Ambient.RECORDING_REACTION.get();
        if (rec != null) {
            rec.subscribe(this);
        }
    }

    /** Queues every reaction subscribed to this signal. Nothing runs inline. */
    public void triggerReactions() {
        List<Reaction> snapshot;
        synchronized (lock) {
            if (listeners.isEmpty()) {
                return;
            }
            snapshot = new ArrayList<>(listeners);
        }
        for (Reaction r : snapshot) {
            r.trigger();
        }
    }

    boolean addListener(Reaction reaction) {
        synchronized (lock) {
            return listeners.add(reaction);
        }
    }

    boolean removeListener(Reaction reaction) {
        synchronized (lock) {
            return listeners.remove(reaction);
        }
    }
}
