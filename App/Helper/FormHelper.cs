// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Forms;

#if PORTABLE_SINGLE_FILE
using NativeMethods = MouseWithoutBorders.HelperHost.NativeMethods;
using Program = MouseWithoutBorders.HelperHost.Program;
#endif

namespace MouseWithoutBorders
{
    public partial class FormHelper : System.Windows.Forms.Form
    {
        private readonly List<FocusArea> focusZone = new();
        private readonly Lock bmScreenLock = new();
        private long lastClipboardEventTime;
        private uint lastSequence;

        private IClipboardHelper remoteClipboardHelper;
        private const string TEXT_TYPE_SEP = "{4CFF57F7-BEDD-43d5-AE8F-27A61E886F2F}";

        internal const int MAX_TEXT_SIZE = Core.ClipboardTextDecoder.MaxCharacters;
        private const int MAX_IMAGE_SIZE = 50 * 1024 * 1024;

        private struct FocusArea
        {
            internal RectangleF Rec;
            internal Color Color;

            internal FocusArea(RectangleF rec, Color color)
            {
                Rec = rec;
                Color = color;
            }
        }

        private Point focus1 = Point.Empty;
        private Point focus2 = Point.Empty;

        public FormHelper()
        {
            remoteClipboardHelper = IpcHelper.CreateIpcClient();

            if (remoteClipboardHelper == null)
            {
                QuitDueToCommunicationError();
                return;
            }

            SetDPIAwareness();
            InitializeComponent();
            lastClipboardEventTime = GetTick();
            ClipboardMMHelper.HookClipboard(this);
        }

        private void SetDPIAwareness()
        {
            int setProcessDpiAwarenessResult = -1;

            try
            {
                setProcessDpiAwarenessResult = NativeMethods.SetProcessDpiAwareness(2);
                SendLog(string.Format(CultureInfo.InvariantCulture, "SetProcessDpiAwareness: {0}.", setProcessDpiAwarenessResult));
            }
            catch (DllNotFoundException)
            {
                SendLog("SetProcessDpiAwareness is unsupported in Windows 7 and lower.");
            }
            catch (Exception e)
            {
                SendLog(e.ToString());
            }

            try
            {
                if (setProcessDpiAwarenessResult != 0)
                {
                    SendLog(string.Format(CultureInfo.InvariantCulture, "SetProcessDPIAware: {0}.", NativeMethods.SetProcessDPIAware()));
                }
            }
            catch (Exception e)
            {
                SendLog(e.ToString());
            }
        }

        private bool quitDueToCommunicationError;

        private void QuitDueToCommunicationError()
        {
            if (!quitDueToCommunicationError)
            {
                quitDueToCommunicationError = true;

                // A block here prevents the parent from ever retrying the helper.
                // Let it exit even if the main window is busy or already gone.
                Debug.WriteLine("MWB clipboard helper lost its local connection.");
                Process.GetCurrentProcess().Kill();
            }
        }

        private void FormHelper_DragEnter(object sender, DragEventArgs e)
        {
            int ticket = Core.DragDrop.RemoteTicket(Handle);
            if (ticket != 0)
            {
                // Keep this target under the pointer until the native button is
                // released. Explorer must never drop onto the folder behind us.
                e.Effect = DragDropEffects.None;
                try
                {
                    var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                    remoteClipboardHelper.CaptureRemoteDrag(ticket, paths ?? Array.Empty<string>());
                }
                catch (Exception ex) { SendLog("Remote file drag unavailable: " + ex.Message); }
                return;
            }
            object o = e.Data.GetData(DataFormats.FileDrop);

            if (o != null)
            {
                e.Effect = DragDropEffects.Copy;
                Array ar = (string[])o;

                if (ar.Length > 0)
                {
                    string fileName = ar.GetValue(0).ToString();
                    Hide();

                    try
                    {
                        remoteClipboardHelper.SendDragFiles((string[])o);
                    }
                    catch (Exception ex)
                    {
                        EventLogger.LogEvent("FormHelper_DragEnter: " + ex.Message, EventLogEntryType.Error);
                        QuitDueToCommunicationError();
                    }
                }
            }
        }

