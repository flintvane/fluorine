package org.fluorine.collections;

import java.util.ArrayList;
import java.util.HashMap;
import java.util.List;
import java.util.Map;
import java.util.Objects;
import java.util.function.BiPredicate;
import org.fluorine.Signal;

/**
 * Thread-safe lookup of fine-grained {@link Signal}s keyed by {@code K} (supporting {@code null}
 * and optional custom equality).
 */
final class SignalMap<K> {

    private final BiPredicate<? super K, ? super K> equalsFn;
    private final boolean useHashMap;
    private final Map<K, Signal> hashMap;
    private final List<Entry<K>> linear;

    private record Entry<K>(K key, Signal signal) {}

    SignalMap(BiPredicate<? super K, ? super K> equalsFn) {
        this.equalsFn = equalsFn;
        this.useHashMap = (equalsFn == null);
        this.hashMap = useHashMap ? new HashMap<>() : null;
        this.linear = useHashMap ? null : new ArrayList<>();
    }

    synchronized Signal getOrCreate(K key) {
        if (useHashMap) {
            return hashMap.computeIfAbsent(key, k -> new Signal());
        }
        for (Entry<K> e : linear) {
            if (same(key, e.key(), equalsFn)) {
                return e.signal();
            }
        }
        Signal sig = new Signal();
        linear.add(new Entry<>(key, sig));
        return sig;
    }

    synchronized Signal getIfPresent(K key) {
        if (useHashMap) {
            return hashMap.get(key);
        }
        for (Entry<K> e : linear) {
            if (same(key, e.key(), equalsFn)) {
                return e.signal();
            }
        }
        return null;
    }

    synchronized List<Signal> snapshotAll() {
        if (useHashMap) {
            return new ArrayList<>(hashMap.values());
        }
        List<Signal> out = new ArrayList<>(linear.size());
        for (Entry<K> e : linear) {
            out.add(e.signal());
        }
        return out;
    }

    /** Returns the keys that currently have a signal (watched keys). */
    synchronized List<K> keys() {
        List<K> out = new ArrayList<>();
        if (useHashMap) {
            out.addAll(hashMap.keySet());
        } else {
            for (Entry<K> e : linear) {
                out.add(e.key());
            }
        }
        return out;
    }

    void recordRead(K key) {
        getOrCreate(key).recordRead();
    }

    void trigger(K key) {
        Signal sig = getIfPresent(key);
        if (sig != null) {
            sig.triggerReactions();
        }
    }

    static void triggerAll(List<Signal> signals) {
        for (Signal s : signals) {
            if (s != null) {
                s.triggerReactions();
            }
        }
    }

    static <T> boolean same(T a, T b, BiPredicate<? super T, ? super T> eq) {
        if (a == b) {
            return true;
        }
        if (a == null || b == null) {
            return false;
        }
        return eq != null ? eq.test(a, b) : Objects.equals(a, b);
    }
}
