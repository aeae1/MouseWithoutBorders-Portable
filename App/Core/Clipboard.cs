// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

using Microsoft.PowerToys.Telemetry;
using MouseWithoutBorders.Class;
using MouseWithoutBorders.Exceptions;

using SystemClipboard = System.Windows.Forms.Clipboard;

// <summary>
//     Clipboard related routines.
// </summary>
// <history>
//     2008 created by Truong Do (ductdo).
//     2009-... modified by Truong Do (TruongDo).
//     2023- Included in PowerToys.
// </history>
namespace MouseWithoutBorders.Core;

internal static partial class Clipboard
{
    private static readonly char[] NullSeparator = new char[] { '\0' };

    internal const uint BIG_CLIPBOARD_DATA_TIMEOUT = 5 * 60 * 1000;
    internal const int AutomaticLimit = 8 * 1024 * 1024;
    private const int TEXT_HEADER_SIZE = 12;
    private const int DATA_SIZE = 48;
    internal const string TEXT_TYPE_SEP = "{4CFF57F7-BEDD-43d5-AE8F-27A61E886F2F}";
    private static long lastClipboardEventTime;
    private static string lastMachineWithClipboardData;
    private static string lastDragDropFile;
#pragma warning disable SA1307 // Accessible fields should begin with upper-case letter
    internal static long clipboardCopiedTime;
#pragma warning restore SA1307

    internal static ID LastIDWithClipboardData { get; set; }

    internal static string LastDragDropFile
    {
        get => Clipboard.lastDragDropFile;
        set => Clipboard.lastDragDropFile = value;
    }

    internal static string LastMachineWithClipboardData
    {
        get => Clipboard.lastMachineWithClipboardData;
        set => Clipboard.lastMachineWithClipboardData = value;
    }

    private static long LastClipboardEventTime
    {
        get => Clipboard.lastClipboardEventTime;
        set => Clipboard.lastClipboardEventTime = value;
    }

    private static IntPtr NextClipboardViewer { get; set; }

    // Atomically publish the format with the bytes. Retain only a short
    // fingerprint of the uncompressed UTF-16 string for duplicate detection.
    internal sealed record CopyData(byte[] Bytes, bool Image, string TextKey = null, int Characters = 0, uint Sequence = 0)
    {
        internal int Id { get; init; } = NextCopyId();
        internal int Test { get; init; }
        internal string Request { get; init; } = "Auto";
        internal LiteLink[] Modern { get; init; } = Array.Empty<LiteLink>();
        internal bool ModernFor(LiteLink link) => Array.IndexOf(Modern, link) >= 0;
        internal string FastRoute => !Image ? NewRoute(Bytes.Length, Request) :
            Test != 0 && (Request is "Persistent" or "Background") ? Request : Route;
        internal string Route => RouteFor(Bytes.Length, Image, Characters);
        private readonly CancellationTokenSource superseded = new();
        internal CancellationToken Token => superseded.Token;
        internal void Cancel() => _ = superseded.CancelAsync();
        internal bool Available => ReferenceEquals(this, Published) && !Token.IsCancellationRequested && CanShare &&
            (Sequence == 0 || Sequence == GetClipboardSequenceNumber());
    }
    internal static volatile CopyData Published;

