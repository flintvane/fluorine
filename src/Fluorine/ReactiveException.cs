using System;

namespace Fluorine
{
    /// <summary>
    /// Signals a usage error of the Fluorine library, such as creating a reactor on a thread without a scheduler.
    /// </summary>
    /// <remarks>
    /// It is thrown to the caller as an ordinary exception and is not logged. The cases are listed in
    /// section 10 of semantics-cs.md. Exceptions from .NET or from your own code keep their own type.
    /// See semantics-cs.md 7.2 and 10.
    /// </remarks>
    public class ReactiveException : Exception
    {
        /// <summary>Creates the exception without a message.</summary>
        public ReactiveException()
        {
        }

        /// <summary>Creates the exception with a message that describes the usage error.</summary>
        /// <param name="message">The description of the error.</param>
        public ReactiveException(string message) : base(message)
        {
        }

        /// <summary>Creates the exception with a message and the exception that caused it.</summary>
        /// <param name="message">The description of the error.</param>
        /// <param name="inner">The exception that caused this one.</param>
        public ReactiveException(string message, Exception inner) : base(message, inner)
        {
        }
    }
}
