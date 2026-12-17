# Small window around copy_sequences.ps1.
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

$ScriptPath = Join-Path $PSScriptRoot "copy_sequences.ps1"
$DefaultBase = "C:\ProgramData\Dionex\Chromeleon\DataVaults\ChromeleonLocal"

$form = New-Object System.Windows.Forms.Form
$form.Text = "Chromeleon"
$form.StartPosition = "CenterScreen"
$form.ClientSize = New-Object System.Drawing.Size(760, 640)
$form.MinimumSize = New-Object System.Drawing.Size(640, 480)
$form.Font = New-Object System.Drawing.Font("Segoe UI", 9)

function New-Label([string]$Text, [int]$X, [int]$Y) {
    $label = New-Object System.Windows.Forms.Label
    $label.Text = $Text
    $label.Location = New-Object System.Drawing.Point($X, $Y)
    $label.AutoSize = $true
    return $label
}

$baseLabel = New-Label "База" 12 14
$baseBox = New-Object System.Windows.Forms.TextBox
$baseBox.Location = New-Object System.Drawing.Point(12, 34)
$baseBox.Width = 620
$baseBox.Anchor = "Top,Left,Right"
$baseBox.Text = $DefaultBase
$baseButton = New-Object System.Windows.Forms.Button
$baseButton.Text = "Обзор"
$baseButton.Location = New-Object System.Drawing.Point(640, 32)
$baseButton.Width = 100
$baseButton.Anchor = "Top,Right"

$readButton = New-Object System.Windows.Forms.Button
$readButton.Text = "Прочитать дерево"
$readButton.Location = New-Object System.Drawing.Point(12, 66)
$readButton.Width = 160

$treeBox = New-Object System.Windows.Forms.TextBox
$treeBox.Location = New-Object System.Drawing.Point(12, 98)
$treeBox.Size = New-Object System.Drawing.Size(728, 220)
$treeBox.Anchor = "Top,Left,Right"
$treeBox.Multiline = $true
$treeBox.ScrollBars = "Both"
$treeBox.ReadOnly = $true
$treeBox.Font = New-Object System.Drawing.Font("Consolas", 9)
$treeBox.WordWrap = $false

$folderLabel = New-Label "Папка в базе" 12 330
$folderBox = New-Object System.Windows.Forms.TextBox
$folderBox.Location = New-Object System.Drawing.Point(120, 326)
$folderBox.Width = 250
$folderBox.Text = "SEC/2026"

$nameLabel = New-Label "Сиквенс" 390 330
$nameBox = New-Object System.Windows.Forms.TextBox
$nameBox.Location = New-Object System.Drawing.Point(460, 326)
$nameBox.Width = 280
$nameBox.Anchor = "Top,Left,Right"

$toLabel = New-Label "Куда копировать" 12 362
$toBox = New-Object System.Windows.Forms.TextBox
$toBox.Location = New-Object System.Drawing.Point(120, 358)
$toBox.Width = 510
$toBox.Anchor = "Top,Left,Right"
$toButton = New-Object System.Windows.Forms.Button
$toButton.Text = "Обзор"
$toButton.Location = New-Object System.Drawing.Point(640, 356)
$toButton.Width = 100
$toButton.Anchor = "Top,Right"

$copyButton = New-Object System.Windows.Forms.Button
$copyButton.Text = "Копировать"
$copyButton.Location = New-Object System.Drawing.Point(12, 392)
$copyButton.Width = 160

$logBox = New-Object System.Windows.Forms.TextBox
$logBox.Location = New-Object System.Drawing.Point(12, 428)
$logBox.Size = New-Object System.Drawing.Size(728, 196)
$logBox.Anchor = "Top,Bottom,Left,Right"
$logBox.Multiline = $true
$logBox.ScrollBars = "Both"
$logBox.ReadOnly = $true
$logBox.Font = New-Object System.Drawing.Font("Consolas", 9)
$logBox.WordWrap = $false

$form.Controls.AddRange(@(
    $baseLabel, $baseBox, $baseButton, $readButton, $treeBox,
    $folderLabel, $folderBox, $nameLabel, $nameBox,
    $toLabel, $toBox, $toButton, $copyButton, $logBox
))

$script:running = $false

function Set-Busy([bool]$Busy) {
    $script:running = $Busy
    $readButton.Enabled = -not $Busy
    $copyButton.Enabled = -not $Busy
    $form.UseWaitCursor = $Busy
}