    internal static string TextKey(string text) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(MemoryMarshal.AsBytes(text.AsSpan())));

    internal static bool HasSwitchedMachineSinceLastCopy { get; set; }

    internal static bool IsSameClipboardText(string previous, string current) =>
        string.Equals(previous, current, StringComparison.Ordinal);

    internal static byte[] CompressText(string text, bool fast = false)
    {
        using MemoryStream ms = new();
        using (var deflate = new DeflateStream(ms, fast ? CompressionLevel.Fastest : CompressionLevel.Optimal, true))
        {
            // Bound temporary buffers even for a full 32 Mi-character copy.
            using var writer = new StreamWriter(deflate, new System.Text.UnicodeEncoding(false, false), 16384, leaveOpen: true);
            writer.Write(text);
        }
        return ms.ToArray();
    }

    internal static void ReceiveClipboardDataUsingTCP(DATA data, bool image, TcpSk tcp)
    {
        try
        {
            if (Common.Sk == null || Common.RunOnLogonDesktop || Common.RunOnScrSaverDesktop)
            {
                return;
            }

            var stamp = ReserveCopy();
            double start = ProbeHistory.Clock;
            using MemoryStream m = new();
            bool accept = Setting.Values.ShareClipboard && stamp.Claim();
            int dataStart = Package.PACKAGE_SIZE_EX - DATA_SIZE;
            if (accept) m.Write(data.Bytes, dataStart, DATA_SIZE);
            long deadline = Environment.TickCount64 + 30000;

            bool done = false;
            bool complete = false;
            do
            {
                data = SocketStuff.TcpReceiveData(tcp, out int err);
                if (Environment.TickCount64 >= deadline) throw new IOException("Clipboard timed out.");

                switch (data.Type)
                {
                    case PackageType.ClipboardImage:
                    case PackageType.ClipboardText:
                        accept = accept && Setting.Values.ShareClipboard && m.Length <= TransferHeader.MaxClipboardBytes - DATA_SIZE;
                        if (accept) m.Write(data.Bytes, dataStart, DATA_SIZE);
                        break;

                    case PackageType.ClipboardDataEnd:
                        complete = true;
                        done = true;
                        break;

                    case PackageType.Error:
                    case PackageType.Invalid:
                        throw new IOException("Clipboard connection interrupted.");
                    default:
                        Receiver.ProcessPackage(data, tcp);
                        break;
                }
            }
            while (!done);

            if (!complete || !accept || !stamp.Current || !Setting.Values.ShareClipboard) return;
            var receipt = new ReceivedCopy(stamp, tcp.Link.Peer, start, "Inline", (int)m.Length);
            m.Position = 0;
            if (image)
            {
                using var decodedImage = Image.FromStream(m);
                SetImage(new Bitmap(decodedImage), receipt);
            }
            else SetClipboardData(m.ToArray(), receipt);

            Common.SetToggleIcon(new int[Common.TOGGLE_ICONS_SIZE] { Common.ICON_SMALL_CLIPBOARD, -1, Common.ICON_SMALL_CLIPBOARD, -1 });
        }
        catch (Exception e)
        {
            ClipboardActivity.Record("Inline", e.GetType().Name, 0, ProbeHistory.Clock);
            Logger.Log("ReceiveClipboardDataUsingTCP: " + e.Message);
        }
    }

    private static readonly SemaphoreSlim ClipboardReceiveGate = new(initialCount: 1, maxCount: 1);

    internal static void GetRemoteClipboard(ClipboardPostAction postAction)
    {
        if (!Common.RunOnLogonDesktop && !Common.RunOnScrSaverDesktop)
        {
            var position = ReserveCopy();
            string peer = LastMachineWithClipboardData;
            if (string.IsNullOrWhiteSpace(peer))
            {
                return;
            }

            new Task(() =>
            {
                // SuppressFlow fixes an issue on service mode, where the helper process can't get enough permissions to be started again.
                // More details can be found on: https://github.com/microsoft/PowerToys/pull/36892
                using var asyncFlowControl = ExecutionContext.SuppressFlow();

                System.Threading.Thread thread = Thread.CurrentThread;
                thread.Name = $"{nameof(ConnectAndGetData)}.{thread.ManagedThreadId}";
                Thread.UpdateThreads(thread);
                ConnectAndGetData(peer.Trim(), postAction, position);
            }).Start();
        }
    }

    private static void ConnectAndGetData(string remoteMachine, ClipboardPostAction requested, CopyStamp position)
    {
        if (Common.Sk == null)
        {
            Logger.Log("ConnectAndGetData: Sk == null!");
            return;
        }

        TcpClient clipboardTcpClient = null;
        // The handshake reads the other end's action back into its ref parameter.
        // Keep the original local request as the authority for accepting a file.
        var clipboardPostAct = requested;

        try
        {
            if (!Common.IsConnectedByAClientSocketTo(remoteMachine))
            {
                Logger.Log($"No potential inbound connection from {Common.MachineName} to {remoteMachine}, ask for a push back instead.");
                ID machineId = MachineStuff.MachinePool.ResolveID(remoteMachine);

                if (machineId != ID.NONE)
                {
                    Common.SkSend(
                        new DATA()
                        {
                            Type = PackageType.ClipboardAsk,
                            Des = machineId,
                            MachineName = Common.MachineName,
                            PostAction = clipboardPostAct,
                        },
                        null,
                        false);
                }
                else
                {
                    Logger.Log($"Unable to resolve {remoteMachine} to its long IP.");
                }

                return;
            }

            Common.ShowToolTip("Connecting to " + remoteMachine, 2000, ToolTipIcon.Info, Setting.Values.ShowClipNetStatus);

            clipboardTcpClient = ConnectToRemoteClipboardSocket(remoteMachine);
        }
        catch (ThreadAbortException)
        {
            Logger.Log("The current thread is being aborted (1).");
            if (clipboardTcpClient != null && clipboardTcpClient.Connected)
            {
                clipboardTcpClient.Client.Close();
            }

            return;
        }
        catch (Exception e)
        {
            Logger.Log(e);
            Common.SetToggleIcon(new int[Common.TOGGLE_ICONS_SIZE]
            {
                Common.ICON_BIG_CLIPBOARD,
                -1, Common.ICON_BIG_CLIPBOARD, -1,
            });
            Common.ShowToolTip(e.Message, 1000, ToolTipIcon.Warning, Setting.Values.ShowClipNetStatus);
            return;
        }

        try
        {
            bool clientPushData = false;

            if (!ShakeHand(ref remoteMachine, clipboardTcpClient.Client, out _, out Stream deStream, ref clientPushData, ref clipboardPostAct))
            {
                return;
            }

            ReceiveAndProcessClipboardData(remoteMachine, clipboardTcpClient.Client, deStream, requested, position, pulled: true);
        }
        finally { clipboardTcpClient?.Dispose(); }
    }

    internal static bool AcceptsPayload(ClipboardPostAction action, TransferHeader header) => action switch
    {
        ClipboardPostAction.Other => header.IsClipboard,
        ClipboardPostAction.Desktop or ClipboardPostAction.Mspaint => !header.IsClipboard,
        _ => false,
    };

    internal static void ReceiveAndProcessClipboardData(string remoteMachine, Socket s, Stream deStream, ClipboardPostAction action,
        CopyStamp position = default, bool pulled = false)
    {
        if (position == default) position = ReserveCopy();
        if (!ExecuteClipboardReceive(
                () => ReceiveAndProcessClipboardDataCore(remoteMachine, s, deStream, action, position, pulled),
                waitMilliseconds: 3000))
        {
            Logger.Log("Rejecting clipboard transfer because the previous transfer is still active.");
            s.Close();
        }
    }

    private static void ReceiveAndProcessClipboardDataCore(string remoteMachine, Socket s, Stream deStream, ClipboardPostAction action,
        CopyStamp position, bool pulled)
    {
        double started = ProbeHistory.Clock;
        string route = pulled ? "On switch" : "Background";
        ReceivedDestinationFile destinationFile = null;
        Stream m = null;
        FileTransferSession transfer = null;
        string committedPath = null;

        void CloseDestinationFile()
        {
            destinationFile?.Dispose();
            destinationFile = null;
            m?.Close();
            m = null;
        }

        void DeleteDestinationFile(string path)
        {
            try
            {
                bool success;
                if (Common.RunOnLogonDesktop || Common.RunOnScrSaverDesktop)
                {
                    File.Delete(path);
                    success = true;
                }
                else
                {
                    success = Launch.ImpersonateLoggedOnUserAndDoSomething(() => File.Delete(path));
                }

                if (!success)
                {
                    Logger.Log($"Could not delete incomplete destination file: {path}");
                }
            }
            catch (Exception e)
            {
                Logger.Log(e);
            }
        }

        void CommitDestinationFile(string sourcePath, string destinationPath)
        {
            bool success;
            if (Common.RunOnLogonDesktop || Common.RunOnScrSaverDesktop)
            {
                committedPath = FileTransferEngine.CommitKeepingBoth(sourcePath, destinationPath);
                success = true;
            }
            else
            {
                success = Launch.ImpersonateLoggedOnUserAndDoSomething(() => committedPath = FileTransferEngine.CommitKeepingBoth(sourcePath, destinationPath));
            }

            if (!success)
            {
                throw new IOException($"Could not replace destination file: {destinationPath}");
            }
        }

        void CreateDestinationFile(string path)
        {
            destinationFile = new ReceivedDestinationFile(path, DeleteDestinationFile, CommitDestinationFile);
            m = destinationFile.Stream;
        }

        try
        {
            if (!Setting.Values.ShareClipboard) return;
            byte[] header = new byte[TransferHeader.Size];
            byte[] buf = new byte[Common.NETWORK_STREAM_BUF_SIZE];
            string fileName = null;
            string tempFile = "data", savingFolder = string.Empty;
            Common.ToggleIconsIndex = 0;
            int rv;
            long receivedCount = 0;

            if ((rv = deStream.ReadEx(header, 0, header.Length)) < header.Length)
            {
                Logger.Log("Reading header failed: " + rv.ToString(CultureInfo.CurrentCulture));
                Common.SetToggleIcon(new int[Common.TOGGLE_ICONS_SIZE]
                {
                    Common.ICON_BIG_CLIPBOARD,
                    -1, -1, -1,
                });
                return;
            }

            var transferHeader = TransferHeader.Parse(header);
            // Older peers use the large-text/image notification for a copied file too.
            // Reject it at the header, before any UI, file creation or payload read.
            if (!AcceptsPayload(action, transferHeader)) return;
            long dataSize = transferHeader.Length;
            fileName = transferHeader.Name;

            Logger.LogDebug(string.Format(
                CultureInfo.CurrentCulture,
                "Receiving {0}:{1} from {2}...",
                Path.GetFileName(fileName),
                dataSize,
                remoteMachine));
            Common.ShowToolTip(
                string.Format(
                    CultureInfo.CurrentCulture,
                    "Receiving {0} from {1}...",
                    Path.GetFileName(fileName),
                    remoteMachine),
                5000,
                ToolTipIcon.Info,
                Setting.Values.ShowClipNetStatus);
            if (transferHeader.IsClipboard)
            {
                if (!position.Claim()) return;
                m = new MemoryStream();
            }
            else
            {
                if (!Setting.Values.TransferFile) return;
                transfer = new FileTransferSession(fileName, dataSize, sending: false, s)
                {
                    Peer = remoteMachine,
                    RevealOnReceive = action == ClipboardPostAction.Desktop,
                };
                FileTransferForm.ShowTransfer(transfer);
                s.ReceiveBufferSize = FileTransferEngine.ChunkSize;
                // Create received files in the same context that the destination folder is created
                // in. For per-user storage (the user's Desktop) that means as the logged-on user, so
                // the file ends up owned by that user and inherits the folder's permissions. On the
                // logon/screen-saver desktop the storage lives under Program Files where there is no
                // interactive user to impersonate, so create the file directly.
                bool TryCreateDestinationFile(string path)
                {
                    CloseDestinationFile();

                    bool success = false;
                    try
                    {
                        if (Common.RunOnLogonDesktop || Common.RunOnScrSaverDesktop)
                        {
                            CreateDestinationFile(path);
                            success = true;
                        }
                        else
                        {
                            success = Launch.ImpersonateLoggedOnUserAndDoSomething(() =>
                            {
                                CreateDestinationFile(path);
                            });
                        }

                        if (!success || m == null)
                        {
                            CloseDestinationFile();
                            Logger.Log(string.Format(
                                CultureInfo.CurrentCulture,
                                "Could not create destination file: {0}",
                                path));
                        }
                    }
                    catch (Exception e)
                    {
                        Logger.Log(e);
                        CloseDestinationFile();
                    }

                    return success && m != null;
                }

                if (action == ClipboardPostAction.Desktop)
                {
                    // Create the folder and open the file in a single impersonated scope so both
                    // are owned by the logged-on user. This branch always targets the user's Desktop.
                    CloseDestinationFile();
                    bool success = false;
                    try
                    {
                        success = Launch.ImpersonateLoggedOnUserAndDoSomething(() =>
                        {
                            savingFolder = Environment.GetFolderPath(Environment.SpecialFolder.Desktop) + "\\MouseWithoutBorders\\";
                            tempFile = savingFolder + Path.GetFileName(fileName);

                            if (!Directory.Exists(savingFolder))
                            {
                                _ = Directory.CreateDirectory(savingFolder);
                            }

                            CreateDestinationFile(tempFile);
                        });
                    }
                    catch (Exception e)
                    {
                        Logger.Log(e);
                        CloseDestinationFile();
                    }

                    if (!success || m == null)
                    {
                        CloseDestinationFile();
                        string destinationPath = tempFile.Equals("data", StringComparison.Ordinal)
                            ? Path.GetFileName(fileName)
                            : tempFile;
                        Logger.Log(string.Format(
                            CultureInfo.CurrentCulture,
                            "Could not create desktop destination file while impersonating the logged-on user: {0}",
                            destinationPath));
                        Common.SetToggleIcon(new int[Common.TOGGLE_ICONS_SIZE] { Common.ICON_ERROR, -1, Common.ICON_ERROR, -1 });
                        Common.ShowToolTip("Could not create the destination file.", 1000, ToolTipIcon.Warning, Setting.Values.ShowClipNetStatus);
                        s.Close();
                        return;
                    }
                }
                else if (action == ClipboardPostAction.Mspaint)
                {
                    tempFile = Common.GetMyStorageDir() + @"ScreenCapture-" +
                        remoteMachine + ".png";
                    if (!TryCreateDestinationFile(tempFile))
                    {
                        Common.SetToggleIcon(new int[Common.TOGGLE_ICONS_SIZE] { Common.ICON_ERROR, -1, Common.ICON_ERROR, -1 });
                        Common.ShowToolTip("Could not create the destination file.", 1000, ToolTipIcon.Warning, Setting.Values.ShowClipNetStatus);
                        s.Close();
                        return;
                    }
                }

                transfer.SetReceivingFolder(Path.GetDirectoryName(tempFile));
                Logger.Log("==> " + tempFile);
            }

            Common.ShowToolTip(
                string.Format(
                    CultureInfo.CurrentCulture,
                    "Receiving {0} from {1}...",
                    Path.GetFileName(fileName),
                    remoteMachine),
                5000,
                ToolTipIcon.Info,
                Setting.Values.ShowClipNetStatus);

            if (destinationFile != null)
            {
                FileTransferEngine.CopyExactly(deStream, m, dataSize, transfer.Token, transfer.Report,
                    (bytes, token) =>
                    {
                        if (!Setting.Values.ShareClipboard || !Setting.Values.TransferFile)
                            throw new OperationCanceledException("File sharing was turned off.");
                        token.ThrowIfCancellationRequested();
                        LinkMetrics.Transfer(bytes);
                    });
                // Drain the sender's padding before closing the encrypted stream.
                FileTransferEngine.ReadPadding(deStream, dataSize);
                transfer.Token.ThrowIfCancellationRequested();
            }
            else
            {
                do
                {
                    if (!Setting.Values.ShareClipboard) throw new OperationCanceledException("Clipboard sharing was turned off.");
                    if (!position.Current) return;
                    rv = deStream.ReadEx(buf, 0, buf.Length);

                    if (rv > 0)
                    {
                        rv = WriteReceivedData(m, buf, rv, dataSize, ref receivedCount);
                    }

                }
                while (rv > 0);

            }

            if (!HasExpectedReceivedDataLength(m, dataSize))
            {
                if (transferHeader.IsClipboard)
                {
                    ClipboardActivity.Record(route, "Incomplete", (int)m.Length, started);
                    return;
                }
                Logger.Log($"Received incomplete file: expected {dataSize} bytes, wrote {m.Length} bytes.");
                CloseDestinationFile();
                Common.SetToggleIcon(new int[Common.TOGGLE_ICONS_SIZE] { Common.ICON_ERROR, -1, Common.ICON_ERROR, -1 });
                Common.ShowToolTip("Could not receive the complete destination file.", 1000, ToolTipIcon.Warning, Setting.Values.ShowClipNetStatus);
                s.Close();
                return;
            }

            if (m != null && fileName != null)
            {
                long receivedLength = m.Length;
                if (destinationFile != null)
                {
                    if (!Setting.Values.ShareClipboard || !Setting.Values.TransferFile)
                        throw new OperationCanceledException("File sharing was turned off.");
                    transfer.BeginCommit();
                    destinationFile.Complete();
                    tempFile = committedPath;
                    transfer.Complete(savedPath: committedPath);
                }
                else
                {
                    m.Flush();
                }

                ReceivedCopy receipt = default;
                if (destinationFile == null)
                {
                    if (!Setting.Values.ShareClipboard || !position.Current) return;
                    receipt = new ReceivedCopy(position, MachineStuff.MachinePool.ResolveID(remoteMachine), started, route, (int)receivedLength);
                    m.Position = 0;
                }
                Logger.LogDebug(receivedLength.ToString(CultureInfo.CurrentCulture) + " bytes received.");
                Clipboard.LastClipboardEventTime = Common.GetTick();
                string toolTipText = null;
                string sizeText = receivedLength >= 1024
                    ? (receivedLength / 1024).ToString(CultureInfo.CurrentCulture) + "KB"
                    : receivedLength.ToString(CultureInfo.CurrentCulture) + "Bytes";

                PowerToysTelemetry.Log.WriteEvent(new MouseWithoutBorders.Telemetry.MouseWithoutBordersClipboardFileTransferEvent());

                if (fileName.Equals("image", StringComparison.OrdinalIgnoreCase))
                {
                    using var decodedImage = Image.FromStream(m);
                    SetImage(new Bitmap(decodedImage), receipt);
                    toolTipText = string.Format(
                        CultureInfo.CurrentCulture,
                        "{0} {1} from {2} is in Clipboard.",
                        sizeText,
                        "image",
                        remoteMachine);
                }
                else if (fileName.Equals("text", StringComparison.OrdinalIgnoreCase))
                {
                    byte[] data = (m as MemoryStream).ToArray();
                    toolTipText = string.Format(
                        CultureInfo.CurrentCulture,
                        "{0} {1} from {2} is in Clipboard.",
                        sizeText,
                        "text",
                        remoteMachine);
                    SetClipboardData(data, receipt);
                }
                else if (tempFile != null)
                {
                    if (action == ClipboardPostAction.Desktop)
                    {
                        toolTipText = string.Format(
                            CultureInfo.CurrentCulture,
                            "{0} {1} received from {2}!",
                            sizeText,
                            Path.GetFileName(fileName),
                            remoteMachine);

                        // The same transfer-window preference now handles Explorer for both paths.
                    }
                    else if (action == ClipboardPostAction.Mspaint)
                    {
                        m.Close();
                        m = null;
                        Common.OpenImage(tempFile);
                        toolTipText = string.Format(
                            CultureInfo.CurrentCulture,
                            "{0} {1} from {2} is in Mspaint.",
                            sizeText,
                            Path.GetFileName(tempFile),
                            remoteMachine);
                    }
                }

                if (!string.IsNullOrWhiteSpace(toolTipText))
                {
                    Common.ShowToolTip(toolTipText, 5000, ToolTipIcon.Info, Setting.Values.ShowClipNetStatus);
                }

                Common.DoSomethingInUIThread(() =>
                {
                    Common.MainForm.UpdateNotifyIcon();
                });

                CloseDestinationFile();
            }
        }
        catch (ThreadAbortException)
        {
            Logger.Log("The current thread is being aborted (3).");
            s.Close();
            CloseDestinationFile();

            return;
        }
        catch (Exception e)
        {
            if (action == ClipboardPostAction.Other) ClipboardActivity.Record(route, e.GetType().Name, 0, started);
            transfer?.Fail(e);
            if (e is IOException)
            {
                string log = $"{nameof(ReceiveAndProcessClipboardData)}: Exception accessing the socket: {e.InnerException?.GetType()}/{e.Message}. (This is expected when the remote machine closes the connection during desktop switch or reconnection.)";
                Logger.Log(log);
            }
            else
            {
                Logger.Log(e);
            }

            Common.SetToggleIcon(new int[Common.TOGGLE_ICONS_SIZE]
            {
                Common.ICON_BIG_CLIPBOARD,
                -1, Common.ICON_BIG_CLIPBOARD, -1,
            });
            Common.ShowToolTip(e.Message, 1000, ToolTipIcon.Info, Setting.Values.ShowClipNetStatus);
            CloseDestinationFile();

            return;
        }

        finally
        {
            try { CloseDestinationFile(); }
            finally
            {
                try { s.Close(); }
                finally { transfer?.Dispose(); }
            }
        }
    }

    internal static bool ExecuteClipboardReceive(Action receiveAction, int waitMilliseconds)
    {
        if (!ClipboardReceiveGate.Wait(waitMilliseconds))
        {
            return false;
        }

        try
        {
            receiveAction();
            return true;
        }
        finally
        {
            ClipboardReceiveGate.Release();
        }
    }

    internal static bool HasExpectedReceivedDataLength(Stream destination, long expectedLength)
    {
        return destination.Length == expectedLength;
    }

    internal static int WriteReceivedData(Stream destination, byte[] buffer, int bytesReceived, long expectedLength, ref long receivedCount)
    {
        receivedCount += bytesReceived;

        if (receivedCount > expectedLength)
        {
            bytesReceived -= (int)(receivedCount - expectedLength);
        }

        destination.Write(buffer, 0, bytesReceived);
        return bytesReceived;
    }

    internal static bool ShakeHand(ref string remoteName, Socket s, out Stream enStream, out Stream deStream, ref bool clientPushData, ref ClipboardPostAction postAction)
    {
        const int CLIPBOARD_HANDSHAKE_TIMEOUT = 30;
        s.ReceiveTimeout = s.SendTimeout = CLIPBOARD_HANDSHAKE_TIMEOUT * 1000;
        s.NoDelay = true;
        s.SendBufferSize = s.ReceiveBufferSize = 1024000;

        bool handShaken = false;
        enStream = deStream = null;

        try
        {
            DATA package = new()
            {
                Type = clientPushData ? PackageType.ClipboardPush : PackageType.Clipboard,
                PostAction = postAction,
                Src = Common.MachineID,
                MachineName = Common.MachineName,
            };

            byte[] buf = new byte[Package.PACKAGE_SIZE_EX];

            NetworkStream ns = new(s);
            enStream = Encryption.GetEncryptedStream(ns);
            Common.SendOrReceiveARandomDataBlockPerInitialIV(enStream);
            Logger.LogDebug($"{nameof(ShakeHand)}: Writing header package.");
            enStream.Write(package.Bytes, 0, Package.PACKAGE_SIZE_EX);

            Logger.LogDebug($"{nameof(ShakeHand)}: Sent: clientPush={clientPushData}, postAction={postAction}.");

            deStream = Encryption.GetDecryptedStream(ns);
            Common.SendOrReceiveARandomDataBlockPerInitialIV(deStream, false);

            Logger.LogDebug($"{nameof(ShakeHand)}: Reading header package.");

            int bytesReceived = deStream.ReadEx(buf, 0, Package.PACKAGE_SIZE_EX);
            package.Bytes = buf;

            string name = "Unknown";

            if (bytesReceived == Package.PACKAGE_SIZE_EX)
            {
                if (package.Type is PackageType.Clipboard or PackageType.ClipboardPush)
                {
                    name = remoteName = package.MachineName;

                    Logger.LogDebug($"{nameof(ShakeHand)}: Connection from {name}:{package.Src}");

                    if (MachineStuff.MachinePool.ResolveID(name) == package.Src && Common.IsConnectedTo(package.Src))
                    {
                        clientPushData = package.Type == PackageType.ClipboardPush;
                        postAction = package.PostAction;
                        handShaken = true;
                        Logger.LogDebug($"{nameof(ShakeHand)}: Received: clientPush={clientPushData}, postAction={postAction}.");
                    }
                    else
                    {
                        Logger.LogDebug($"{nameof(ShakeHand)}: No active connection to the machine: {name}.");
                    }
                }
                else
                {
                    Logger.LogDebug($"{nameof(ShakeHand)}: Unexpected package type: {package.Type}.");
                }
            }
            else
            {
                Logger.LogDebug($"{nameof(ShakeHand)}: BytesTransferred != PACKAGE_SIZE_EX: {bytesReceived}");
            }

            if (!handShaken)
            {
                string msg = $"Clipboard connection rejected: {name}:{remoteName}/{package.Src}\r\n\r\nMake sure you run the same version in all machines.";
                Logger.Log(msg);
                Common.ShowToolTip(msg, 3000, ToolTipIcon.Warning);
                Common.SetToggleIcon(new int[Common.TOGGLE_ICONS_SIZE] { Common.ICON_BIG_CLIPBOARD, -1, -1, -1 });
            }
        }
        catch (ThreadAbortException)
        {
            Logger.Log($"{nameof(ShakeHand)}: The current thread is being aborted.");
            s.Close();
        }
        catch (Exception e)
        {
            if (e is IOException)
            {
                string log = $"{nameof(ShakeHand)}: Exception accessing the socket: {e.InnerException?.GetType()}/{e.Message}. (This is expected when the remote machine closes the connection during desktop switch or reconnection.)";
                Logger.Log(log);
            }
            else
            {
                Logger.Log(e);
            }

            Common.SetToggleIcon(new int[Common.TOGGLE_ICONS_SIZE]
            {
                Common.ICON_BIG_CLIPBOARD,
                -1, Common.ICON_BIG_CLIPBOARD, -1,
            });
            Common.MainForm.UpdateNotifyIcon();
            Common.ShowToolTip(e.Message + "\r\n\r\nMake sure you run the same version in all machines.", 1000, ToolTipIcon.Warning, Setting.Values.ShowClipNetStatus);
        }

        return handShaken;
    }

    internal static TcpClient ConnectToRemoteClipboardSocket(string remoteMachine, System.Threading.CancellationToken cancellation = default)
    {
        TcpClient clipboardTcpClient;
        clipboardTcpClient = new TcpClient(AddressFamily.InterNetworkV6);
        clipboardTcpClient.Client.DualMode = true;

        try
        {
            SocketStuff sk = Common.Sk;

            if (sk != null)
            {
                Common.DoSomethingInUIThread(() => Common.MainForm.ChangeIcon(Common.ICON_SMALL_CLIPBOARD));

                System.Net.IPAddress ip = Common.GetConnectedClientSocketIPAddressFor(remoteMachine);
                Logger.LogDebug($"{nameof(ConnectToRemoteClipboardSocket)}Connecting to {remoteMachine}:{ip}:{sk.TcpPort}...");

                ConnectWithTimeout(token =>
                {
                    if (ip != null) clipboardTcpClient.ConnectAsync(ip, sk.TcpPort, token).GetAwaiter().GetResult();
                    else clipboardTcpClient.ConnectAsync(remoteMachine, sk.TcpPort, token).GetAwaiter().GetResult();
                }, cancellation);

                Logger.LogDebug($"Connected from {clipboardTcpClient.Client.LocalEndPoint}. Getting data...");
                return clipboardTcpClient;
            }
            else
            {
                throw new ExpectedSocketException($"{nameof(ConnectToRemoteClipboardSocket)}: No longer connected.");
            }
        }
        catch
        {
            clipboardTcpClient.Dispose();
            throw;
        }
    }

    internal static void ConnectWithTimeout(Action<System.Threading.CancellationToken> connect,
        System.Threading.CancellationToken cancellation = default, TimeSpan? timeout = null)
    {
        using var deadline = System.Threading.CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(timeout ?? TimeSpan.FromSeconds(10));
        try { cancellation.ThrowIfCancellationRequested(); connect(deadline.Token); }
        catch (OperationCanceledException error) when (deadline.IsCancellationRequested && !cancellation.IsCancellationRequested)
        {
            throw new IOException("The file-transfer connection timed out while connecting to the other PC.", error);
        }
    }

    private static void SetClipboardData(byte[] data, ReceivedCopy receipt)
    {
        if (data == null || data.Length <= 0)
        {
            Logger.Log("data is null or empty!");
            return;
        }

        if (data.Length > 1024000)
        {
            Common.ShowToolTip(
                string.Format(
                    CultureInfo.CurrentCulture,
                    "Decompressing {0} clipboard data ...",
                    (data.Length / 1024).ToString(CultureInfo.CurrentCulture) + "KB"),
                5000,
                ToolTipIcon.Info,
                Setting.Values.ShowClipNetStatus);
        }

        if (!Setting.Values.ShareClipboard) return;
        string st = ClipboardTextDecoder.Decode(data);

        if (!receipt.Current) { receipt.Failed(ClipboardIssue.DuringDecode); return; }
        // The usual single-format text does not need Split plus a second
        // full-size substring. Keep the original multi-format reader below.
        if (st.StartsWith("TXT", StringComparison.Ordinal) && st.IndexOf(TEXT_TYPE_SEP, StringComparison.Ordinal) == st.Length - TEXT_TYPE_SEP.Length
            && st.Length > 3 + TEXT_TYPE_SEP.Length)
        {
            string text = st.Substring(3, st.Length - 3 - TEXT_TYPE_SEP.Length);
            ClipboardTrial.TrySample(st, out var selection, requireWindow: receipt.Delivery == null);
            if (receipt.Delivery is { Test: > 0 } test && test.Test != selection.Token)
            {
                receipt.Failed(ClipboardIssue.Marker);
                return;
            }
            SetPlainText(text, receipt.Decoded(), selection);
            return;
        }
        int textTypeCount = 0;
        string[] texts = st.Split(new string[] { TEXT_TYPE_SEP }, StringSplitOptions.RemoveEmptyEntries);
        string tmp;
        DataObject data1 = new();

        foreach (string txt in texts)
        {
            if (string.IsNullOrEmpty(txt.Trim(NullSeparator)))
            {
                continue;
            }

            tmp = txt.Length >= 3 ? txt[3..] : txt;

            if (txt.StartsWith("RTF", StringComparison.CurrentCultureIgnoreCase))
            {
                Logger.LogDebug(((double)tmp.Length / 1024).ToString("0.00", CultureInfo.InvariantCulture) + "KB of RTF <-");
                data1.SetData(DataFormats.Rtf, tmp);
            }
            else if (txt.StartsWith("HTM", StringComparison.CurrentCultureIgnoreCase))
            {
                Logger.LogDebug(((double)tmp.Length / 1024).ToString("0.00", CultureInfo.InvariantCulture) + "KB of HTM <-");
                data1.SetData(DataFormats.Html, tmp);
            }
            else if (txt.StartsWith("TXT", StringComparison.CurrentCultureIgnoreCase))
            {
                Logger.LogDebug(((double)tmp.Length / 1024).ToString("0.00", CultureInfo.InvariantCulture) + "KB of TXT <-");
                data1.SetData(DataFormats.UnicodeText, tmp);
            }
            else
            {
                if (textTypeCount == 0)
                {
                    Logger.LogDebug(((double)txt.Length / 1024).ToString("0.00", CultureInfo.InvariantCulture) + "KB of UNI <-");
                    data1.SetData(DataFormats.UnicodeText, txt);
                }

                Logger.Log("Invalid clipboard format received!");
            }

            textTypeCount++;
        }

        if (textTypeCount > 0)
        {
            ClipboardTrial.TrySample(st, out var sample, requireWindow: receipt.Delivery == null);
            SetDataObject(data1, receipt.Decoded(), sample);
        }
    }

    // Do not release the Windows clipboard between the last sequence
    // comparison and publishing Unicode text. The controller gate also
    // orders our own offers. Never pump UI events or sleep with either held.
    private static void SetPlainText(string text, ReceivedCopy receipt, ClipboardSample sample) =>
        Common.DoSomethingInUIThread(() => CommitPlainText(text, receipt, sample));

    private static async void CommitPlainText(string text, ReceivedCopy receipt, ClipboardSample sample)
    {
        double start = ProbeHistory.Clock;
        int attempts = 0;
        try
        {
            while (true)
            {
                lock (copyGate)
                {
                    if (!receipt.Current) { receipt.Failed(); return; }
                    if (Common.MainForm is not { IsHandleCreated: true, IsDisposed: false } form)
                    {
                        receipt.Failed(ClipboardIssue.Windows);
                        return;
                    }
                    try
                    {
                        if (!TryWritePlain(form.Handle, text, receipt.Stamp.Sequence, out uint written))
                        {
                            receipt.Failed(ClipboardIssue.BeforeWrite);
                            return;
                        }
                        receipt.Written(sample, start, written, attempts);
                        return;
                    }
                    catch (ExternalException)
                    {
                        // If an attempt changed anything it must never be
                        // repeated, even if this process still owns the data.
                        if (!receipt.Current) { receipt.Failed(ClipboardIssue.DuringWrite); return; }
                        if (attempts == 8) { receipt.Failed(ClipboardIssue.Busy); return; }
                    }
                }
                await Task.Delay(Math.Min(48, 4 << attempts++));
            }
        }
        catch (Exception error)
        {
            receipt.Failed(error is OutOfMemoryException ? ClipboardIssue.Memory : ClipboardIssue.Windows);
            ClipboardActivity.Record(receipt.Route, error.GetType().Name, receipt.Bytes, start);
        }
    }

    private static bool WriteReceivedOnce(DataObject data, ReceivedCopy receipt, ClipboardSample sample, double start)
    {
        // Disable WinForms' internal retries. Recheck both selection order
        // and the OS sequence on every attempt after a busy clipboard.
        if (TryCommitIncoming(() => receipt.Current,
            () => SystemClipboard.SetDataObject(data, true, 0, 0),
            () => receipt.Written(sample, start))) return true;
        receipt.Failed();
        return false;
    }

    private static void SetImage(Image image, ReceivedCopy receipt, ClipboardSample sample = default)
    {
        Common.DoSomethingInUIThread(() =>
        {
            try
            {
                if (!receipt.Current) { receipt.Failed(); return; }
                var data = new DataObject();
                data.SetImage(image);
                double start = ProbeHistory.Clock;
                _ = IpcChannelHelper.Retry(
                    nameof(SystemClipboard.SetDataObject),
                    () => WriteReceivedOnce(data, receipt, sample, start),
                    (log) => Logger.TelemetryLogTrace(log, SeverityLevel.Information),
                    () => Clipboard.LastClipboardEventTime = Common.GetTick());
            }
            catch (ExternalException e)
            {
                receipt.Failed(ClipboardIssue.Busy);
                Logger.Log(e);
            }
            catch (ThreadStateException e)
            {
                receipt.Failed(ClipboardIssue.Windows);
                Logger.Log(e);
            }
            catch (ArgumentNullException e)
            {
                receipt.Failed(ClipboardIssue.Windows);
                Logger.Log(e);
            }
            finally { image.Dispose(); }
        });
    }

    internal static void SetText(string text)
    {
        Common.DoSomethingInUIThread(() =>
        {
            try
            {
                _ = IpcChannelHelper.Retry(
                    nameof(SystemClipboard.SetText),
                    () =>
                {
                    SystemClipboard.SetText(text);
                    RecordWrite();
                    return true;
                },
                    (log) => Logger.TelemetryLogTrace(log, SeverityLevel.Information),
                    () => Clipboard.LastClipboardEventTime = Common.GetTick());
            }
            catch (ExternalException e)
            {
                Logger.Log(e);
            }
            catch (ThreadStateException e)
            {
                Logger.Log(e);
            }
            catch (ArgumentNullException e)
            {
                Logger.Log(e);
            }
        });
    }

    private static void SetDataObject(DataObject dataObject, ReceivedCopy receipt, ClipboardSample sample)
    {
        Common.DoSomethingInUIThread(() =>
        {
            try
            {
                if (!receipt.Current) { receipt.Failed(); return; }
                double start = ProbeHistory.Clock;
                _ = IpcChannelHelper.Retry(nameof(SystemClipboard.SetDataObject),
                    () => WriteReceivedOnce(dataObject, receipt, sample, start),
                    message => Logger.Log(message));
            }
            catch (ExternalException e)
            {
                receipt.Failed(ClipboardIssue.Busy);
                ClipboardActivity.Record(receipt.Route, "Windows busy", receipt.Bytes, receipt.Start);
                string dataFormats = string.Join(",", dataObject.GetFormats());
                Logger.Log($"{e.Message}: {dataFormats}");
            }
            catch (ThreadStateException e)
            {
                receipt.Failed(ClipboardIssue.Windows);
                Logger.Log(e);
            }
            catch (ArgumentNullException e)
            {
                receipt.Failed(ClipboardIssue.Windows);
                Logger.Log(e);
            }
        });
    }
}
