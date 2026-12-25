/**
 * A mistake in how Fluorine is used, such as creating a reactor when no scheduler is available.
 * Thrown to the caller. It is not logged. Exceptions from user code keep their own type.
 */
export class ReactiveException extends Error {
  /**
   * @param {string} [message]
   * @param {unknown} [cause]
   */
  constructor(message, cause) {
    super(message ?? "", cause === undefined ? undefined : { cause });
    this.name = "ReactiveException";
    if (cause !== undefined) this.cause = cause;
  }
}