        private int lastTimerTicket;

        private void TimerHelper_Tick(object sender, EventArgs e)
        {
            lock (bmScreenLock)
            {
                if (picScr == null)
                {
                    // A previous drag may have left a tick queued. Give the
                    // current probe a full interval before fallback cleanup.
                    int ticket = Core.DragDrop.RemoteTicket(Handle);
                    if (ticket != 0 && ticket != lastTimerTicket)
                    {
                        lastTimerTicket = ticket;
                        return;
                    }
                    timerHelper.Stop();
                    if (ticket != 0) Core.DragDrop.ForgetRemoteTarget(Handle);
                    Hide();
                }
            }
        }

        private void FormHelper_Shown(object sender, EventArgs e)
        {
            timerHelper.Start(); // To be sure.
            Hide();
        }

        internal void SendLog(string log)
        {
            try
            {
                EventLogger.LogEvent(log, EventLogEntryType.Warning);
            }
            catch (Exception e)
            {
                EventLogger.LogEvent(log + " ==> SendLog Exception: " + e.Message, EventLogEntryType.Warning);
            }
        }

        private long GetTick() // ms
        {
            return Environment.TickCount64;
        }

        internal static string GetClipboardText()
        {
            var ignored = default(Core.ClipboardCapture);
            return GetClipboardText(null, ref ignored);
        }

        internal static string GetClipboardText(IDataObject snapshot, ref Core.ClipboardCapture details)
        {
            // Only read standard text formats. Never request custom marker data.
            string Read(TextDataFormat format, string name)
            {
                if (snapshot == null) return ClipboardMMHelper.GetText(format);
                return snapshot.GetDataPresent(name, false) ? snapshot.GetData(name, false) as string : null;
            }
            double start = Core.ProbeHistory.Clock;
            string plain = Read(TextDataFormat.UnicodeText, DataFormats.UnicodeText);
            double plainDone = Core.ProbeHistory.Clock;
            string rich = Read(TextDataFormat.Rtf, DataFormats.Rtf);
            double richDone = Core.ProbeHistory.Clock;
            string html = Read(TextDataFormat.Html, DataFormats.Html);
            double htmlDone = Core.ProbeHistory.Clock;

            // Count the actual UTF-16 envelope including rich formats before joining.
            static long Size(string text) => string.IsNullOrEmpty(text) ? 0 : 3L + text.Length + TEXT_TYPE_SEP.Length;
            if (Size(plain) + Size(rich) + Size(html) > MAX_TEXT_SIZE) return null;
            string wire = string.Concat(string.IsNullOrEmpty(plain) ? null : "TXT" + plain + TEXT_TYPE_SEP,
                string.IsNullOrEmpty(rich) ? null : "RTF" + rich + TEXT_TYPE_SEP,
                string.IsNullOrEmpty(html) ? null : "HTM" + html + TEXT_TYPE_SEP);
            details = details with { PlainMs = plainDone - start, RtfMs = richDone - plainDone,
                HtmlMs = htmlDone - richDone, AssembleMs = Core.ProbeHistory.Clock - htmlDone };
            return wire;
        }

        internal static ClipboardMMHelper.SharedContent ReadContent(ref Core.ClipboardCapture details, out IDataObject snapshot)
        {
            snapshot = null;
            if (details.Mode is "Snapshot" or "Deferred" or "Queued")
            {
                double started = Core.ProbeHistory.Clock;
                snapshot = System.Windows.Forms.Clipboard.GetDataObject();
                details = details with { SnapshotMs = Core.ProbeHistory.Clock - started };
                // A queued read may need the normal Windows reader. It must
                // check FileDrop first, just as it would for a fresh copy.
                if (snapshot == null && details.Mode != "Queued") return ClipboardMMHelper.SharedContent.LocalOnly;
            }
            return ClipboardMMHelper.ShareableContent(ref details, snapshot);
        }

        internal static Image ReadImage(ref Core.ClipboardCapture details, out double capturedAt)
        {
            double started = Core.ProbeHistory.Clock;
            var image = ClipboardMMHelper.GetImage();
            capturedAt = Core.ProbeHistory.Clock;
            details = details with { ImageMs = capturedAt - started };
            return image;
        }

