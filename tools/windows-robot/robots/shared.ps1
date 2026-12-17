# What the connect.ps1 scripts of Shark Bridge, Micro Bridge, Q-Plus and Ray's Bridge Game have in common. Each sets $Robot, and
# then loads this file. The three first can only join a table from a window, so a script finds that window, fills it in and
# presses the button, with the messages Windows itself would send.
$ErrorActionPreference = 'Stop'

function Stop-WithError([string]$message) {
    if ($script:Program -and -not $script:Program.HasExited) { try { $script:Program.Kill() } catch { } }
    Write-Host "${Robot}: $message" -ForegroundColor Red
    exit 1
}

# ---- The windows of a program ----------------------------------------------------------------------------------------------
if (-not ('AbraUi' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

public static class AbraUi
{
    /// <summary>In a container no window is ever shown, but the windows are there and take messages.</summary>
    public static bool IncludeHidden = Environment.GetEnvironmentVariable("ABRA_HIDDEN_WINDOWS") == "1";

    public delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] public static extern IntPtr GetDlgItem(IntPtr dialog, int id);
    [DllImport("user32.dll")] public static extern int GetDlgCtrlID(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetMenu(IntPtr h);
    [DllImport("user32.dll")] static extern int GetMenuItemCount(IntPtr menu);
    [DllImport("user32.dll")] static extern IntPtr GetSubMenu(IntPtr menu, int pos);
    [DllImport("user32.dll")] static extern uint GetMenuItemID(IntPtr menu, int pos);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetMenuString(IntPtr menu, uint item, StringBuilder s, int n, uint flags);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, string l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, StringBuilder l, uint flags, uint ms, out IntPtr result);

    public static string Title(IntPtr h) { var s = new StringBuilder(256); GetWindowText(h, s, 256); return s.ToString(); }
    public static string Class(IntPtr h) { var s = new StringBuilder(256); GetClassName(h, s, 256); return s.ToString(); }

    /// <summary>The text in a box of another program. It waits one second at most, as the program may be thinking.</summary>
    public static string Text(IntPtr h)
    {
        var s = new StringBuilder(8192); IntPtr r;
        SendMessageTimeout(h, 0x000D, (IntPtr)8192, s, 2, 1000, out r);                    // WM_GETTEXT
        return s.ToString();
    }

    public static List<IntPtr> Windows(int processId)
    {
        var found = new List<IntPtr>();
        EnumWindows((h, _) => { uint pid; GetWindowThreadProcessId(h, out pid); if (pid == processId && (IncludeHidden || IsWindowVisible(h))) found.Add(h); return true; }, IntPtr.Zero);
        return found;
    }

    public static List<IntPtr> Children(IntPtr parent)
    {
        var found = new List<IntPtr>();
        EnumChildWindows(parent, (h, _) => { found.Add(h); return true; }, IntPtr.Zero);
        return found;
    }

    /// <summary>A choice in the menu. It is posted, not sent: a window that opens from it would otherwise keep us waiting until it closes.</summary>
    public static void Choose(IntPtr window, int command, IntPtr control) { PostMessage(window, 0x0111, (IntPtr)command, control); }   // WM_COMMAND
    public static void Choose(IntPtr window, int command) { Choose(window, command, IntPtr.Zero); }
    public static void Click(IntPtr button) { SendMessage(button, 0x00F5, IntPtr.Zero, IntPtr.Zero); }          // BM_CLICK
    public static void ClickAndGoOn(IntPtr button) { PostMessage(button, 0x00F5, IntPtr.Zero, IntPtr.Zero); }
    public static void Write(IntPtr box, string text) { SendMessage(box, 0x000C, IntPtr.Zero, text); }          // WM_SETTEXT
    public static bool IsTicked(IntPtr box) { return (int)SendMessage(box, 0x00F0, IntPtr.Zero, IntPtr.Zero) == 1; }   // BM_GETCHECK
    public static void Tick(IntPtr box) { SendMessage(box, 0x00F1, (IntPtr)1, IntPtr.Zero); }                   // BM_SETCHECK
    public static int IndexInList(IntPtr combo, string text) { return (int)SendMessage(combo, 0x0158, (IntPtr)(-1), text); }   // CB_FINDSTRINGEXACT

    /// <summary>Chooses an entry of a drop-down list, and tells the window so, as the mouse would.</summary>
    public static void Select(IntPtr window, int id, IntPtr combo, int index)
    {
        SendMessage(combo, 0x014E, (IntPtr)index, IntPtr.Zero);                             // CB_SETCURSEL
        SendMessage(window, 0x0111, (IntPtr)(id | (1 << 16)), combo);                       // WM_COMMAND, CBN_SELCHANGE
    }

    public static List<string> ListItems(IntPtr list)
    {
        var items = new List<string>();
        int n = (int)SendMessage(list, 0x018B, IntPtr.Zero, IntPtr.Zero);                   // LB_GETCOUNT
        for (int i = 0; i < n; i++)
        {
            var s = new StringBuilder(1024); IntPtr r;
            SendMessageTimeout(list, 0x0189, (IntPtr)i, s, 2, 1000, out r);                 // LB_GETTEXT
            items.Add(s.ToString());
        }
        return items;
    }

    /// <summary>The number of the menu item with exactly this text, at any depth; -1 when there is none.</summary>
    public static int FindMenuItem(IntPtr menu, string text)
    {
        for (int i = 0; i < GetMenuItemCount(menu); i++)
        {
            IntPtr sub = GetSubMenu(menu, i);
            if (sub != IntPtr.Zero) { int id = FindMenuItem(sub, text); if (id >= 0) return id; continue; }
            var s = new StringBuilder(256);
            GetMenuString(menu, (uint)i, s, 256, 0x0400);
            if (s.ToString() == text) return (int)GetMenuItemID(menu, i);
        }
        return -1;
    }

    /// <summary>What Windows does when a window is shown: makes it active, gives it a size and paints it. Nobody does that in a container.</summary>
    public static void Paint(IntPtr window)
    {
        SendMessage(window, 0x0006, (IntPtr)1, IntPtr.Zero);
        SendMessage(window, 0x0005, IntPtr.Zero, (IntPtr)((768 << 16) | 1024));
        SendMessage(window, 0x000F, IntPtr.Zero, IntPtr.Zero);
        foreach (var child in Children(window)) SendMessage(child, 0x000F, IntPtr.Zero, IntPtr.Zero);
    }
}
'@
}

