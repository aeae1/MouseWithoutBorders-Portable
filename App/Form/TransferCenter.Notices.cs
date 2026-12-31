// Licensed under the MIT license.
using System;
using System.Drawing;
using System.Linq;
using MouseWithoutBorders.Core;
using System.Threading;
using System.Windows.Forms;

namespace MouseWithoutBorders;

internal sealed partial class TransferCenter
{
    // A failed drop can lack a job and even a window. Store only the latest
    // problem and let the normal UI refresh pick it up without activating MWB.
    private sealed record FailureNotice(string Text, bool TransferError);
    private static FailureNotice pendingFailure;
    private FailureNotice displayedFailure;
    internal static bool HasTransferWarning => Volatile.Read(ref pendingFailure) != null;

    internal static bool NeedsAttention => HasTransferWarning || DurableTransfers.RecoveryError.Length != 0 ||
        DurableTransfers.Jobs.Any(job => !job.Hidden && job.State == "Error") ||
        DurableTransfers.Preparations.Any(p => !p.Hidden && p.Error.Length > 0) ||
        current?.clipboard.Entries.Values.Any(e => e.Finished && !e.Succeeded && e.Row.Error?.Length > 0) == true;

    internal static void ReportFailure(string message, bool transferError = true)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        string text = message.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (text.Length > 300) text = text[..299] + "…";
        var notice = new FailureNotice(text, transferError);
        if (notice != Volatile.Read(ref pendingFailure)) Interlocked.Exchange(ref pendingFailure, notice);
    }

    private readonly TableLayoutPanel failureBanner = new()
    {
        Dock = DockStyle.Top, RowCount = 1, ColumnCount = 2, AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink, Visible = false, Padding = new Padding(8, 4, 8, 4),
    };
    private readonly Label failureText = new()
    {
        Name = "transferFailure", UseMnemonic = false, AutoSize = true, Anchor = AnchorStyles.Left,
    };
    private readonly Button dismissFailure = new()
    {
        Name = "dismissTransferFailure", Text = "Dismiss", AutoSize = true, Anchor = AnchorStyles.Right,
    };

    private void InitializeFailureBanner()
    {
        failureBanner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        failureBanner.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        failureBanner.Controls.Add(failureText, 0, 0);
        failureBanner.Controls.Add(dismissFailure, 1, 0);
        Controls.Add(failureBanner);
        dismissFailure.Click += (_, _) =>
        {
            // An error from another transfer may have arrived between UI ticks.
            Interlocked.CompareExchange(ref pendingFailure, null, displayedFailure);
            RefreshRows();
        };
        failureBanner.SizeChanged += (_, _) =>
        {
            int width = failureBanner.ClientSize.Width - failureBanner.Padding.Horizontal
                - dismissFailure.PreferredSize.Width - dismissFailure.Margin.Horizontal - failureText.Margin.Horizontal;
            failureText.MaximumSize = new Size(Math.Max(1, width), 0);
        };
    }

    private void RefreshFailureBanner()
    {
        var message = Volatile.Read(ref pendingFailure);
        if (ReferenceEquals(displayedFailure, message)) return;
        displayedFailure = message;
        failureText.Text = message?.Text ?? "";
        failureBanner.Visible = message != null;
    }
}