        internal static void SendCapturedText(IClipboardHelper helper, uint sequence, string text, Core.ClipboardCapture details)
        {
            double capturedAt = Core.ProbeHistory.Clock;
            Core.ClipboardTrial.TrySample(text, out var trial, requireWindow: false);
            double begin = Core.ProbeHistory.Clock;
            int ticket = helper.BeginText(sequence, text.Length, trial.Token).GetAwaiter().GetResult();
            details = details with { BeginTextMs = Core.ProbeHistory.Clock - begin };
            if (ticket == 0 || sequence != Core.Clipboard.GetClipboardSequenceNumber()) return;
            double start = Core.ProbeHistory.Clock;
            byte[] packed = Core.Clipboard.CompressText(text, fast: ticket > 0);
            double now = Core.ProbeHistory.Clock;
            if (sequence != Core.Clipboard.GetClipboardSequenceNumber()) return;
            if (trial.Token > 0)
                helper.PackedTextTimed(sequence, Math.Abs(ticket), packed, capturedAt, now - start, now,
                    trial.Token, details.Mode, details.ToArray());
            else
                helper.PackedText(sequence, Math.Abs(ticket), packed, capturedAt, now - start, now);
        }

        internal static async System.Threading.Tasks.Task<string> ComparisonModeAsync(IClipboardHelper helper, uint sequence)
        {
            try
            {
                string mode = await helper.CaptureMode(sequence).WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
                if (mode == "Deferred") await System.Threading.Tasks.Task.Delay(3).ConfigureAwait(false);
                return mode is "Snapshot" or "Deferred" or "Queued" or "Ignore" ? mode : "Classic";
            }
            catch (Exception ex)
            {
                Debug.WriteLine("Clipboard comparison unavailable: " + ex.GetType().Name);
                return "Classic";
            }
        }

        // Return from the clipboard notification before waiting for the controller.
        // Its SetDataObject call may still be completing on the other process's STA.
        private async System.Threading.Tasks.Task ReadQueuedAsync(uint sequence, Core.ClipboardCapture details, double choiceAt)
        {
            string mode = await ComparisonModeAsync(remoteClipboardHelper, sequence).ConfigureAwait(false);
            if (mode == "Ignore") return;
            try
            {
                _ = BeginInvoke((Action)(() =>
                {
                    if (IsDisposed || lastSequence != sequence || sequence != Core.Clipboard.GetClipboardSequenceNumber()) return;
                    try
                    {
                        ReadSelection(sequence, details with { Mode = mode, ModeMs = Core.ProbeHistory.Clock - choiceAt });
                    }
                    catch (Exception ex) when (ex is System.Runtime.InteropServices.ExternalException
                        or InvalidOperationException or ArgumentException or System.IO.IOException
                        or System.Runtime.Serialization.SerializationException or NotSupportedException)
                    {
                        // Some third-party clipboard providers expose delayed formats
                        // that cannot be read through one IDataObject. Keep the
                        // normal reader and its retries available as a fallback.
                        if (mode != "Queued" || lastSequence != sequence ||
                            sequence != Core.Clipboard.GetClipboardSequenceNumber()) return;
                        try { ReadSelection(sequence, details with { Mode = "Classic" }); }
                        catch (Exception retry) { Debug.WriteLine("Clipboard unavailable: " + retry.GetType().Name); }
                    }
                }));
            }
            catch (InvalidOperationException) when (IsDisposed || Disposing || !IsHandleCreated) { }
        }

#pragma warning disable CA2213 // Disposing is done by ComponentResourceManager
        private Image bmScreen;
        private Point startOrg;
        private Point start;
        private Point stop;
        private PictureBox left;
        private PictureBox top;
        private PictureBox right;
        private PictureBox bottom;
        private PictureBox picScr;
#pragma warning restore CA2213
        private int customScreenCaptureInProgress;
        private int screenLeft;
        private int screenTop;