# ABRA's helper waits 90 seconds for a robot. This is a little less, so that the reason below is written before it gives up.
$Deadline = (Get-Date).AddSeconds(85)

# Runs $find until it finds something. $Program is the robot's process.
function Wait-For([string]$what, [scriptblock]$find) {
    while ((Get-Date) -lt $Deadline) {
        if ($Program.HasExited) { Stop-WithError "the program stopped (code $($Program.ExitCode)) while waiting for $what." }
        $found = & $find
        if ($found) { return $found }
        Start-Sleep -Milliseconds 250
    }
    $open = ([AbraUi]::Windows($Program.Id) | ForEach-Object { "'$([AbraUi]::Title($_))' [$([AbraUi]::Class($_))]" }) -join ', '
    Stop-WithError "no $what in time. Open windows: $(if ($open) { $open } else { 'none' }). Does one of them wait for an answer? Start the program by hand once and see. It may also be another version than this script knows."
}

# ---- A folder for each seat ------------------------------------------------------------------------------------------------
# Junctions (links to a folder) are removed as links first, so that nothing is deleted in the folder they point to.
function Remove-SeatFolder([string]$folder) {
    Get-ChildItem -LiteralPath $folder -Force -Directory | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint } |
        ForEach-Object { [IO.Directory]::Delete($_.FullName, $false) }
    Remove-Item -LiteralPath $folder -Recurse -Force
}

# %LOCALAPPDATA%\ABRA\<robot>\<port>-<seat>, empty. The folders of earlier matches go after two days.
function New-SeatFolder([int]$port, [string]$seat) {
    $all = Join-Path $env:LOCALAPPDATA "ABRA\$Robot"
    $folder = Join-Path $all "$port-$seat"
    if (Test-Path -LiteralPath $folder) { Remove-SeatFolder $folder }
    if (Test-Path -LiteralPath $all) {
        Get-ChildItem -LiteralPath $all -Directory | Where-Object { $_.LastWriteTime -lt (Get-Date).AddDays(-2) } |
            ForEach-Object { try { Remove-SeatFolder $_.FullName } catch { } }
    }
    (New-Item -ItemType Directory -Force $folder).FullName
}

# ---- How a robot leads and signals ------------------------------------------------------------------------------------------
# ABRA's carding.json for a robot, by the robot's name; nothing when there is none. The folder Systems is beside start-tm-robot.ps1
# in the download, and in src in the source code.
function Find-Carding([string]$name) {
    if (-not $name) { return }
    $folder = (Join-Path $PSScriptRoot '..\Systems'), (Join-Path $PSScriptRoot '..\..\..\src\Abra.MatchControl\Systems') |
        Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (-not $folder) { return }
    foreach ($file in Get-ChildItem -Path "$folder\*\carding.json") {
        $carding = Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json
        if ($carding.system -eq $name -or @($carding.robots) -contains $name) { return $carding }
    }
}
