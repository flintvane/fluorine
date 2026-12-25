using System;
using System.IO;

namespace Fluorine;

public sealed class ConsoleCapture : IDisposable
{
    readonly TextWriter _out;

    readonly TextWriter _error;

    readonly StringWriter _writer = new();

    public ConsoleCapture()
    {
        _out = Console.Out;
        _error = Console.Error;
        Console.SetOut(_writer);
        Console.SetError(_writer);
    }

    public string Text
    {
        get { return _writer.ToString(); }
    }

    public void Dispose()
    {
        Console.SetOut(_out);
        Console.SetError(_error);
        _writer.Dispose();
    }
}