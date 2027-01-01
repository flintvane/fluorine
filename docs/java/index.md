# Fluorine for Java: overview and first reaction

The Java port lives in `java/` as a zero-dependency Maven project targeting **Java 21 LTS** (JUnit 5 is test-only).

## Building and running tests

```bash
cd java
mvn test
```

## Your first reaction

```java
import org.fluorine.*;

public class FirstReaction {
    public static void main(String[] args) {
        Scheduler scheduler = new Scheduler("app");
        Register<String> first = new Register<>("Ada");
        Register<String> last = new Register<>("Lovelace");

        try (Reactor reactor = new Reactor(scheduler)) {
            reactor.add("full-name", () ->
                System.out.println(first.value() + " " + last.value())
            );

            scheduler.run(() -> {}); // wait for the initial run
            first.setValue("Augusta");
            last.setValue("King");   // coalesced with the first write if still queued
            scheduler.run(() -> {});
        } finally {
            scheduler.shutdown();
            scheduler.waitFinished();
        }
    }
}
```

## Threading model

Every `Scheduler` backed by `RealClock` owns one dedicated daemon thread, matching the C# `ThreadScheduler`. Reactions on that scheduler run one at a time in due-time / FIFO order, so reaction bodies do not race with each other. Cross-thread writes to a `Register<T>` are thread-safe and wake subscribed reactions on their own schedulers.