        private void ReadSelection(uint sequence, Core.ClipboardCapture details)
        {
            bool Current() => lastSequence == sequence && sequence == Core.Clipboard.GetClipboardSequenceNumber();
            ByteArrayOrString? data = null;
            double imageRead = 0, encoded = 0;
            int imageToken = 0;
            var content = ReadContent(ref details, out var snapshot);
            if (!Current()) return;
            if (content == ClipboardMMHelper.SharedContent.Text)
            {
                string captured = GetClipboardText(snapshot, ref details);
                if (!string.IsNullOrEmpty(captured)) data = captured;
                else if (captured == null) SendLog("Clipboard text exceeds the shared text limit.");
            }
            else if (content == ClipboardMMHelper.SharedContent.Image)
            {
                using MemoryStream ms = new();
                using Image im = ReadImage(ref details, out imageRead);
                if (!Current()) return;
                if (im == null) SendLog("ClipboardMMHelper image (GetImage) is null.");
                else
                {
                    if (im is Bitmap bitmap && Core.ClipboardPicture.TrySample(bitmap, out var picture))
                        imageToken = picture.Token;
                    im.Save(ms, ImageFormat.Png);
                    encoded = Core.ProbeHistory.Clock - imageRead;
                    if (ms.Length == 0) SendLog("ClipboardMMHelper image is 0 in length.");
                    else if (ms.Length > MAX_IMAGE_SIZE)
                        SendLog("Image from clipboard, image too big: " + ms.Length.ToString(CultureInfo.InvariantCulture));
                    else data = ms.ToArray();
                }
            }

            // A retry can pump a newer clipboard message.
            if (!Current()) return;
            try
            {
                if (!data.HasValue) remoteClipboardHelper.InvalidateCopy(sequence);
                else if (data.Value.IsString)
                    SendCapturedText(remoteClipboardHelper, sequence, data.Value.GetString(), details);
                else if (imageToken > 0)
                    remoteClipboardHelper.PackedImageTimed(sequence, data.Value.GetByteArray(), imageToken,
                        imageRead, encoded, Core.ProbeHistory.Clock, details.Mode, details.ToArray());
                else
                    remoteClipboardHelper.PackedImage(sequence, data.Value.GetByteArray(), imageToken,
                        imageRead, encoded, Core.ProbeHistory.Clock);
            }
            catch (Exception ex)
            {
                EventLogger.LogEvent("WM_DRAWCLIPBOARD: " + ex.Message, EventLogEntryType.Error);
                QuitDueToCommunicationError();
            }
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_DRAWCLIPBOARD = 0x0308;
            const int WM_CHANGECBCHAIN = 0x030D;
            const int WM_CLIPBOARDUPDATE = 0x031D;

            switch (m.Msg)
            {
                case WM_DRAWCLIPBOARD:
                case WM_CLIPBOARDUPDATE:
                    double notifiedAt = Core.ProbeHistory.Clock;
                    ClipboardMMHelper.PassMessageToTheNextViewer(m);

                    uint sequence = Core.Clipboard.GetClipboardSequenceNumber();
                    if (sequence != 0 && lastSequence == sequence) return;
                    lastSequence = sequence;

                    if (customScreenCaptureInProgress > 0)
                    {
                        // 10 secs timeout for a failed capture.
                        if (GetTick() - lastClipboardEventTime < 10000)
                        {
                            return;
                        }
                        else
                        {
                            customScreenCaptureInProgress = 0;
                        }
                    }

                    lastClipboardEventTime = GetTick();

                    double choiceAt = Core.ProbeHistory.Clock;
                    var details = new Core.ClipboardCapture("Classic", notifiedAt, choiceAt - notifiedAt);
                    // All reads are posted after the notification, including the
                    // two unmarked comparison arms. The actual clipboard item
                    // is still inspected on the STA, with its sequence checked.
                    if (sequence != 0)
                        _ = ReadQueuedAsync(sequence, details, choiceAt);
                    else
                        ReadSelection(sequence, details with { ModeMs = Core.ProbeHistory.Clock - choiceAt });
                    break;

                case WM_CHANGECBCHAIN:
                    if (!ClipboardMMHelper.UpdateNextClipboardViewer(m))
                    {
                        ClipboardMMHelper.PassMessageToTheNextViewer(m);
                    }

                    break;

                case 0x401:
                    screenLeft = 0;
                    screenTop = 0;

                    foreach (Screen s in Screen.AllScreens)
                    {
                        if (s.Bounds.Left < screenLeft)
                        {
                            screenLeft = s.Bounds.Left;
                        }

                        if (s.Bounds.Top < screenTop)
                        {
                            screenTop = s.Bounds.Top;
                        }
                    }

                    customScreenCaptureInProgress = 1;
                    lastClipboardEventTime = GetTick();
                    SendLog("**************************************************\r\nScreen capture triggered.");
                    m.Result = new IntPtr(1);
                    break;

                case 0x406:
                    if (m.Msg == 0x406)
                    {
                        lock (bmScreenLock)
                        {
                            bmScreen = null;

                            for (int i = 0; i < 30; i++)
                            {
                                Thread.Sleep(100);

                                if (ClipboardMMHelper.ContainsImage())
                                {
                                    bmScreen = ClipboardMMHelper.GetImage();
                                    customScreenCaptureInProgress = 1;
                                    break;
                                }
                            }

                            if (bmScreen == null)
                            {
                                customScreenCaptureInProgress = 0;
                                SendLog("No image found in the clipboard.");
                            }
                            else
                            {
                                Opacity = 1;
                                picScr = new PictureBox();
                                picScr.Dock = DockStyle.Fill;
                                picScr.SizeMode = PictureBoxSizeMode.StretchImage;
                                picScr.Image = bmScreen;
                                picScr.Refresh();
                                Controls.Add(picScr);
                                AssignEventHandlers(picScr);
                            }
                        }
                    }

                    MouseMoveHandler();
                    break;

                case 0x407:
                    Program.DotForm.SetPosition(m.WParam.ToInt32(), m.LParam.ToInt32());
                    Program.DotForm.TopMost = true;
                    Program.DotForm.Show();
                    // Request focus directly. Do not pump nested messages
                    // or synthesize input when Windows refuses activation.
                    m.Result = Program.DotForm.Visible && SetForeGround() ? new IntPtr(1) : IntPtr.Zero;
                    break;

                case 0x408:
                    Program.DotForm.Hide();
                    break;

                case 0x400:
                    m.Result = Handle;
                    break;

                case SharedConst.END_REMOTE_DRAG:
                    if (Core.DragDrop.RemoteTicket(Handle) == m.WParam.ToInt32() && m.WParam != IntPtr.Zero)
                    {
                        timerHelper.Stop();
                        Core.DragDrop.ForgetRemoteTarget(Handle);
                        Hide();
                    }
                    break;

                case SharedConst.QUIT_CMD:
                    Process.GetCurrentProcess().Kill();
                    break;

                default:
                    base.WndProc(ref m);
                    break;
            }
        }

