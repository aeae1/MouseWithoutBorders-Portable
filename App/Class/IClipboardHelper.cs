// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Diagnostics;
using System.Drawing;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

using MouseWithoutBorders.Core;
using Newtonsoft.Json;
using StreamJsonRpc;

#if !MM_HELPER
using MouseWithoutBorders.Class;
#endif

using SystemClipboard = System.Windows.Forms.Clipboard;
#if !MM_HELPER
using Clipboard = MouseWithoutBorders.Core.Clipboard;
#endif

namespace MouseWithoutBorders
{
    [JsonObject(MemberSerialization.OptIn)]
    [MessagePack.MessagePackObject]
    public struct ByteArrayOrString
    {
        private enum ValueType
        {
            ByteArray,
            String,
        }

        [JsonProperty]
        private ValueType _type;

        private byte[] _byteArrayValue;
        private string _stringValue;

        public ByteArrayOrString(byte[] byteArray)
        {
            _type = ValueType.ByteArray;
            _byteArrayValue = byteArray;
            _stringValue = null;
        }

        public ByteArrayOrString(string str)
        {
            _type = ValueType.String;
            _byteArrayValue = null;
            _stringValue = str;
        }

        // The legacy PublishCopy hook is still callable by local helpers. Bind
        // both arms together so reading the unused null cannot switch types.
        [MessagePack.SerializationConstructor]
        public ByteArrayOrString(byte[] byteArray, string theString)
        {
            if ((byteArray == null) == (theString == null)) throw new ArgumentException("Expected one clipboard representation.");
            _type = byteArray != null ? ValueType.ByteArray : ValueType.String;
            _byteArrayValue = byteArray;
            _stringValue = theString;
        }

        [MessagePack.IgnoreMember]
        public bool IsByteArray => _type == ValueType.ByteArray;

        [MessagePack.IgnoreMember]
        public bool IsString => _type == ValueType.String;

        [MessagePack.Key(0)]
        [JsonProperty("byteArray")]
        public byte[] ByteArray
        {
            get => _byteArrayValue;
            set
            {
                _byteArrayValue = value;
                if (value != null) _type = ValueType.ByteArray;
            }
        }

        [MessagePack.Key(1)]
        [JsonProperty("string")]
        public string TheString
        {
            get => _stringValue;
            set
            {
                _stringValue = value;
                if (value != null) _type = ValueType.String;
            }
        }

        public bool ShouldSerializeByteArray() => IsByteArray;

        public bool ShouldSerializeString() => IsString;

        public byte[] GetByteArray()
        {
            if (IsByteArray)
            {
                return _byteArrayValue;
            }

            throw new InvalidOperationException("The value is not a byte array.");
        }

        public string GetString()
        {
            if (IsString)
            {
                return _stringValue;
            }

            throw new InvalidOperationException("The value is not a string.");
        }

        public static implicit operator ByteArrayOrString(byte[] byteArray) => new ByteArrayOrString(byteArray);

        public static implicit operator ByteArrayOrString(string str) => new ByteArrayOrString(str);
    }

    // Local controller reply only. A positive ticket reserves exactly one
    // text selection, independently of the mode used to read its formats.
    [MessagePack.MessagePackObject]
    public readonly record struct ClipboardCaptureStart(
        [property: MessagePack.Key(0)] string Mode, [property: MessagePack.Key(1)] int Ticket);

    public interface IClipboardHelper
    {
        void SendLog(string log);

        void SendDragFile(string fileName);

        void SendDragFiles(string[] fileNames);
        void CaptureRemoteDrag(int ticket, string[] paths);
        void CaptureSelection(int ticket, int token, byte[] bytes);

