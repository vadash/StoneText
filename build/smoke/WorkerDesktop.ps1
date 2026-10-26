<#
.SYNOPSIS
    Worker-only Win32/audio interop and the on-desktop UIA interaction helpers; the
    harness dot-sources this inside worker mode after the driver exists, so the helpers
    close over the harness-scope $driver, $job, and $steps.
#>

    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

namespace StoneTextSmoke
{
    public static class DialogNative
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr FindWindowExW(IntPtr parent, IntPtr after, string className, string windowName);

        [DllImport("user32.dll")]
        public static extern bool PostMessageW(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);

        private delegate bool EnumProc(IntPtr hwnd, IntPtr lparam);

        [DllImport("user32.dll")]
        private static extern bool EnumWindows(EnumProc proc, IntPtr lparam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassNameW(IntPtr hwnd, System.Text.StringBuilder sb, int max);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowTextW(IntPtr hwnd, System.Text.StringBuilder sb, int max);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hwnd);

        // UIA root-children enumeration does not surface the OS file dialog, so discovery
        // goes through Win32: top-level window of the pid, class #32770, title 'Import EPUB'.
        public static IntPtr FileDialogOfPid(uint target)
        {
            IntPtr hit = IntPtr.Zero;
            EnumWindows((h, lp) =>
            {
                uint pid; GetWindowThreadProcessId(h, out pid);
                if (pid == target && IsWindowVisible(h))
                {
                    var cls = new System.Text.StringBuilder(256); GetClassNameW(h, cls, 256);
                    if (cls.ToString() == "#32770")
                    {
                        var txt = new System.Text.StringBuilder(256); GetWindowTextW(h, txt, 256);
                        if (txt.ToString() == "Import EPUB") hit = h;
                    }
                }
                return true;
            }, IntPtr.Zero);
            return hit;
        }

        // MessageBox dialogs share the app title AND class with the main window itself
        // (this app's WPF main window reports class #32770 with no native children), so
        // require the native Button/OK child only a MessageBox owns.
        public static IntPtr MessageBoxOfPid(uint target, string title)
        {
            IntPtr hit = IntPtr.Zero;
            EnumWindows((h, lp) =>
            {
                uint pid; GetWindowThreadProcessId(h, out pid);
                if (pid == target && IsWindowVisible(h))
                {
                    var cls = new System.Text.StringBuilder(256); GetClassNameW(h, cls, 256);
                    if (cls.ToString() == "#32770")
                    {
                        var txt = new System.Text.StringBuilder(256); GetWindowTextW(h, txt, 256);
                        if (txt.ToString() == title && FindWindowExW(h, IntPtr.Zero, "Button", "OK") != IntPtr.Zero) hit = h;
                    }
                }
                return true;
            }, IntPtr.Zero);
            return hit;
        }

        [DllImport("user32.dll")]
        public static extern bool IsWindow(IntPtr hwnd);