        private bool SetForeGround()
        {
            string logTag = nameof(SetForeGround);
            IntPtr foreGroundWindow = NativeMethods.GetForegroundWindow();

            if (foreGroundWindow == Program.DotForm.Handle)
            {
                SendLog($"{logTag}.Foreground window is already the dot form: {foreGroundWindow}.");
                return true;
            }

            Program.DotForm.Activate();

            bool setForegroundWindow = NativeMethods.SetForegroundWindow(Program.DotForm.Handle);
            SendLog($"{logTag}.{nameof(NativeMethods.SetForegroundWindow)}({Program.DotForm.Handle}) returned: {setForegroundWindow}.");

            return LogForeGroundWindow(logTag);
        }

        private bool LogForeGroundWindow(string logTag)
        {
            IntPtr foreGroundWindow = NativeMethods.GetForegroundWindow();

            if (foreGroundWindow == Program.DotForm.Handle)
            {
                SendLog($"{logTag}.Foreground window is now the dot form: {Program.DotForm.Handle}.");
                return true;
            }
            else
            {
                SendLog($"{logTag}.Foreground window is: [{foreGroundWindow}].");
                return false;
            }
        }

        private void AssignEventHandlers(PictureBox p)
        {
            p.MouseDown += new System.Windows.Forms.MouseEventHandler(FormHelper_MouseDown);
            p.MouseMove += new System.Windows.Forms.MouseEventHandler(FormHelper_MouseMove);
            p.MouseUp += new System.Windows.Forms.MouseEventHandler(FormHelper_MouseUp);
        }