        Task<ClipboardCaptureStart> StartCapture(uint sequence);
        Task<int> PrepareText(uint sequence);
        Task ReportCaptureRetries(uint sequence, int retries);
        void AbandonText(uint sequence, int ticket, int stage);
        Task<int> BeginText(uint sequence, int characters, int sample);
        Task<string> CaptureMode(uint sequence);
        void PackedTextTimed(uint sequence, int id, byte[] bytes, double capturedAt, double compressionMs,
            double sentAt, int sample, string mode, double[] timings);
        void PackedImageTimed(uint sequence, byte[] bytes, int sample, double capturedAt, double compressionMs,
            double sentAt, string mode, double[] timings);
        void PackedImage(uint sequence, byte[] bytes, int sample, double capturedAt, double compressionMs, double sentAt);
        void PackedText(uint sequence, int id, byte[] bytes, double capturedAt, double compressionMs, double sentAt);
        void PublishCopy(ByteArrayOrString data, uint sequence);
        void InvalidateCopy(uint sequence);
    }

#if !MM_HELPER
    public class ClipboardHelper : IClipboardHelper
    {
        public void SendLog(string log)
        {
            Logger.LogDebug("FROM HELPER: " + log);

            if (!string.IsNullOrEmpty(log))
            {
                if (log.StartsWith("Screen capture ended", StringComparison.InvariantCulture))
                {
                    /* TODO: Telemetry for screen capture. */

                    if (Setting.Values.FirstCtrlShiftS)
                    {
                        Setting.Values.FirstCtrlShiftS = false;
                        Common.ShowToolTip("Selective screen capture has been triggered, you can change the hotkey on the Settings form.", 10000);
                    }
                }
                else if (log.StartsWith("Trace:", StringComparison.InvariantCulture))
                {
                    Logger.TelemetryLogTrace(log, SeverityLevel.Information);
                }
            }
        }

        public void CaptureSelection(int ticket, int token, byte[] bytes) => SelectionBridge.Capture(ticket, token, bytes);

        public void CaptureRemoteDrag(int ticket, string[] paths) => DragDrop.RemoteFiles(ticket, paths);

        public void SendDragFiles(string[] fileNames)
        {
            if (LocalSelection.Valid(fileNames)) DragDrop.DragDropFiles(fileNames);
            else DragDrop.RejectSelection(LocalSelection.RejectionReason(fileNames));
        }

        public void SendDragFile(string fileName)
        {
            SendDragFiles(new[] { fileName });
        }

        public Task<ClipboardCaptureStart> StartCapture(uint sequence) =>
            Task.FromResult(Clipboard.StartCapture(sequence, ClipboardRun.SplitCapture));

        public Task<int> PrepareText(uint sequence) => Task.FromResult(Clipboard.PrepareText(sequence));

        public Task ReportCaptureRetries(uint sequence, int retries)
        {
            Clipboard.ReportCaptureRetries(sequence, retries);
            return Task.CompletedTask;
        }

        public void AbandonText(uint sequence, int ticket, int stage) => Clipboard.AbandonText(sequence, ticket, stage);

        public Task<int> BeginText(uint sequence, int characters, int sample) =>
            Task.FromResult(Clipboard.BeginText(sequence, characters, sample));

        public Task<string> CaptureMode(uint sequence) => Task.FromResult(Clipboard.CaptureMode(sequence));

        public void PackedTextTimed(uint sequence, int id, byte[] bytes, double capturedAt, double compressionMs,
            double sentAt, int sample, string mode, double[] timings)
        {
            if (sample > 0 && ClipboardCapture.TryRead(mode, timings, out var details))
                ClipboardTrial.CaptureDetails(sequence, sample, details);
            PackedText(sequence, id, bytes, capturedAt, compressionMs, sentAt);
        }

        public void PackedImageTimed(uint sequence, byte[] bytes, int sample, double capturedAt, double compressionMs,
            double sentAt, string mode, double[] timings)
        {
            if (sample > 0 && ClipboardCapture.TryRead(mode, timings, out var details))
                ClipboardTrial.CaptureDetails(sequence, sample, details);
            PackedImage(sequence, bytes, sample, capturedAt, compressionMs, sentAt);
        }

        public void PackedImage(uint sequence, byte[] bytes, int sample, double capturedAt, double compressionMs, double sentAt) =>
            Clipboard.PackedImage(sequence, bytes, sample, capturedAt, compressionMs, sentAt);

        public void PackedText(uint sequence, int id, byte[] bytes, double capturedAt, double compressionMs, double sentAt) =>
            Clipboard.PackedText(sequence, id, bytes, capturedAt, compressionMs, sentAt);

        public void PublishCopy(ByteArrayOrString data, uint sequence)
        {
            Clipboard.CaptureLocalCopy(data, sequence);
        }

        public void InvalidateCopy(uint sequence)
        {
            Clipboard.InvalidateLocalCopy(sequence);
        }
    }
#endif

