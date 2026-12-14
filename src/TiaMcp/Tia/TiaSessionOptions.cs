using System;
using TiaMcp.Infrastructure;

namespace TiaMcp.Tia
{
    /// <summary>
    /// Siemens-free bridge between Program and <see cref="TiaSession"/>, so that starting the server
    /// never loads Siemens.Engineering (a missing installation becomes a tool error, not a crash).
    /// </summary>
    public static class TiaSessionOptions
    {
        public static ServerOptions Current { get; private set; } = ServerOptions.Parse(Array.Empty<string>());

        /// <summary>Set by TiaSession when it is created.</summary>
        internal static Action? ShutdownHook { get; set; }

        public static void Apply(ServerOptions options) => Current = options;

        public static void Shutdown() => ShutdownHook?.Invoke();
    }
}