        // Cross-process child text: GetWindowTextW refuses to send WM_GETTEXT to another
        // process's controls and returns empty, so send it explicitly.
        [DllImport("user32.dll")]
        public static extern IntPtr SendMessageW(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")]
        public static extern IntPtr SendMessageGetTextW(IntPtr hwnd, uint message, IntPtr wParam, System.Text.StringBuilder lParam);

        private static string ClsOf(IntPtr h) { var sb = new System.Text.StringBuilder(256); GetClassNameW(h, sb, 256); return sb.ToString(); }
        private static string TtlOf(IntPtr h) { var sb = new System.Text.StringBuilder(256); GetWindowTextW(h, sb, 256); return sb.ToString(); }

        // Full ground truth: every visible top-level window of the pid with all children
        // (class, caption, WM_GETTEXT text). Used in failure diagnostics so a mismatch between
        // "what the finder matched" and "what is actually on screen" is visible in the report.
        public static string DumpProcessWindows(uint target)
        {
            var report = new System.Collections.Generic.List<string>();
            EnumWindows((h, lp) =>
            {
                uint pid; GetWindowThreadProcessId(h, out pid);
                if (pid == target && IsWindowVisible(h))
                {
                    report.Add(string.Format("TOP hwnd=0x{0:X} class='{1}' title='{2}'", h.ToInt64(), ClsOf(h), TtlOf(h)));
                    IntPtr prev = IntPtr.Zero;
                    while (true)
                    {
                        IntPtr c = FindWindowExW(h, prev, null, null);
                        if (c == IntPtr.Zero) break;
                        prev = c;
                        int len = (int)SendMessageW(c, 0x000E, IntPtr.Zero, IntPtr.Zero);
                        string t = "";
                        if (len > 0)
                        {
                            var sb = new System.Text.StringBuilder(len + 1);
                            SendMessageGetTextW(c, 0x000D, (IntPtr)(len + 1), sb);
                            t = sb.ToString();
                        }
                        report.Add(string.Format("  CHILD class='{0}' title='{1}' len={2} text='{3}'", ClsOf(c), TtlOf(c), len, t.Length > 120 ? t.Substring(0, 120) : t));
                    }
                }
                return true;
            }, IntPtr.Zero);
            return string.Join("\n", report);
        }
    }
}
'@

    # Audibility proof for the preview scenarios: the peak meter of one process's audio session on
    # the default render device, read through WASAPI. A nonzero session peak is the only honest
    # cross-process "playback started" signal this app exposes; its UI shows no playback state.
    Add-Type -TypeDefinition @'
    using System;
    using System.Runtime.InteropServices;

    namespace StoneTextSmoke
    {
        public static class AudioMeter
        {
            [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
            private sealed class MMDeviceEnumeratorCom { }

            [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IMMDeviceEnumerator
            {
                [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
                [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
                [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
                [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr callback);
                [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr callback);
            }

            [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IMMDeviceCollection
            {
                [PreserveSig] int GetCount(out int count);
                [PreserveSig] int Item(int index, out IMMDevice device);
            }

            [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IMMDevice
            {
                [PreserveSig] int Activate(ref Guid iid, int classContext, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object interfacePointer);
                [PreserveSig] int OpenPropertyStore(int access, out IntPtr store);
                [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
                [PreserveSig] int GetState(out int state);
            }

            public static bool HasRenderDevice()
            {
                try
                {
                    var enumerator = (IMMDeviceEnumerator)(object)new MMDeviceEnumeratorCom();
                    IMMDevice device;
                    if (enumerator.GetDefaultAudioEndpoint(0 /*eRender*/, 1 /*eMultimedia*/, out device) != 0) return false;
                    return device != null;
                }
                catch (COMException) { return false; }
            }
        }
    }
'@

    # UIA cannot see into this app's native MessageBox subtree (empty Descendants even while
    # the dialog paints); read the Static children through Win32 instead, which cannot lie.
    function Read-MessageBoxText {
        param([IntPtr]$DialogHwnd)
        $lines = @()
        $prev = [IntPtr]::Zero
        while ($true) {
            # [NullString]::Value, not $null: PowerShell marshals $null string P/Invoke args as
            # an EMPTY title filter (matches only empty captions) instead of no filter.
            $staticHwnd = [StoneTextSmoke.DialogNative]::FindWindowExW($DialogHwnd, $prev, 'Static', [NullString]::Value)
            if ($staticHwnd -eq [IntPtr]::Zero) { break }
            $prev = $staticHwnd
            # WM_GETTEXTLENGTH (0x000E) then WM_GETTEXT (0x000D): SendMessage crosses into the
            # owner process and its modal loop serves it, unlike GetWindowTextW for children.
            $len = [int][StoneTextSmoke.DialogNative]::SendMessageW($staticHwnd, 0x000E, [IntPtr]::Zero, [IntPtr]::Zero)
            if ($len -gt 0) {
                $sb = New-Object System.Text.StringBuilder ($len + 1)
                [void][StoneTextSmoke.DialogNative]::SendMessageGetTextW($staticHwnd, 0x000D, [IntPtr]($len + 1), $sb)
                $t = $sb.ToString()
                if ($t) { $lines += $t }
            }
        }
        return $lines
    }

    function Invoke-OkButton {
        param([System.Windows.Automation.AutomationElement]$Window)
        $dialogHwnd = [IntPtr]$Window.Current.NativeWindowHandle
        # Retry the caption lookup briefly (the dialog can still be painting its content), then
        # fall back to WM_CLOSE, which dismisses a MessageBox exactly like its OK button.
        $clicked = Wait-UiaCondition -Driver $driver -PollMilliseconds 250 -TimeoutSeconds 5 -Optional `
            -Description ('the OK button of dialog 0x{0:X}' -f $dialogHwnd.ToInt64()) `
            -Probe {
            $buttonHwnd = [StoneTextSmoke.DialogNative]::FindWindowExW($dialogHwnd, [IntPtr]::Zero, 'Button', 'OK')
            if ($buttonHwnd -eq [IntPtr]::Zero) { $null } else { $buttonHwnd }
        } -StateOf {
            param($value)
            if ($null -eq $value) { 'OK button not found' } else { 'OK button found' }
        }
        if ($null -ne $clicked) {
            # BM_CLICK drives the native dialog without needing window-station input access.
            [void][StoneTextSmoke.DialogNative]::PostMessageW([IntPtr]$clicked, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero)
            return $true
        }
        [void][StoneTextSmoke.DialogNative]::PostMessageW($dialogHwnd, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
        return $true
    }

    function Get-MainWindow {
        return Wait-UiaWindow -Driver $driver -Name 'StoneText'
    }

    function Invoke-AppButton {
        param([System.Windows.Automation.AutomationElement]$Window, [string]$AutomationId)
        # A real user waits for the button to become clickable (async import finishes, failure
        # settles); the state report keeps a found-but-disabled button visible in the timeout.
        $seen = @{ element = $null }
        $button = Wait-UiaCondition -Driver $driver -Description "enabled button '$AutomationId'" `
            -Probe {
            $candidate = Find-UiaElement -Driver $driver -Window $Window -AutomationId $AutomationId
            $seen.element = $candidate
            if ($null -ne $candidate -and $candidate.Current.IsEnabled) { $candidate } else { $null }
        } -StateOf {
            param($value)
            if ($null -ne $seen.element) { Get-UiaElementState -Element $seen.element } else { 'element not found' }
        }
        Invoke-UiaElement -Element $button
        return $button
    }

    # Real user path through the OS picker: invoke Import, then accept the single book file the
    # dialog opens on. Throws if the import itself failed (visible error dialog).
    function Import-EpubThroughPicker {
        param([System.Windows.Automation.AutomationElement]$Window, [string]$FileNameStem)
        Invoke-AppButton $Window 'ImportButton' | Out-Null
        Add-EvidenceStep -Steps $steps -Step (@{ step = 'import-button-invoked' })

        $dialogHwnd = [IntPtr](Wait-UiaCondition -Driver $driver `
                -Description "the 'Import EPUB' file dialog of process $($job.ProcessId)" `
                -Probe {
                $handle = [StoneTextSmoke.DialogNative]::FileDialogOfPid([uint32]$job.ProcessId)
                if ($handle -eq [IntPtr]::Zero) { $null } else { $handle }
            } -StateOf {
                param($value)
                if ($null -eq $value) { 'file dialog not open' } else { 'file dialog open' }
            })
        $dialog = [System.Windows.Automation.AutomationElement]::FromHandle($dialogHwnd)
        Save-UiaScreenshot -Driver $driver -Element $dialog -Name 'file-dialog'

        $itemCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
        $item = Wait-UiaCondition -Driver $driver -Description "book '$FileNameStem' in the file dialog" `
            -Probe {
            $liveDialog = [System.Windows.Automation.AutomationElement]::FromHandle($dialogHwnd)
            $match = $null
            foreach ($candidate in $liveDialog.FindAll([System.Windows.Automation.TreeScope]::Descendants, $itemCondition)) {
                if ($candidate.Current.Name -like "$FileNameStem*") { $match = $candidate; break }
            }
            $match
        } -StateOf {
            param($value)
            if ($null -eq $value) { "no list item named like '$FileNameStem*'" } else { Get-UiaElementState -Element $value }
        }
        Invoke-UiaElement -Element $item
        Add-EvidenceStep -Steps $steps -Step (@{ step = 'book-invoked'; name = $item.Current.Name })

        Wait-UiaCondition -Driver $driver -Description "the file dialog to close after accepting '$FileNameStem'" `
            -Probe { [StoneTextSmoke.DialogNative]::FileDialogOfPid([uint32]$job.ProcessId) -eq [IntPtr]::Zero } `
            -StateOf { param($value) if ($value) { 'file dialog closed' } else { 'file dialog still open' } }
        $failureDialog = Wait-UiaDialog -Driver $driver -TimeoutSeconds 5 -Optional
        if ($null -ne $failureDialog) {
            $textCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
            $lines = @()
            foreach ($t in $failureDialog.FindAll([System.Windows.Automation.TreeScope]::Descendants, $textCondition)) { $lines += $t.Current.Name }
            Save-UiaScreenshot -Driver $driver -Element $failureDialog -Name 'import-failure-dialog'
            throw ('Import failed in the UI: ' + ($lines -join ' | '))
        }
        Add-EvidenceStep -Steps $steps -Step (@{ step = 'file-dialog-accepted' })
    }

    # One analysis attempt per conversion: after the attempt settles (success, failure, or
    # cancellation) the Analyze command stays gated until a fresh import. Bounded poll of the
    # gated (disabled) state so the settle cannot hang the worker.
    function Wait-ButtonDisabled {
        param($Window, [string]$AutomationId, [int]$Seconds = 10)
        if ($null -eq $Window) { return $false }
        $gated = Wait-UiaCondition -Driver $driver -Description "button '$AutomationId' to become disabled" `
            -TimeoutSeconds $Seconds -Optional -Probe {
            $button = Find-UiaElement -Driver $driver -Window $Window -AutomationId $AutomationId
            if ($null -eq $button) { $null } else {
                try { -not $button.Current.IsEnabled } catch { $null }
            }
        } -StateOf {
            param($value)
            if ($null -eq $value) { 'button not found' } elseif ($value) { 'disabled' } else { 'enabled' }
        }
        return ($null -ne $gated)
    }

    # UIA WindowPattern.Close() is lossy on a ghost desktop: it reports success while the window
    # stays open and the process stays alive (docs/history.md, "UIA WindowPattern.Close() is
    # lossy on a ghost win32 desktop"). Close requests therefore post WM_CLOSE directly; the
    # parent's app-exit and exit-code evidence remains the process proof, not these helpers.
    function Request-AppClose {
        param([System.Windows.Automation.AutomationElement]$Window)
        [void][StoneTextSmoke.DialogNative]::PostMessageW([IntPtr]$Window.Current.NativeWindowHandle, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero)
    }

    function Close-AppWindow {
        param([System.Windows.Automation.AutomationElement]$Window, [int]$Seconds = 20)
        $hwnd = [IntPtr]$Window.Current.NativeWindowHandle
        Request-AppClose $Window
        $closed = Wait-UiaWindowClosed -Driver $driver -WindowHandle $hwnd -TimeoutSeconds $Seconds -Optional
        if ($null -eq $closed) {
            throw ("the application window 0x{0:X} did not close after WM_CLOSE." -f $hwnd.ToInt64())
        }
    }

    # The window also holds three casting accent-filter checkboxes ('US accent', 'UK accent',
    # 'Other accents'), so the count is scoped by the chapter row label '<spine>: <href>'
    # (ChapterRowViewModel.Label); the filtered sequence stays in row order for the
    # index-based toggles.
    function Wait-EdgeCheckboxes {
        param([System.Windows.Automation.AutomationElement]$Window, [int]$Expected)
        $checkBoxCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::CheckBox)
        $chapterRowPattern = '^\d+: '
        $lastCount = @{ count = 0 }
        return Wait-UiaCondition -Driver $driver -Description "$Expected edge chapter checkboxes" -Probe {
            $live = Get-UiaLiveElement -Element $Window
            if ($null -eq $live) { $lastCount.count = 0; return @() }
            $found = @($live.FindAll([System.Windows.Automation.TreeScope]::Descendants, $checkBoxCondition) |
                Where-Object { $_.Current.Name -match $chapterRowPattern })
            $lastCount.count = $found.Count
            if ($found.Count -eq $Expected) { return ,$found }
            return @()
        } -StateOf {
            param($value)
            "checkbox count $($lastCount.count), expected $Expected"
        }
    }

    function Wait-WorkerPythonAlive {
        $prefix = ''
        if ($job.AppDir) { $prefix = $job.AppDir.TrimEnd('\').ToLowerInvariant() }
        return Wait-UiaCondition -Driver $driver -Description 'a BookNLP worker python process' -PollMilliseconds 500 `
            -Probe {
            $workers = @(Get-CimInstance Win32_Process -Filter "Name = 'python.exe'" | Where-Object {
                    -not $prefix -or ($_.CommandLine -and $_.CommandLine.ToLowerInvariant().Contains($prefix))
                })
            if ($workers.Count -eq 0) { return @() }
            return @($workers | ForEach-Object { "{0}: {1}" -f $_.ProcessId, $_.CommandLine })
        } -StateOf {
            param($value)
            if ($null -eq $value) { 'no worker python process' } else { "$($value.Count) worker python processes" }
        }
    }

    function Wait-WorkerPythonGone {
        param([int]$Seconds = 60)
        $prefix = ''
        if ($job.AppDir) { $prefix = $job.AppDir.TrimEnd('\').ToLowerInvariant() }
        $gone = Wait-UiaCondition -Driver $driver -Description 'the worker python processes to exit' `
            -TimeoutSeconds $Seconds -Optional -PollMilliseconds 500 -Probe {
            $remaining = @(Get-CimInstance Win32_Process -Filter "Name = 'python.exe'" | Where-Object {
                    -not $prefix -or ($_.CommandLine -and $_.CommandLine.ToLowerInvariant().Contains($prefix))
                })
            $remaining.Count -eq 0
        } -StateOf {
            param($value)
            if ($value) { 'no worker python process' } else { 'worker python process running' }
        }
        return ($null -ne $gone)
    }

    # Review rows are the ranked Text summaries 'N. Name — M dialogue passages …'; scenarios
    # poll Get-ReviewRowsOnce so the bounded disk sampler can interleave with row reads.
    function Get-ReviewRowsOnce {
        param([System.Windows.Automation.AutomationElement]$Window)
        $textCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
        $names = @()
        foreach ($element in $Window.FindAll([System.Windows.Automation.TreeScope]::Descendants, $textCondition)) {
            if ($element.Current.Name -match '^\d+\. .+ dialogue passages?') { $names += $element.Current.Name }
        }
        return ,$names
    }

    # Full user-visible state of every review row: the 'ReviewRow:{CharacterId}' container, its
    # selection checkbox, its name editor value, and the ranked summary parsed into fields so the
    # parent can gate on consumer behavior (rename moved only the name, merge kept the count sum
    # and alias union) instead of raw substrings. Rows are read in document order, which is rank
    # order; every call re-fetches from the window handle because each edit rebuilds all rows.
    function Read-ReviewRowState {
        param([IntPtr]$MainHwnd)
        $window = [System.Windows.Automation.AutomationElement]::FromHandle($MainHwnd)
        $textCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
        $selectCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'ReviewRowSelect')
        $nameCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'ReviewRowName')
        $rows = @()
        $seen = @()
        foreach ($element in $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
            $rowId = [string]$element.Current.AutomationId
            if ($rowId -notlike 'ReviewRow:*' -or $seen -contains $rowId) { continue }
            $seen += $rowId
            $summary = ''
            foreach ($text in $element.FindAll([System.Windows.Automation.TreeScope]::Descendants, $textCondition)) {
                if ($text.Current.Name -match '^\d+\. ') { $summary = $text.Current.Name; break }
            }
            $parsed = $null
            if ($summary -match '^(\d+)\. (.+?) — (\d+) dialogue passages?(?: — aliases: (.*))?$') {
                # Statement-valued hashtable members unroll in PS 5.1: a single-element array
                # collapses to its scalar and an empty one becomes $null (serialized as {}),
                # which the parent's alias-union gate then reads as junk. Build the array in a
                # variable first so it survives serialization as a real array.
                $aliasList = @()
                if ($Matches[4]) { $aliasList = @($Matches[4] -split ', ') }
                $parsed = @{
                    rank = [int]$Matches[1]
                    name = $Matches[2]
                    count = [int]$Matches[3]
                    aliases = $aliasList
                }
            }
            $checkbox = $element.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $selectCondition)
            $editor = $element.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $nameCondition)
            $rows += [ordered]@{
                rowId = $rowId
                characterId = $rowId.Substring('ReviewRow:'.Length)
                summary = $summary
                parsed = $parsed
                selected = ($null -ne $checkbox -and (Get-UiaToggleState -Element $checkbox) -eq 'On')
                proposedName = $(if ($null -ne $editor) { $editor.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value } else { '' })
            }
        }
        return ,$rows
    }

    function Get-ReviewRowContainer {
        param([IntPtr]$MainHwnd, [string]$RowId)
        $window = [System.Windows.Automation.AutomationElement]::FromHandle($MainHwnd)
        $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $RowId)
        $container = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
        if ($null -eq $container) { throw "review row not found: $RowId" }
        return $container
    }

    function Set-ReviewRowSelected {
        param([IntPtr]$MainHwnd, [string]$RowId, [bool]$Want)
        $selectCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'ReviewRowSelect')
        $checkbox = (Get-ReviewRowContainer $MainHwnd $RowId).FindFirst([System.Windows.Automation.TreeScope]::Descendants, $selectCondition)
        if ($null -eq $checkbox) { throw "selection checkbox not found in $RowId" }
        [void](Set-UiaToggle -Element $checkbox -Want $Want)
    }

    # The name editor is driven through the ValuePattern like a real typist's result; the
    # PropertyChanged binding carries the text into the row's ProposedName immediately.
    function Set-ReviewRowProposedName {
        param([IntPtr]$MainHwnd, [string]$RowId, [string]$Value)
        $nameCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'ReviewRowName')
        $editor = (Get-ReviewRowContainer $MainHwnd $RowId).FindFirst([System.Windows.Automation.TreeScope]::Descendants, $nameCondition)
        if ($null -eq $editor) { throw "name editor not found in $RowId" }
        Set-UiaValue -Element $editor -Value $Value
    }

    # The edit gates requery through the dispatcher's CommandManager after a selection change;
    # the driver wait reads the settled state instead of a pre-requery sample.
    function Wait-EditButtonState {
        param([IntPtr]$MainHwnd, [bool]$RenameWant, [bool]$MergeWant, [int]$Seconds = 5)
        $last = @{ renameEnabled = $true; mergeEnabled = $true }
        $result = Wait-UiaCondition -Driver $driver -Description "edit gates rename=$RenameWant merge=$MergeWant" `
            -TimeoutSeconds $Seconds -Probe {
            try {
                $window = [System.Windows.Automation.AutomationElement]::FromHandle($MainHwnd)
                $renameButton = Find-UiaElement -Driver $driver -Window $window -AutomationId 'RenameReviewButton'
                $mergeButton = Find-UiaElement -Driver $driver -Window $window -AutomationId 'MergeReviewButton'
                $last.renameEnabled = ($null -ne $renameButton -and $renameButton.Current.IsEnabled)
                $last.mergeEnabled = ($null -ne $mergeButton -and $mergeButton.Current.IsEnabled)
                if ($last.renameEnabled -eq $RenameWant -and $last.mergeEnabled -eq $MergeWant) {
                    @{ renameEnabled = $last.renameEnabled; mergeEnabled = $last.mergeEnabled }
                } else {
                    $null
                }
            } catch {
                # Row rebuilds invalidate elements mid-read; the read is retried, not fatal.
                $last.renameEnabled = $false
                $last.mergeEnabled = $false
                $null
            }
        } -StateOf {
            param($value)
            "renameEnabled=$($last.renameEnabled), mergeEnabled=$($last.mergeEnabled)"
        }
        return $result
    }

    # Every edit rebuilds the rows, so each read is a fresh snapshot instead of stale elements.
    # The comma keeps a one-row result an array: without it PowerShell unrolls the single row
    # into a hashtable, and callers then read .Count as the hashtable's key count.
    function Wait-ReviewRows {
        param([IntPtr]$MainHwnd, [scriptblock]$Predicate)
        $last = @{ count = 0 }
        $rows = Wait-UiaCondition -Driver $driver -Description 'the review rows to reach the expected post-edit state' `
            -Probe {
            $rows = Read-ReviewRowState $MainHwnd
            $last.count = $rows.Count
            if (& $Predicate $rows) { return ,$rows }
            return @()
        } -StateOf {
            param($value)
            "review row count $($last.count)"
        }
        return ,@($rows)
    }

    # Casting-phase UIA helpers, shared by the CastingManual, CastingAutomatic, and EdgePreview
    # cases. Every wait below delegates its polling and deadlines to the UIA driver.
    function Find-ElementById {
        param([IntPtr]$MainHwnd, [string]$Id)
        if ($MainHwnd -eq [IntPtr]::Zero) { return $null }
        return Find-UiaElement -Driver $driver -Window $MainHwnd `
            -Where { param($element) ([string]$element.Current.AutomationId) -eq $Id }
    }

    function Wait-ElementById {
        param([IntPtr]$MainHwnd, [string]$Id, [int]$Seconds = 30)
        return Wait-UiaElement -Driver $driver -Window $MainHwnd -TimeoutSeconds $Seconds `
            -Description "element '$Id' reachable through the UIA tree" `
            -Where { param($element) ([string]$element.Current.AutomationId) -eq $Id }
    }

    function Invoke-ButtonById {
        param([IntPtr]$MainHwnd, [string]$Id, [int]$Seconds = 30)
        $button = Wait-ElementById $MainHwnd $Id -Seconds $Seconds
        Invoke-UiaElement -Element $button
    }

    # Any app MessageBox during casting is an unexpected failure (the mid-session outage
    # surfaces as the stale notice, never a dialog): fail with its real text.
    function Read-AppDialogLines {
        $dialogHwnd = [StoneTextSmoke.DialogNative]::MessageBoxOfPid([uint32]$job.ProcessId, 'StoneText')
        if ($dialogHwnd -eq [IntPtr]::Zero) { return $null }
        return (Read-MessageBoxText $dialogHwnd)
    }

    function Get-CastingRowIds {
        param([IntPtr]$MainHwnd)
        $live = [System.Windows.Automation.AutomationElement]::FromHandle($MainHwnd)
        $ids = @()
        if ($null -eq $live) { return ,$ids }
        foreach ($element in $live.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
            $id = [string]$element.Current.AutomationId
            if ($id -like 'CastingRow:*') { $ids += $id.Substring('CastingRow:'.Length) }
        }
        return ,$ids
    }

    # Settles when the sorted row set is identical across two reads and satisfies the
    # membership predicate; every read re-walks because filter toggles rebuild rows.
    function Wait-CastingRows {
        param([IntPtr]$MainHwnd, [scriptblock]$Predicate)
        return Wait-UiaCondition -Driver $driver -PollMilliseconds 400 -RequiredReads 2 `
            -Description 'the casting rows to settle into the expected state' `
            -StableKey { param($ids) (@($ids | Sort-Object) -join '|') } `
            -Probe {
            $ids = Get-CastingRowIds $MainHwnd
            if ($ids.Count -eq 0 -or -not (& $Predicate $ids)) { return @() }
            return ,$ids
        } -StateOf {
            param($value)
            if ($null -eq $value -or @($value).Count -eq 0) { 'no casting rows' } else { 'casting rows: ' + (@($value | Sort-Object) -join ', ') }
        } -EachPoll {
            $failureLines = Read-AppDialogLines
            if ($null -ne $failureLines) { throw ('unexpected casting failure dialog: ' + ($failureLines -join ' | ')) }
        }
    }

    function Get-RoleRowIds {
        param([IntPtr]$MainHwnd)
        $live = [System.Windows.Automation.AutomationElement]::FromHandle($MainHwnd)
        $ids = @()
        if ($null -eq $live) { return ,$ids }
        foreach ($element in $live.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) {
            $id = [string]$element.Current.AutomationId
            if ($id -like 'CastingRoleRow:*') { $ids += $id }
        }
        return ,$ids
    }

    function Get-RoleRowState {
        param([IntPtr]$MainHwnd, [string]$RoleAutoId)
        $row = Find-ElementById $MainHwnd $RoleAutoId
        if ($null -eq $row) { return $null }
        $assignCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRoleAssignment')
        $assign = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $assignCondition)
        $problemCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRoleProblem')
        $problem = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $problemCondition)
        $comboCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRolePreference')
        $combo = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $comboCondition)
        $preference = ''
        if ($null -ne $combo) {
            try {
                $selection = $combo.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
                if ($selection.Count -ge 1) { $preference = [string]$selection[0].Current.Name }
            } catch { $preference = '' }
        }
        return [ordered]@{
            assignment = $(if ($null -ne $assign) { [string]$assign.Current.Name } else { '' })
            problem = $(if ($null -ne $problem) { [string]$problem.Current.Name } else { '' })
            preference = $preference
        }
    }

    function Wait-RoleAssignment {
        param([IntPtr]$MainHwnd, [string]$RoleAutoId, [string]$Expected)
        $last = @{ assignment = '' }
        return Wait-UiaCondition -Driver $driver -PollMilliseconds 300 -TimeoutSeconds 15 `
            -Description "role '$RoleAutoId' assignment to become '$Expected'" `
            -Probe {
            $state = Get-RoleRowState $MainHwnd $RoleAutoId
            $last.assignment = if ($null -ne $state) { [string]$state.assignment } else { '' }
            if ($last.assignment -eq $Expected) { $last.assignment } else { $null }
        } -StateOf {
            param($value)
            "assignment '$($last.assignment)'"
        }
    }

    # Role rows are containers of a single-select ListBox with no checkbox: climb
    # from the labeled row to the first ancestor carrying SelectionItemPattern.
    function Select-RoleRow {
        param([IntPtr]$MainHwnd, [string]$RoleAutoId)
        $row = Wait-ElementById $MainHwnd $RoleAutoId
        Select-UiaItem -Element $row -ClimbParent
    }

    function Wait-PickerTitle {
        param([IntPtr]$MainHwnd, [string]$RoleDisplayName)
        if (-not $RoleDisplayName) { throw 'picker title wait needs a nonempty role display name.' }
        $last = @{ name = '' }
        return Wait-UiaCondition -Driver $driver -PollMilliseconds 300 -TimeoutSeconds 10 `
            -Description "the picker title naming role '$RoleDisplayName'" `
            -Probe {
            $title = Find-ElementById $MainHwnd 'CastingPickerTitle'
            $last.name = if ($null -ne $title) { [string]$title.Current.Name } else { '' }
            if ($last.name.Contains($RoleDisplayName)) { $last.name } else { $null }
        } -StateOf {
            param($value)
            "title '$($last.name)'"
        }
    }

    function Get-CastingRowState {
        param([IntPtr]$MainHwnd, [string]$VoiceId)
        $row = Find-ElementById $MainHwnd "CastingRow:$VoiceId"
        if ($null -eq $row) { return $null }
        $selectCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRowSelect')
        $checkbox = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $selectCondition)
        return [ordered]@{
            present = $true
            rowName = [string]$row.Current.Name
            checkboxPresent = ($null -ne $checkbox)
            checkboxEnabled = ($null -ne $checkbox -and $checkbox.Current.IsEnabled)
            checked = ($null -ne $checkbox -and (Get-UiaToggleState -Element $checkbox) -eq 'On')
        }
    }

    function Invoke-CastingRowSelect {
        param([IntPtr]$MainHwnd, [string]$VoiceId)
        $row = Wait-ElementById $MainHwnd "CastingRow:$VoiceId"
        $selectCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRowSelect')
        $checkbox = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $selectCondition)
        if ($null -eq $checkbox) { throw "select control not found in casting row $VoiceId" }
        if (-not $checkbox.Current.IsEnabled) { throw "select control is disabled for casting row $VoiceId" }
        [void](Set-UiaToggle -Element $checkbox -Want $true)
    }

    # The reserved-voice refusal has two surfaces: the disabled select control, and
    # the view model's restore when a container-level selection still slips
    # through. Both attempts and the post-state are recorded.
    function Attempt-SelectReservedRow {
        param([IntPtr]$MainHwnd, [string]$VoiceId)
        $row = Wait-ElementById $MainHwnd "CastingRow:$VoiceId"
        $selectCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRowSelect')
        $checkbox = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $selectCondition)
        $result = [ordered]@{
            voiceId = $VoiceId
            checkboxPresent = ($null -ne $checkbox)
            checkboxDisabled = ($null -ne $checkbox -and -not $checkbox.Current.IsEnabled)
            toggleThrew = $false
            toggleError = ''
            containerSelectAttempted = $false
        }
        if ($null -eq $checkbox) { return $result }
        try {
            [void](Set-UiaToggle -Element $checkbox -Want $true)
            Wait-UiaSettle -Driver $driver -Milliseconds 400 -Reason 'reserved-voice toggle settle'
        } catch {
            $result.toggleThrew = $true
            $result.toggleError = $_.Exception.GetType().Name + ': ' + [string]$_.Exception.Message
        }
        try {
            Select-UiaItem -Element $row -ClimbParent
            $result.containerSelectAttempted = $true
        } catch { }
        Wait-UiaSettle -Driver $driver -Milliseconds 600 -Reason 'reserved-voice restore settle'
        return $result
    }

    function Set-FilterToggle {
        param([IntPtr]$MainHwnd, [string]$AutomationId, [bool]$Want)
        $checkbox = Wait-ElementById $MainHwnd $AutomationId
        $before = Get-UiaToggleState -Element $checkbox
        [void](Set-UiaToggle -Element $checkbox -Want $Want)
        if ($before -ne (Get-UiaToggleState -Element $checkbox)) {
            Wait-UiaSettle -Driver $driver -Milliseconds 400 -Reason 'accent filter rebuild settle'
        }
    }

    function Read-ReadinessText {
        param([IntPtr]$MainHwnd)
        $element = Find-ElementById $MainHwnd 'CastingReadiness'
        if ($null -eq $element) { return '' }
        return [string]$element.Current.Name
    }

    function Read-StaleNotice {
        param([IntPtr]$MainHwnd)
        $element = Find-ElementById $MainHwnd 'CastingStaleNotice'
        if ($null -eq $element) { return '' }
        return [string]$element.Current.Name
    }

    function Wait-ReadinessText {
        param([IntPtr]$MainHwnd, [scriptblock]$Predicate)
        $last = @{ text = '' }
        return Wait-UiaCondition -Driver $driver -PollMilliseconds 400 `
            -Description 'the casting readiness text to reach the expected state' `
            -Probe {
            $last.text = Read-ReadinessText $MainHwnd
            if (& $Predicate $last.text) { $last.text } else { $null }
        } -StateOf {
            param($value)
            "readiness '$($last.text)'"
        } -EachPoll {
            $failureLines = Read-AppDialogLines
            if ($null -ne $failureLines) { throw ('unexpected failure dialog while waiting on readiness: ' + ($failureLines -join ' | ')) }
        }
    }

    # The character's preference editor: expand the row's combo, pick by name,
    # collapse. The popup realizes its items only while expanded.
    function Set-RolePreference {
        param([IntPtr]$MainHwnd, [string]$RoleAutoId, [string]$Choice)
        $row = Wait-ElementById $MainHwnd $RoleAutoId
        $comboCondition = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CastingRolePreference')
        $combo = $row.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $comboCondition)
        if ($null -eq $combo) { throw "preference combo not found in $RoleAutoId" }
        Set-UiaExpanded -Element $combo
        Wait-UiaSettle -Driver $driver -Milliseconds 400 -Reason 'preference popup realization settle'
        try {
            $nameCondition = New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::NameProperty, $Choice)
            $item = $combo.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $nameCondition)
            if ($null -eq $item) { throw "preference choice '$Choice' not offered in $RoleAutoId" }
            Select-UiaItem -Element $item
        } finally {
            Wait-UiaSettle -Driver $driver -Milliseconds 300 -Reason 'preference collapse settle'
            try { Set-UiaExpanded -Element $combo -Collapse } catch { }
        }
    }

                # The control file the staged dispatcher reads per one-shot worker spawn: the
                # outage path flips it mid-session, product code untouched.
                function Set-FixtureMode {
                    param([string]$Mode, [string]$StepName)
                    Set-Content -Path $job.WorkerModeFile -Value $Mode -Encoding Ascii
                    Add-EvidenceStep -Steps $steps -Step (@{ step = $StepName; mode = $Mode })
                }

    # The catalog as the real one-shot worker serves it: the request line goes over the same
    # JSON-lines stdin/stdout protocol the application speaks, to the same staged interpreter
    # and worker script the launched app uses.
    function Invoke-EdgeCatalogProbe {
        param([string]$AppDir, [int]$Seconds = 180)
        $startInfo = New-Object System.Diagnostics.ProcessStartInfo
        $startInfo.FileName = (Join-Path $AppDir 'runtime/edge/python.exe')
        # -B: -I implies -E, so PYTHONDONTWRITEBYTECODE does not reach this child. The probe must
        # not write bytecode into the app copy it is observing (manifest purity would fail it).
        $startInfo.Arguments = '-B -I -X utf8 "workers\edge\worker.py"'
        $startInfo.WorkingDirectory = $AppDir
        $startInfo.UseShellExecute = $false
        $startInfo.RedirectStandardInput = $true
        $startInfo.RedirectStandardOutput = $true
        $startInfo.RedirectStandardError = $true
        $startInfo.StandardOutputEncoding = [System.Text.Encoding]::UTF8
        $startInfo.StandardErrorEncoding = [System.Text.Encoding]::UTF8
        $probeProcess = [System.Diagnostics.Process]::Start($startInfo)
        try {
            # One aggregate wall deadline for the whole protocol pump; the driver owns the
            # arithmetic, and each blocking read is bounded by what remains of it.
            $probeDeadline = Get-UiaWaitDeadline -Driver $driver -TimeoutSeconds $Seconds
            $readLine = {
                param([System.Diagnostics.Process]$Process, [DateTime]$Limit)
                $remaining = [int]($Limit - [DateTime]::UtcNow).TotalMilliseconds
                if ($remaining -le 0) { throw 'edge catalog probe timed out reading the protocol stream.' }
                $task = $Process.StandardOutput.ReadLineAsync()
                if (-not $task.Wait($remaining)) { throw 'edge catalog probe timed out reading the protocol stream.' }
                return $task.Result
            }
            $handshake = & $readLine $probeProcess $probeDeadline
            if ($handshake -notmatch '"event":\s*"started"') { throw "edge catalog probe handshake unexpected: $handshake" }
            $probeProcess.StandardInput.WriteLine('{"protocol":1,"id":"smoke-catalog","op":"catalog"}')
            $probeProcess.StandardInput.Flush()
            while ($true) {
                $line = & $readLine $probeProcess $probeDeadline
                $message = $line | ConvertFrom-Json
                if ($message.event -eq 'done') {
                    $voices = @($message.voices)
                    $available = @($voices | Where-Object { ($null -eq $_.Status) -or ($_.Status -eq 'GA') } | ForEach-Object { [string]$_.ShortName })
                    return [ordered]@{
                        voiceCount = $voices.Count
                        availableCount = $available.Count
                        availableShortNames = $available
                        sourceRevision = [string]$message.source_revision
                    }
                }
                if ($message.event -eq 'error') { throw "edge catalog probe failed: $($message.category): $($message.message)" }
            }
        } finally {
            try {
                $probeProcess.StandardInput.Close()
                if (-not $probeProcess.WaitForExit(15000)) { $probeProcess.Kill() }
            } catch { }
            $probeProcess.Dispose()
        }
    }