        private void MouseMoveHandler()
        {
            lock (bmScreenLock)
            {
                if (bmScreen != null && Opacity == 1)
                {
                    focusZone.Clear();
                    TopMost = true;
                    Show();

                    startOrg = new Point(MousePosition.X - screenLeft, MousePosition.Y - screenTop);

                    if (left == null)
                    {
                        left = new PictureBox();
                        left.BackColor = Color.Red;
                        Controls.Add(left);
                        left.BringToFront();
                        AssignEventHandlers(left);
                    }

                    left.Left = startOrg.X;
                    left.Top = startOrg.Y;
                    left.Width = 2;
                    left.Height = 100;
                    left.Show();
                    left.Refresh();

                    if (top == null)
                    {
                        top = new PictureBox();
                        top.BackColor = Color.Red;
                        Controls.Add(top);
                        top.BringToFront();
                        AssignEventHandlers(top);
                    }

                    top.Left = startOrg.X;
                    top.Top = startOrg.Y;
                    top.Height = 2;
                    top.Width = 100;
                    top.Show();
                    top.Refresh();
                }
            }
        }

        private void MouseDownMoveHandler()
        {
            lock (bmScreenLock)
            {
                if (bmScreen != null && left != null && top != null)
                {
                    int x = MousePosition.X - screenLeft;
                    int y = MousePosition.Y - screenTop;

                    start = new Point(startOrg.X < x ? startOrg.X : x, startOrg.Y < y ? startOrg.Y : y);
                    stop = new Point(startOrg.X > x ? startOrg.X : x, startOrg.Y > y ? startOrg.Y : y);

                    left.Left = start.X;
                    left.Top = start.Y;
                    left.Width = 2;
                    left.Height = stop.Y - start.Y;
                    left.Show();

                    top.Left = start.X;
                    top.Top = start.Y;
                    top.Height = 2;
                    top.Width = stop.X - start.X;
                    top.Show();

                    if (right == null)
                    {
                        right = new PictureBox();
                        right.BackColor = Color.Red;
                        Controls.Add(right);
                        right.BringToFront();
                        AssignEventHandlers(right);
                    }

                    right.Left = stop.X;
                    right.Top = start.Y;
                    right.Width = 2;
                    right.Height = stop.Y - start.Y;
                    right.Show();

                    if (bottom == null)
                    {
                        bottom = new PictureBox();
                        bottom.BackColor = Color.Red;
                        Controls.Add(bottom);
                        bottom.BringToFront();
                        AssignEventHandlers(bottom);
                    }

                    bottom.Left = start.X;
                    bottom.Top = stop.Y;
                    bottom.Height = 2;
                    bottom.Width = stop.X - start.X;
                    bottom.Show();

                    TopMost = true;
                    Show();
                }
            }
        }