function Add-TargetLine([System.Windows.Forms.TextBox]$Box, [string]$Line) {
    $clean = (($Line -split "`r")[-1]).TrimEnd()
    if ([string]::IsNullOrWhiteSpace($clean)) { return }
    if ($Box -eq $treeBox) {
        $Box.AppendText($clean + [Environment]::NewLine)
        $Box.SelectionStart = $Box.TextLength
        $Box.ScrollToCaret()
        return
    }
    $prefix = $clean
    $mark = $clean.IndexOf(" [")
    if ($mark -gt 0) { $prefix = $clean.Substring(0, $mark) }
    $lines = @($Box.Lines)
    if ($lines.Count -gt 0 -and $lines[-1].StartsWith($prefix + " [")) {
        $lines[-1] = $clean
        $Box.Lines = $lines
    }
    else {
        $Box.AppendText($clean + [Environment]::NewLine)
    }
    $Box.SelectionStart = $Box.TextLength
    $Box.ScrollToCaret()
}

function Start-Chromeleon([string[]]$Arguments, [System.Windows.Forms.TextBox]$Target) {
    if ($script:running) { return }
    if ([string]::IsNullOrWhiteSpace($baseBox.Text) -or -not (Test-Path -LiteralPath $baseBox.Text)) {
        [System.Windows.Forms.MessageBox]::Show("Укажите существующий каталог базы.") | Out-Null
        return
    }
    Set-Busy $true
    $quoted = @("-NoProfile", "-File", "`"$ScriptPath`"")
    foreach ($arg in $Arguments) { $quoted += "`"$($arg.Replace('"', '\"'))`"" }
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = "powershell.exe"
    $psi.Arguments = $quoted -join " "
    $psi.UseShellExecute = $false
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.CreateNoWindow = $true
    $psi.StandardOutputEncoding = [Text.UTF8Encoding]::new($false)
    $psi.StandardErrorEncoding = [Text.UTF8Encoding]::new($false)
    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $psi
    [void]$process.Start()

    $postLine = [Action[object, string]]{
        param($targetBox, $line)
        Add-TargetLine $targetBox $line
    }.GetNewClosure()
    $finish = [Action]{ Set-Busy $false }.GetNewClosure()
    $runspace = [runspacefactory]::CreateRunspace()
    $runspace.Open()
    $worker = [powershell]::Create()
    $worker.Runspace = $runspace
    [void]$worker.AddScript({
        param($Process, $UiForm, $UiTarget, $UiLog, $PostLine, $Finish)
        function Read-Stream($Reader, $Box) {
            $buffer = New-Object System.Text.StringBuilder
            while (($code = $Reader.Read()) -ne -1) {
                $char = [char]$code
                if ($char -eq "`r" -or $char -eq "`n") {
                    $text = $buffer.ToString()
                    $buffer.Clear() | Out-Null
                    if ([string]::IsNullOrWhiteSpace($text)) { continue }
                    $UiForm.Invoke($PostLine, @($Box, $text)) | Out-Null
                }
                else {
                    [void]$buffer.Append($char)
                }
            }
        }
        Read-Stream $Process.StandardOutput $UiTarget
        Read-Stream $Process.StandardError $UiLog
        $Process.WaitForExit()
        $UiForm.Invoke($Finish) | Out-Null
    }).AddArgument($process).AddArgument($form).AddArgument($Target).AddArgument($logBox).AddArgument($postLine).AddArgument($finish)
    [void]$worker.BeginInvoke()
}

$baseButton.Add_Click({
    $dialog = New-Object System.Windows.Forms.FolderBrowserDialog
    $dialog.Description = "Каталог базы Chromeleon"
    if ($dialog.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) {
        $baseBox.Text = $dialog.SelectedPath
    }
})

$toButton.Add_Click({
    $dialog = New-Object System.Windows.Forms.FolderBrowserDialog
    $dialog.Description = "Куда копировать сиквенсы"
    if ($dialog.ShowDialog() -eq [System.Windows.Forms.DialogResult]::OK) {
        $toBox.Text = $dialog.SelectedPath
    }
})

$readButton.Add_Click({
    $treeBox.Clear()
    $logBox.Clear()
    $args = @("-Base", $baseBox.Text.Trim(), "-Read", "-Tree")
    if (-not [string]::IsNullOrWhiteSpace($folderBox.Text)) {
        $args += @("-Folder", $folderBox.Text.Trim())
    }
    Start-Chromeleon $args $treeBox
})

$copyButton.Add_Click({
    if ([string]::IsNullOrWhiteSpace($folderBox.Text)) {
        [System.Windows.Forms.MessageBox]::Show("Укажите папку в базе, например SEC/2026.") | Out-Null
        return
    }
    if ([string]::IsNullOrWhiteSpace($toBox.Text)) {
        [System.Windows.Forms.MessageBox]::Show("Укажите папку назначения.") | Out-Null
        return
    }
    $logBox.Clear()
    $args = @("-Base", $baseBox.Text.Trim(), "-Read", "-Copy", "-Folder", $folderBox.Text.Trim(), "-To", $toBox.Text.Trim())
    if (-not [string]::IsNullOrWhiteSpace($nameBox.Text)) {
        $args += @("-Name", $nameBox.Text.Trim())
    }
    Start-Chromeleon $args $logBox
})

[void]$form.ShowDialog()
