package org.fluorine;

/**
 * Thrown when Fluorine is misused, such as creating a {@link Reactor} without a scheduler
 * or calling {@link Scheduler#execute(Reaction)} while another reaction is recording.
 *
 * <p>Thrown directly to the caller and never routed through {@link Reactive#getUnhandledException()}.
 * Exceptions thrown by user code keep their own types.
 */
public class ReactiveException extends RuntimeException {

    public ReactiveException(String message) {
        super(message);
    }

    public ReactiveException(String message, Throwable cause) {
        super(message, cause);
    }
}
