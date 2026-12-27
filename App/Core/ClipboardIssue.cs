// Licensed under the MIT license.
namespace MouseWithoutBorders.Core;

// Only these numeric values cross the link. Keep exception strings, paths,
// computer names and clipboard data out of reports and control messages.
internal static class ClipboardIssue
{
    internal const int Declined = 1, Busy = 2, Stale = 3, Decode = 4, Marker = 5, Expired = 6,
        Sender = 7, Access = 8, Unexpected = 9, InvalidFormat = 10, Helper = 11, Receipt = 12,
        Changed = 13, Cancel = 14, Connection = 15, Timeout = 16, Mismatch = 17, Protocol = 18,
        Windows = 19, Memory = 20, Repeated = 21, Superseded = 22, Clear = 23,
        Unreadable = 24, BeforeClear = 25, BeforeDecode = 26, DuringDecode = 27, BeforeWrite = 28,
        DuringWrite = 29, NewOrder = 30, WrongReadId = 31,
        CaptureProbe = 32, CaptureText = 33, CaptureImage = 34, CaptureLimit = 35, CapturePack = 36,
        BitmapBusy = 37, BitmapMissing = 38, BitmapConvert = 39, BitmapPixels = 40;

    internal static string Label(int code) => code switch
    {
        Declined => "Peer declined", Busy => "Clipboard busy", Stale => "Selection changed",
        Decode => "Decode failed", Marker => "Sample ID mismatch", Expired => "Receiver timeout",
        Sender => "Send failed", Access => "Sharing unavailable", Unexpected => "Unexpected offer",
        InvalidFormat => "Format mismatch", Helper => "No helper response", Receipt => "No confirmation",
        Changed => "Clipboard changed", Cancel => "Canceled", Connection => "Connection changed",
        Timeout => "Response timeout", Mismatch => "Verification failed", Protocol => "Control error",
        Windows => "Windows write failed", Memory => "Insufficient memory", Repeated => "Three consecutive failures",
        Superseded => "Superseded", Clear => "Clear failed",
        Unreadable => "Readback unavailable", BeforeClear => "Selection changed before clear",
        BeforeDecode => "Selection changed after clear", DuringDecode => "Selection changed during decode",
        BeforeWrite => "Selection changed before write", DuringWrite => "Selection changed during write",
        NewOrder => "Newer transfer claimed the clipboard", WrongReadId => "Wrong selection on readback",
        CaptureProbe => "Clipboard formats unavailable", CaptureText => "Text capture failed",
        CaptureImage => "Image capture failed", CaptureLimit => "Clipboard size limit exceeded",
        CapturePack => "Clipboard encoding failed", BitmapBusy => "Image clipboard busy",
        BitmapMissing => "Bitmap handle unavailable", BitmapConvert => "Bitmap conversion failed",
        BitmapPixels => "Image pixel read failed", _ => "",
    };

    internal static bool VerificationFailure(int issue) => issue is Unreadable or WrongReadId or Mismatch;

    internal static bool RetryCapture(int code) => code is CaptureProbe or CaptureText or CaptureImage or
        BitmapBusy or BitmapMissing or BitmapConvert or BitmapPixels;

    internal static bool Recoverable(int code) => RetryCapture(code) ||
        code is Busy or Decode or Expired or Sender or Helper or Receipt or Windows or Clear or
            CaptureLimit or CapturePack;
}