        private void MouseUpHandler(bool canceled = false, bool rightMouseButton = false)
        {
            lock (bmScreenLock)
            {
                MouseDownMoveHandler();
                customScreenCaptureInProgress = 0;

                if (!canceled && bmScreen != null && left != null && top != null && right != null && bottom != null
                    && stop.X - start.X > 0 && stop.Y - start.Y > 0)
                {
                    start = PointInStandardDPI(start);
                    stop = PointInStandardDPI(stop);
                    Bitmap bm = new(stop.X - start.X, stop.Y - start.Y);
                    Graphics g = Graphics.FromImage(bm);

                    try
                    {
                        g.DrawImage(bmScreen, 0, 0, new Rectangle(start, bm.Size), GraphicsUnit.Pixel);
                        g.DrawRectangle(Pens.DarkOrange, 0, 0, stop.X - start.X - 1, stop.Y - start.Y - 1);

                        foreach (FocusArea f in focusZone)
                        {
                            RectangleF rec = RectangleFInStandardDPI(f.Rec);
                            rec.X -= start.X;
                            rec.Y -= start.Y;

                            g.DrawEllipse(new Pen(f.Color, 2), rec);
                        }

                        if (rightMouseButton)
                        {
                            try
                            {
                                string tempFile = Path.GetTempPath() + Path.GetFileNameWithoutExtension(Path.GetTempFileName()) + ".png";
                                SendLog(tempFile);
                                bm.Save(tempFile, ImageFormat.Png);
                                lastClipboardEventTime = GetTick();
                                ClipboardMMHelper.SetText(tempFile);
                            }
                            catch (IOException ioException)
                            {
                                SendLog("IO!Exception!: " + ioException.Message);
                            }
                            catch (ArgumentNullException argException)
                            {
                                SendLog("ArgNull!Exception!: " + argException.Message);
                            }
                            catch (System.Runtime.InteropServices.ExternalException internalException)
                            {
                                SendLog("Internal!Exception!: " + internalException.Message);
                            }
                        }
                        else
                        {
                            lastClipboardEventTime = GetTick() - 10000;
                            ClipboardMMHelper.SetImage(bm);
                        }
                    }
                    finally
                    {
                        g.Dispose();
                        bm.Dispose();
                        bmScreen.Dispose();
                        bmScreen = null;
                    }
                }

                ShowInTaskbar = false;
                Hide();
                Controls.Clear();
                Opacity = 0.11;
                left?.Dispose();
                top?.Dispose();
                right?.Dispose();
                bottom?.Dispose();
                picScr?.Dispose();
                left = top = right = bottom = picScr = null;

                SendLog("Screen capture ended.\r\n**************************************************");
            }
        }

        private void FormHelper_FormClosed(object sender, FormClosedEventArgs e)
        {
            ClipboardMMHelper.UnhookClipboard();
        }

        private void FormHelper_LocationChanged(object sender, EventArgs e)
        {
            lock (bmScreenLock)
            {
                if (picScr == null && !timerHelper.Enabled)
                {
                    Opacity = 0.11;
                    timerHelper.Start();
                }
            }
        }

        private void FormHelper_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                MouseUpHandler(true);
            }

            if (focus1.IsEmpty)
            {
                focus1 = stop;
            }
        }

        private void FormHelper_KeyUp(object sender, KeyEventArgs e)
        {
            focus2 = stop;

            float x = Math.Min(focus1.X, focus2.X);
            float y = Math.Min(focus1.Y, focus2.Y);
            float w = Math.Abs(focus1.X - focus2.X);
            float h = Math.Abs(focus1.Y - focus2.Y);
            x -= 0.25F * w;
            y -= 0.25F * h;
            w *= 1.5F;
            h *= 1.5F;

            focusZone.Add(new FocusArea(new RectangleF(x, y, w, h), e.KeyCode == Keys.B ? Color.Blue : e.KeyCode == Keys.G ? Color.Green : Color.Red));

            focus1 = focus2 = Point.Empty;
        }

        private void FormHelper_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
            }
        }

        private void FormHelper_MouseDown(object sender, MouseEventArgs e)
        {
            SendLog("Screen capture Mouse down.");
            MouseMoveHandler();
            customScreenCaptureInProgress = 2;
        }

        private void FormHelper_MouseMove(object sender, MouseEventArgs e)
        {
            if (customScreenCaptureInProgress == 1)
            {
                MouseMoveHandler();
            }
            else if (customScreenCaptureInProgress == 2)
            {
                MouseDownMoveHandler();
            }
        }

        private void FormHelper_MouseUp(object sender, MouseEventArgs e)
        {
            MouseUpHandler(false, e.Button == MouseButtons.Right);
        }

        private Point PointInStandardDPI(Point p)
        {
            // Since the process is DPI awareness, just log and return.
            // TODO: Test in Win8/7/XP.
            SendLog(string.Format(CultureInfo.CurrentCulture, "this.Width={0}, this.Height={1}, bmScreen.Width={2}, bmScreen.Height={3}, x={4}, y={5}", Width, Height, bmScreen.Width, bmScreen.Height, p.X, p.Y));
            return p;
        }

        private RectangleF RectangleFInStandardDPI(RectangleF r)
        {
            // Since the process is DPI awareness, just return.
            return r;
        }
    }
}