    internal sealed class IpcChannel<T>
        where T : new()
    {
        internal static NamedPipeServerStream CreateServer(string pipeName)
        {
            using var identity = WindowsIdentity.GetCurrent();
            var user = identity.User ?? throw new UnauthorizedAccessException("Current Windows user is unavailable.");
            // .NET 10 CurrentUserOnly uses token Owner, which can be the Administrators
            // group for elevated processes. Bind permissions to the actual user instead.
            var security = new PipeSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.SetOwner(user);
            security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.FullControl, AccessControlType.Allow));
            return NamedPipeServerStreamAcl.Create(
                pipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, security);
        }

        internal static void VerifyServerOwner(NamedPipeClientStream stream)
        {
            using var identity = WindowsIdentity.GetCurrent();
            if (!Equals(stream.GetAccessControl().GetOwner(typeof(SecurityIdentifier)), identity.User))
                throw new UnauthorizedAccessException("The clipboard pipe belongs to a different Windows user.");
        }

        public static T StartIpcServer(string pipeName, CancellationToken cancellationToken)
        {
            _ = Task.Run(async () =>
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    try
                    {
                        using var server = CreateServer(pipeName);
                        await server.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                        LocalSelection.VerifyClient(server, typeof(T) == typeof(ClipboardHelper));
                        // The installer and settings clients still speak JSON.
                        using var rpc = typeof(T) == typeof(ClipboardHelper)
                            ? ClipboardRpc.Serve(server, new T())
                            : JsonRpc.Attach(server, new T());
                        await rpc.Completion.WaitAsync(cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { break; }
                    catch (Exception e)
                    {
                        Logger.Log("Local IPC disconnected: " + e.Message);
                        await Task.Delay(200, cancellationToken).ConfigureAwait(false);
                    }
                }
            }, cancellationToken);

            return default(T);
        }
    }

    internal sealed class IpcHelper
    {
        private const string ChannelName = "MouseWithoutBorders";
        private const string RemoteObjectName = "ClipboardHelper-v2";

#if !MM_HELPER
        private static void CleanupStream()
        {
            if (_serverTaskCancellationSource != null)
            {
                _serverTaskCancellationSource.Cancel();
                _serverTaskCancellationSource.Dispose();
                _serverTaskCancellationSource = null;
            }
        }

        private static CancellationTokenSource _serverTaskCancellationSource;

        internal static void CreateIpcServer(bool cleanup)
        {
            try
            {
                if (cleanup)
                {
                    CleanupStream();
                    return;
                }

                if (_serverTaskCancellationSource != null) return;
                _serverTaskCancellationSource = new CancellationTokenSource();
                CancellationToken cancellationToken = _serverTaskCancellationSource.Token;

                IpcChannel<ClipboardHelper>.StartIpcServer(ChannelName + "/" + RemoteObjectName, cancellationToken);
                IpcChannelHelper.IpcChannelCreated = true;
            }
            catch (Exception e)
            {
                IpcChannelHelper.IpcChannelCreated = false;
                Common.ShowToolTip("Error setting up clipboard sharing, clipboard sharing will not work!", 5000, ToolTipIcon.Error);
                Logger.Log(e);
            }
        }
#endif

#if MM_HELPER || PORTABLE_SINGLE_FILE
        internal static IClipboardHelper CreateIpcClient()
        {
            try
            {
                var stream = new NamedPipeClientStream(".", ChannelName + "/" + RemoteObjectName, PipeDirection.InOut, PipeOptions.Asynchronous);
                try
                {
                    stream.Connect(10000);
                    IpcChannel<object>.VerifyServerOwner(stream);
                    LocalSelection.VerifyServer(stream);
                    return ClipboardRpc.Connect(stream);
                }
                catch
                {
                    stream.Dispose();
                    throw;
                }
            }
            catch (Exception e)
            {
                EventLogger.LogEvent(e.Message, EventLogEntryType.Error);
            }

            return null;
        }
#endif

    }

    internal static class EventLogger
    {
#if MM_HELPER
        private const string EventSourceName = "MouseWithoutBordersHelper";
#else
        private const string EventSourceName = "MouseWithoutBorders";
#endif

        internal static void LogEvent(string message, EventLogEntryType logType = EventLogEntryType.Information)
        {
            try
            {
                if (!EventLog.SourceExists(EventSourceName))
                {
                    EventLog.CreateEventSource(EventSourceName, "Application");
                }

                EventLog.WriteEntry(EventSourceName, message, logType);
            }
            catch (Exception e)
            {
                Debug.WriteLine(message + ": " + e.Message);
            }
        }
    }
