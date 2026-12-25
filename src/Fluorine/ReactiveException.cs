using System;

namespace Fluorine;

/// <summary>
/// Signals a usage error of the Fluorine library, such as creating a reactor when neither a scheduler nor
/// <see cref="Scheduler.Default"/> is available.
/// </summary>
/// <remarks>
/// It is thrown to the caller as an ordinary exception and is not logged.
/// Exceptions from .NET or from your own code keep their own type.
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