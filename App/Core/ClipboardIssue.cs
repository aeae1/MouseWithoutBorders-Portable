// Licensed under the MIT license.
namespace MouseWithoutBorders.Core;

// Only these numeric values cross the link. Keep exception strings, paths,
// computer names and clipboard data out of reports and control messages.
internal static class ClipboardIssue
{
    internal const int Declined = 1, Busy = 2, Stale = 3, Decode = 4, Marker = 5, Expired = 6,
        Sender = 7, Access = 8, Unexpected = 9, InvalidFormat = 10, Helper = 11, Receipt = 12,
        Changed = 13, Cancel = 14, Connection = 15, Timeout = 16, Mismatch = 17, Protocol = 18,
        Windows = 19, Memory = 20, Repeated = 21, Superseded = 22, Clear = 23;

    internal static string Label(int code) => code switch
    {
        Declined => "Peer declined", Busy => "Clipboard busy", Stale => "Selection changed",
        Decode => "Decode failed", Marker => "Sample ID mismatch", Expired => "Receiver timeout",
        Sender => "Send failed", Access => "Sharing unavailable", Unexpected => "Unexpected offer",
        InvalidFormat => "Format mismatch", Helper => "No helper response", Receipt => "No confirmation",
        Changed => "Clipboard changed", Cancel => "Canceled", Connection => "Connection changed",
        Timeout => "Response timeout", Mismatch => "Verification failed", Protocol => "Control error",
        Windows => "Windows write failed", Memory => "Insufficient memory", Repeated => "Three consecutive failures",
        Superseded => "Superseded", Clear => "Clear failed", _ => "",
    };

    internal static bool Recoverable(int code) =>
        code is Busy or Decode or Expired or Sender or Helper or Receipt or Windows or Clear;
}
