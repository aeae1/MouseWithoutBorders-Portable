# Only start desktop input handling in an isolated Windows Actions session.
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:MWB_RUNNER_KIND -ne 'github-hosted') {
    throw 'This test requires a GitHub-hosted Windows runner.'
}
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class DesktopCheck {
    [DllImport("kernel32.dll")] public static extern uint WTSGetActiveConsoleSessionId();
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
    public static uint WindowOwner(string title) {
        uint process = 0;
        var h = FindWindow(null, title);
        if (h != IntPtr.Zero) GetWindowThreadProcessId(h, out process);
        return process;
    }
}
'@
if ([Diagnostics.Process]::GetCurrentProcess().SessionId -ne [DesktopCheck]::WTSGetActiveConsoleSessionId()) {
    Write-Host 'No active console in runner session. Skipping desktop-only smoke test.'
    return
}
$work = Join-Path $env:RUNNER_TEMP 'Desktop test'
New-Item -ItemType Directory -Path $work | Out-Null
Copy-Item "$env:RUNNER_TEMP\fresh-settings.json" "$work\MouseWithoutBorders.prefs.json"
Copy-Item "$env:RUNNER_TEMP\portable\MouseWithoutBorders.exe" $work
$exe = Get-Item "$work\MouseWithoutBorders.exe"
$title = "Mouse Without Borders $($exe.VersionInfo.ProductVersion) - Settings"
$env:DOTNET_ROOT = Join-Path $env:RUNNER_TEMP 'no-shared-runtime'
$env:DOTNET_ROOT_X64 = $env:DOTNET_ROOT
$clock = [Diagnostics.Stopwatch]::StartNew()
$app = Start-Process $exe.FullName -WorkingDirectory $work -PassThru
try {
    do {
        Start-Sleep -Milliseconds 200
        $app.Refresh()
        if ($app.HasExited) { throw "Early desktop exit $($app.ExitCode)" }
        $settings = [DesktopCheck]::WindowOwner($title)
        $helper = [DesktopCheck]::WindowOwner('Mouse without Borders Helper')
        if (!$settingsReady -and $settings -eq $app.Id) { $settingsReady = $clock.ElapsedMilliseconds }
        if (!$helperReady -and $helper -gt 0) { $helperReady = $clock.ElapsedMilliseconds }
    } until (($settings -eq $app.Id -and $helper -gt 0) -or $clock.Elapsed.TotalSeconds -gt 25)
    if ($settings -ne $app.Id) { throw "Missing settings window. Current title '$($app.MainWindowTitle)'." }
    if ($helper -eq 0 -or $helper -eq $app.Id -or (Get-Process -Id $helper).Path -ne $exe.FullName) {
        throw 'The portable clipboard helper did not open from this executable.'
    }
    Start-Sleep -Seconds 2
    if ($app.HasExited -or [DesktopCheck]::WindowOwner('Mouse without Borders Helper') -ne $helper) {
        throw 'Main or helper process stopped unexpectedly.'
    }
    Write-Host "Packaged settings and clipboard helper windows confirmed. Settings ready by $settingsReady ms, helper by $helperReady ms."
    $child = Get-Process -Id $helper
    foreach ($p in @($app, $child)) {
        $p.Refresh()
        Write-Host ("Process {0}: {1} private bytes, {2} handles, CPU {3}." -f $p.Id, $p.PrivateMemorySize64, $p.HandleCount, $p.TotalProcessorTime)
    }

    # Include both processes. A busy thread can look small when averaged
    # across all cores. Charge 100% for one fully occupied logical processor.
    $processes = @($app, $child)
    $privateStart = $app.PrivateMemorySize64 + $child.PrivateMemorySize64
    $handlesStart = $app.HandleCount + $child.HandleCount
    $hot = 0
    foreach ($sample in 1..2) {
        $startCpu = $app.TotalProcessorTime.TotalMilliseconds + $child.TotalProcessorTime.TotalMilliseconds
        $clock.Restart()
        Start-Sleep -Seconds 4
        foreach ($p in $processes) {
            $p.Refresh()
            if ($p.HasExited) { throw 'Host or helper exited during idle monitoring.' }
        }
        $cpuMs = $app.TotalProcessorTime.TotalMilliseconds + $child.TotalProcessorTime.TotalMilliseconds - $startCpu
        $percent = 100 * $cpuMs / $clock.Elapsed.TotalMilliseconds
        $growth = $app.PrivateMemorySize64 + $child.PrivateMemorySize64 - $privateStart
        $newHandles = $app.HandleCount + $child.HandleCount - $handlesStart
        Write-Host ("Idle sample {0}: {1:N2}% of one core, {2:N2} MiB private growth, {3} additional handles since warmup." -f $sample, $percent, ($growth / 1MB), $newHandles)
        if ($percent -gt 35) { $hot++ }
    }
    if ($hot -eq 2) { throw 'Sustained idle CPU usage exceeded 35% of a logical processor.' }
    if ($growth -gt 96MB -or $newHandles -gt 256) { throw 'Excessive resource growth while idle.' }

    # Exercise recovery only for the helper launched by this isolated build.
    if ($child.Path -ne $exe.FullName -or $child.Id -eq $app.Id -or $child.HasExited) {
        throw 'Cannot verify the disposable clipboard helper.'
    }
    $clock.Restart()
    $child.Kill()
    if (!$child.WaitForExit(5000)) { throw 'Test helper failed to exit.' }
    do {
        Start-Sleep -Milliseconds 200
        if ($app.HasExited) { throw 'Main process exited after losing its clipboard helper.' }
        $replacement = [DesktopCheck]::WindowOwner('Mouse without Borders Helper')
    } until ($replacement -gt 0 -or $clock.Elapsed.TotalSeconds -gt 25)
    if ($replacement -eq 0 -or $replacement -eq $app.Id -or (Get-Process -Id $replacement).Path -ne $exe.FullName) {
        throw 'The packaged app did not restart the clipboard helper.'
    }
    Write-Host "Verified clipboard helper recovery in $($clock.ElapsedMilliseconds) ms."
} finally {
    if (!$app.HasExited) { $app.Kill($true); [void]$app.WaitForExit(5000) }
    Get-Process -Name MouseWithoutBorders -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -eq $exe.FullName } | Stop-Process -Force
}
