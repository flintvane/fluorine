package org.fluorine;

import java.lang.ref.WeakReference;
import java.util.ArrayList;
import java.util.Iterator;
import java.util.List;

/**
 * Weak registry of live schedulers for {@link Reactive#shutdown()}.
 */
final class Registry {

    private static final List<WeakReference<Scheduler>> SCHEDULERS = new ArrayList<>();

    private Registry() {}

    static synchronized void register(Scheduler scheduler) {
        SCHEDULERS.add(new WeakReference<>(scheduler));
    }

    static synchronized void unregister(Scheduler scheduler) {
        Iterator<WeakReference<Scheduler>> it = SCHEDULERS.iterator();
        while (it.hasNext()) {
            Scheduler s = it.next().get();
            if (s == null || s == scheduler) {
                it.remove();
            }
        }
    }

    static synchronized List<Scheduler> snapshot() {
        List<Scheduler> live = new ArrayList<>(SCHEDULERS.size());
        Iterator<WeakReference<Scheduler>> it = SCHEDULERS.iterator();
        while (it.hasNext()) {
            Scheduler s = it.next().get();
            if (s == null) {
                it.remove();
            } else {
                live.add(s);
            }
        }
        return live;
    }
}
