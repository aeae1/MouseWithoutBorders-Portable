// Licensed under the MIT license.
using System;
using System.ComponentModel;
using System.IO;
using System.Net.Sockets;

namespace MouseWithoutBorders.Core;

// Only an explicit command or receipt determines who canceled.
// Callers decide which actions are available for a particular transfer.
internal static class TransferErrors
{
    private const string Disconnected = "The connection to the other PC was lost.";
    private const string Timeout = "The other PC took too long to respond.";

    internal static string Describe(Exception error)
    {
        for (Exception cause = error; cause != null; cause = cause.InnerException)
        {
            switch (cause)
            {
                case SocketException socket:
                    return socket.SocketErrorCode switch
                    {
                        SocketError.TimedOut => Timeout,
                        SocketError.HostNotFound or SocketError.NoData => "MWB couldn't find the other PC. Check its name or IP address.",
                        SocketError.ConnectionRefused => "The other PC refused the connection. Check that MWB is running there.",
                        SocketError.NetworkDown or SocketError.NetworkUnreachable or SocketError.HostUnreachable =>
                            "MWB can't reach the other PC. Check both network connections.",
                        _ => Disconnected,
                    };
                case TimeoutException: return Timeout;
                case EndOfStreamException: return "The transfer ended before all the data arrived.";
                case IOException or UnauthorizedAccessException:
                    if (((uint)cause.HResult & 0xFFFF0000u) == 0x80070000u &&
                        FileProblem(cause.HResult & 0xffff) is string problem) return problem;
                    break;
            }
        }
        return FromPeer(error.Message);
    }

    // Older builds and recovered rows may only have a Windows error string.
    internal static string FromPeer(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return "The transfer couldn't finish. Check the Mini Log for details.";
        if (message.StartsWith("Unable to read data from the transport connection:", StringComparison.Ordinal) ||
            message.StartsWith("Unable to write data to the transport connection:", StringComparison.Ordinal) ||
            message.StartsWith("An existing connection was forcibly closed", StringComparison.Ordinal))
            return Disconnected;
        return message;
    }

    private static string FileProblem(int code) => code switch
    {
        2 or 3 => "The file or folder is no longer available. Check its location.",
        5 => "Access denied. Check the file and folder permissions.",
        15 or 21 => "The drive is unavailable. Check that it's connected.",
        32 or 33 => "Another app is using this file or folder. Close it and try again.",
        39 or 112 => "There isn't enough disk space. Free up space and try again.",
        206 => "The file path is too long. Shorten the name or choose a shorter path.",
        _ => null,
    };

    internal static IOException FileAccessError(int code, string fallback) =>
        new(FileProblem(code) ?? fallback, new Win32Exception(code));
}
