namespace Rmb.Host.Servers;

/// <summary>A configured server couldn't be started or connected.</summary>
public sealed class ServerUnavailableException(string message, Exception? innerException = null) : Exception(message, innerException);
