using System;

namespace YMusic.Core.Engine
{
    public class PipeException : Exception
    {
        public PipeException(string message) : base(message) { }
    }

    /// <summary>The peer closed its write end with a reason: the stream is void, not ended.</summary>
    public sealed class PipeResetException : PipeException
    {
        public string Reason { get; }
        public PipeResetException(string reason) : base(reason) { Reason = reason; }
    }

    /// <summary>The peer closed its read end, or we closed our write end mid-send.</summary>
    public sealed class PipeBrokenException : PipeException
    {
        public PipeBrokenException(string message) : base(message) { }
    }

    public sealed class PipeRefusedException : PipeException
    {
        public PipeRefusedException(string command) : base("open(\"" + command + "\") refused: no JS handler") { }
    }

    public sealed class RuntimeClosedException : PipeException
    {
        public RuntimeClosedException() : base("runtime closed") { }
    }
}
