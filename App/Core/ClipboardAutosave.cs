// Licensed under the MIT license.
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MouseWithoutBorders.Core;

// One checkpoint per endurance run. The caller supplies a frozen snapshot of
// measurement rows. This writer never reads the Windows clipboard or UI.
internal sealed class ClipboardAutosave
{
    private readonly string folder;
    private readonly object gate = new();
    private Task<bool> tail = Task.FromResult(true);
    private (long Length, DateTime Modified)? previous;
    internal string FileName { get; }
    internal string FilePath { get; }

    internal ClipboardAutosave() : this(AppContext.BaseDirectory) { }

    internal ClipboardAutosave(string baseDirectory)
    {
        folder = Path.Combine(baseDirectory, "Clipboard-tests");
        string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        FileName = $"clipboard-results-{stamp}-{Guid.NewGuid().ToString("N")[..12]}.csv";
        FilePath = Path.Combine(folder, FileName);
    }

    // Preserve submission order, even when a prior write failed, without
    // running CSV formatting, file I/O or waits on the UI thread.
    internal Task<bool> SaveAsync(ClipboardTrial[] rows)
    {
        if (rows == null || rows.Length == 0) return Task.FromResult(false);
        var snapshot = (ClipboardTrial[])rows.Clone();
        lock (gate)
            return tail = tail.ContinueWith(_ => Write(snapshot), CancellationToken.None,
                TaskContinuationOptions.None, TaskScheduler.Default);
    }

    private bool Write(ClipboardTrial[] rows)
    {
        string temp = Path.Combine(folder, $".{Guid.NewGuid():N}.tmp");
        bool created = false;
        try
        {
            var directory = Directory.CreateDirectory(folder);
            if ((directory.Attributes & FileAttributes.ReparsePoint) != 0) return false;
            string csv = ClipboardBattery.Csv(rows.Select(ClipboardReport.SafeRow).ToArray());
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                using var writer = new StreamWriter(stream, new UTF8Encoding(true));
                writer.Write(csv);
                writer.Flush();
                stream.Flush(flushToDisk: true);
            }
            var target = new FileInfo(FilePath);
            if (previous.HasValue)
            {
                // Never replace a preexisting file or an edited checkpoint.
                if (!target.Exists || (target.Attributes & FileAttributes.ReparsePoint) != 0 ||
                    previous.Value != (target.Length, target.LastWriteTimeUtc)) return false;
                File.Replace(temp, FilePath, null);
            }
            else File.Move(temp, FilePath, overwrite: false);
            created = false;
            target.Refresh();
            previous = (target.Length, target.LastWriteTimeUtc);
            return true;
        }
        catch (Exception)
        {
            // A disconnected portable drive, read-only folder or busy file
            // must not interrupt a run. The UI reports an unsuccessful save.
            return false;
        }
        finally
        {
            if (created)
            {
                try { File.Delete(temp); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