#if MM_HELPER || PORTABLE_SINGLE_FILE

    internal static class ClipboardMMHelper
    {
        internal static IntPtr NextClipboardViewer = IntPtr.Zero;
        private static FormHelper helperForm;
        private static bool addClipboardFormatListenerResult;

        private static void Log(string log)
        {
            helperForm.SendLog(log);
        }

        private static void Log(Exception e)
        {
            Log($"Trace: {e}");
        }

        internal static void HookClipboard(FormHelper f)
        {
            helperForm = f;

            try
            {
                addClipboardFormatListenerResult = NativeMethods.AddClipboardFormatListener(f.Handle);

                int err = addClipboardFormatListenerResult ? 0 : Marshal.GetLastWin32Error();

                if (err != 0)
                {
                    Log($"Trace: {nameof(NativeMethods.AddClipboardFormatListener)}: GetLastError = {err}");
                }
            }
            catch (EntryPointNotFoundException e)
            {
                Log($"{nameof(NativeMethods.AddClipboardFormatListener)} is unavailable in this version of Windows.");
                Log(e);
            }
            catch (Exception e)
            {
                Log(e);
            }

            // Fallback
            if (!addClipboardFormatListenerResult)
            {
                NextClipboardViewer = NativeMethods.SetClipboardViewer(f.Handle);
                int err = NextClipboardViewer == IntPtr.Zero ? Marshal.GetLastWin32Error() : 0;

                if (err != 0)
                {
                    Log($"Trace: {nameof(NativeMethods.SetClipboardViewer)}: GetLastError = {err}");
                }
            }

            Log($"Trace: Clipboard monitor method {(addClipboardFormatListenerResult ? nameof(NativeMethods.AddClipboardFormatListener) : NextClipboardViewer != IntPtr.Zero ? nameof(NativeMethods.SetClipboardViewer) : "(none)")} is used.");
        }

        internal static void UnhookClipboard()
        {
            if (addClipboardFormatListenerResult)
            {
                addClipboardFormatListenerResult = false;
                _ = NativeMethods.RemoveClipboardFormatListener(helperForm.Handle);
            }
            else
            {
                _ = NativeMethods.ChangeClipboardChain(helperForm.Handle, NextClipboardViewer);
                NextClipboardViewer = IntPtr.Zero;
            }
        }

        private static void ReHookClipboard()
        {
            UnhookClipboard();
            HookClipboard(helperForm);
        }

        internal static bool UpdateNextClipboardViewer(Message m)
        {
            if (m.WParam == NextClipboardViewer)
            {
                NextClipboardViewer = m.LParam;
                return true;
            }

            return false;
        }

        internal static void PassMessageToTheNextViewer(Message m)
        {
            if (NextClipboardViewer != IntPtr.Zero && NextClipboardViewer != helperForm.Handle)
            {
                _ = NativeMethods.SendMessage(NextClipboardViewer, m.Msg, m.WParam, m.LParam);
            }
        }

        internal enum SharedContent { LocalOnly, Text, Image }

        internal static SharedContent ShareableContent()
        {
            var ignored = default(ClipboardCapture);
            return ShareableContent(ref ignored);
        }

        internal static SharedContent ShareableContent(ref ClipboardCapture details, IDataObject snapshot = null, bool singleAttempt = false)
        {
            double start = ProbeHistory.Clock, files = -1, text = -1, image = -1;
            bool textOnly = details.Mode is "Snapshot" or "Deferred";
            try
            {
                SharedContent Inspect()
                {
                    // A shell selection can also expose its names or a bitmap preview.
                    // Never read its paths or fall through to a secondary format.
                    bool hasFiles = snapshot == null ? SystemClipboard.ContainsFileDropList() :
                        snapshot.GetDataPresent(DataFormats.FileDrop, true);
                    double afterFiles = ProbeHistory.Clock;
                    files = afterFiles - start;
                    if (hasFiles) return SharedContent.LocalOnly;
                    bool hasText = snapshot == null ? SystemClipboard.ContainsText() :
                        snapshot.GetDataPresent(DataFormats.UnicodeText, false);
                    double afterText = ProbeHistory.Clock;
                    text = afterText - afterFiles;
                    if (hasText) return SharedContent.Text;
                    // Only the marked comparison modes are text-only. Ordinary
                    // queued copies can be screenshots on the same data object.
                    if (textOnly) return SharedContent.LocalOnly;
                    bool hasImage = (singleAttempt && ClipboardCaptureRecovery.Bitmap &&
                        !ClipboardCaptureRecovery.Files && !ClipboardCaptureRecovery.Text) ||
                        (snapshot == null ? SystemClipboard.ContainsImage() :
                            snapshot.GetDataPresent(DataFormats.Bitmap, true));
                    image = ProbeHistory.Clock - afterText;
                    return hasImage ? SharedContent.Image : SharedContent.LocalOnly;
                }
                // The asynchronous helper loop performs its own short,
                // sequence-bound retries without pumping messages.
                return singleAttempt ? Inspect() : IpcChannelHelper.Retry(nameof(ShareableContent), Inspect, Log);
            }
            catch (Exception e) when (!singleAttempt && e is (ExternalException or ThreadStateException))
            {
                Log(e);
                ReHookClipboard();
                return SharedContent.LocalOnly;
            }
            finally
            {
                details = details with { FileDropMs = files, TextProbeMs = text, ImageProbeMs = image };
            }
        }

        public static bool ContainsImage()
        {
            bool rv = false;

            try
            {
                rv = IpcChannelHelper.Retry(nameof(SystemClipboard.ContainsImage), () => { return SystemClipboard.ContainsImage(); }, (log) => Log(log));
            }
            catch (ExternalException e)
            {
                Log(e);
                ReHookClipboard();
            }
            catch (ThreadStateException e)
            {
                Log(e);
                ReHookClipboard();
            }

            return rv;
        }

        public static Image GetImage()
        {
            Image rv = null;

            try
            {
                rv = IpcChannelHelper.Retry(nameof(SystemClipboard.GetImage), () => { return SystemClipboard.GetImage(); }, (log) => Log(log));
            }
            catch (ExternalException e)
            {
                Log(e);
                ReHookClipboard();
            }
            catch (ThreadStateException e)
            {
                Log(e);
                ReHookClipboard();
            }

            return rv;
        }

        public static string GetText(TextDataFormat format)
        {
            string rv = null;

            try
            {
                rv = IpcChannelHelper.Retry(nameof(SystemClipboard.GetText), () => { return SystemClipboard.GetText(format); }, (log) => Log(log));
            }
            catch (ExternalException e)
            {
                Log(e);
                ReHookClipboard();
            }
            catch (ThreadStateException e)
            {
                Log(e);
                ReHookClipboard();
            }
            catch (System.ComponentModel.InvalidEnumArgumentException e)
            {
                Log(e);
            }

            return rv;
        }

        public static void SetImage(Bitmap image)
        {
            try
            {
                if (helperForm is not { IsHandleCreated: true, IsDisposed: false }) return;
                uint expected = Core.Clipboard.GetClipboardSequenceNumber();
                _ = IpcChannelHelper.Retry(
                    nameof(Core.Clipboard.TryWriteBitmap),
                    () => Core.Clipboard.TryWriteBitmap(helperForm.Handle, image, expected, out _),
                    (log) => Log(log));
            }
            catch (ExternalException e)
            {
                Log(e);
                ReHookClipboard();
            }
            catch (ThreadStateException e)
            {
                Log(e);
                ReHookClipboard();
            }
            catch (ArgumentNullException e)
            {
                Log(e);
            }
        }

        public static void SetText(string text)
        {
            try
            {
                _ = IpcChannelHelper.Retry(
                    nameof(SystemClipboard.SetText),
                    () =>
                {
                    SystemClipboard.SetText(text);
                    return true;
                },
                    (log) => Log(log));
            }
            catch (ExternalException e)
            {
                Log(e);
                ReHookClipboard();
            }
            catch (ThreadStateException e)
            {
                Log(e);
                ReHookClipboard();
            }
            catch (ArgumentNullException e)
            {
                Log(e);
            }
        }
    }

#endif

    internal sealed class SharedConst
    {
        internal const int QUIT_CMD = 0x409;
        internal const int END_REMOTE_DRAG = 0x40A;
    }
}
