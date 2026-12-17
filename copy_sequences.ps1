# Reads a Chromeleon vault and copies one sequence folder. SELECT only.
# Sequence: -Base <vault path> -Read -Tree
param(
    [Parameter(Mandatory = $true)]
    [string]$Base,

    [switch]$Read,
    [switch]$Tree,
    [switch]$List,
    [switch]$Copy,

    [string]$Server = "localhost\SQLEXPRESS",
    [string]$Folder,
    [string]$Name,
    [string]$To
)

$ErrorActionPreference = "Stop"
try { [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false) } catch { }

$ChromeleonBin = "C:\Program Files (x86)\Thermo\Chromeleon\bin"
$script:ResolveGuard = @{}
[AppDomain]::CurrentDomain.add_AssemblyResolve({
    param($sender, $eventArgs)
    $assemblyName = ($eventArgs.Name -split ",")[0]
    if ($assemblyName -like "System*" -or $script:ResolveGuard.ContainsKey($assemblyName)) {
        return $null
    }
    $path = Join-Path $ChromeleonBin ($assemblyName + ".dll")
    if (-not (Test-Path -LiteralPath $path)) {
        return $null
    }
    $script:ResolveGuard[$assemblyName] = $true
    try {
        return [Reflection.Assembly]::LoadFrom($path)
    }
    finally {
        $script:ResolveGuard.Remove($assemblyName)
    }
})
if (-not ([type]::GetType("ChromeleonBackupCall"))) {
    Add-Type -TypeDefinition @'
using System;
using System.Linq;
using System.Reflection.Emit;
public static class ChromeleonBackupCall {
  public static string CurrentLabel;
  static int lastPercent = -1;

  public static void Start(object engine, object uris, string path, object options, string label) {
    CurrentLabel = label;
    lastPercent = -1;
    var progressEvent = engine.GetType().GetEvent("ProgressUpdated");
    Delegate handler = null;
    if (progressEvent != null) {
      var argsType = progressEvent.EventHandlerType.GetMethod("Invoke").GetParameters()[1].ParameterType;
      var method = new DynamicMethod("OnProgress", typeof(void), new[] { typeof(object), argsType }, typeof(ChromeleonBackupCall), true);
      var il = method.GetILGenerator();
      il.Emit(OpCodes.Ldarg_1);
      il.Emit(OpCodes.Call, typeof(ChromeleonBackupCall).GetMethod("Report"));
      il.Emit(OpCodes.Ret);
      handler = method.CreateDelegate(progressEvent.EventHandlerType);
      progressEvent.AddEventHandler(engine, handler);
    }
    try {
      var start = engine.GetType().GetMethods().First(item => item.Name == "Start" && item.GetParameters().Length == 8);
      start.Invoke(engine, new object[] { uris, path, "", "", options, false, null, null });
    }
    finally {
      if (handler != null) {
        progressEvent.RemoveEventHandler(engine, handler);
      }
    }
  }

  public static void Report(object args) {
    var property = args.GetType().GetProperty("Progress");
    double value = property == null ? 0 : Convert.ToDouble(property.GetValue(args, null));
    if (value <= 1) value *= 100;
    int done = Math.Max(0, Math.Min(100, (int)value));
    if (done == lastPercent) return;
    lastPercent = done;
    int filled = Math.Min(20, done / 5);
    var bar = new string('#', filled).PadRight(20, '-');
    Console.Write("\r" + (CurrentLabel + " [" + bar + "] " + done + "/100").PadRight(100));
  }
}
'@
}

if (-not $Read) {
    throw "Start with -Read. Example: -Base <vault path> -Read -Tree"
}
$actions = @($Tree, $List, $Copy | Where-Object { $_ })
if ($actions.Count -ne 1) {
    throw "After -Read pass one command: -Tree, -List, or -Copy."
}

$vaultPath = (Resolve-Path -LiteralPath $Base).Path
$mdf = @(Get-ChildItem -LiteralPath $vaultPath -Filter "*.mdf" -File)
if ($mdf.Count -ne 1) {
    throw "Expected one .mdf in $vaultPath."
}
$Database = $mdf[0].BaseName
$RawRoot = Join-Path $vaultPath "RawFiles"
if (-not (Test-Path -LiteralPath $RawRoot -PathType Container)) {
    throw "RawFiles was not found in $vaultPath."
}

$LiveVersion = "DEADBEEF-1F0C-4377-ACDA-96AD42820E39"
$TypeFolder = 2
$TypeDatasource = 3
$TypeSequence = 4
$TypeInjection = 5
$TypeSignal = 14

function Escape-Sql([string]$Value) {
    return $Value.Replace("'", "''")
}

function Normalize-Folder([string]$Path) {
    $cleaned = $Path.Trim().Trim("/").Replace("\", "/")
    if ($cleaned.StartsWith("ChromeleonLocal/")) {
        $cleaned = $cleaned.Substring("ChromeleonLocal/".Length)
    }
    if ([string]::IsNullOrWhiteSpace($cleaned)) {
        throw "Folder path is empty."
    }
    return $cleaned
}

function Invoke-ChromeleonQuery([string]$Query) {
    $wrapped = "SET NOCOUNT ON; $Query FOR XML PATH('row'), ROOT('rows')"
    $output = & sqlcmd -S $Server -d $Database -E -y 0 -l 15 -t 30 -Q $wrapped
    if ($LASTEXITCODE -ne 0) {
        throw "sqlcmd failed."
    }
    $text = (($output | ForEach-Object { $_.TrimEnd() }) -join "").Trim()
    if ([string]::IsNullOrWhiteSpace($text)) {
        return @()
    }
    $xml = [xml]$text
    $rows = @($xml.rows.row)
    return $rows
}

function Get-TreeNodes {
    $query = @"
SELECT
  CONVERT(varchar(36), VERSION_OBJECT_ID) AS ObjectId,
  CONVERT(varchar(36), PARENT_ID) AS ParentId,
  NAME AS Name,
  TYPE AS Kind
FROM CJ_VERSION
WHERE TYPE IN ($TypeDatasource, $TypeFolder, $TypeSequence)
  AND VERSION_INVALIDATE_TXN_ID = '$LiveVersion'
"@
    return @(Invoke-ChromeleonQuery $query)
}

function Get-FolderPath($Node, $ById) {
    $parts = @([string]$Node.Name)
    $parent = $ById[[string]$Node.ParentId]
    while ($null -ne $parent -and [int]$parent.Kind -eq $TypeFolder) {
        $parts = @([string]$parent.Name) + $parts
        $parent = $ById[[string]$parent.ParentId]
    }
    return ($parts -join "/")
}

function Write-Tree([string]$SelectedFolder) {
    $nodes = Get-TreeNodes
    $byParent = @{}
    $byId = @{}
    foreach ($node in $nodes) {
        $id = [string]$node.ObjectId
        $byId[$id] = $node
        $parentId = [string]$node.ParentId
        if (-not $byParent.ContainsKey($parentId)) {
            $byParent[$parentId] = @()
        }
        $byParent[$parentId] += $node
    }
    foreach ($key in @($byParent.Keys)) {
        $byParent[$key] = @($byParent[$key] | Sort-Object @{ Expression = { [int]$_.Kind -eq $TypeFolder }; Descending = $true }, @{ Expression = { [string]$_.Name }; Ascending = $true })
    }

    $roots = @($nodes | Where-Object { [int]$_.Kind -eq $TypeDatasource })
    if ($SelectedFolder) {
        $roots = @($nodes | Where-Object { [int]$_.Kind -eq $TypeFolder -and (Get-FolderPath $_ $byId) -eq $SelectedFolder })
        if ($roots.Count -eq 0) {
            throw "Folder '$SelectedFolder' was not found."
        }
    }
    $roots = @($roots | Sort-Object { [string]$_.Name })

    function Walk($Node, [string]$Prefix, [bool]$Last, [bool]$Top) {
        $branch = ""
        if (-not $Top) {
            $branch = $(if ($Last) { "``-- " } else { "|-- " })
        }
        Write-Output ("{0}{1}{2}" -f $Prefix, $branch, [string]$Node.Name)
        $childPrefix = ""
        if (-not $Top) {
            $childPrefix = $Prefix + $(if ($Last) { "    " } else { "|   " })
        }
        $children = @()
        $id = [string]$Node.ObjectId
        if ($byParent.ContainsKey($id)) {
            $children = @($byParent[$id])
        }
        for ($i = 0; $i -lt $children.Count; $i++) {
            Walk $children[$i] $childPrefix ($i -eq ($children.Count - 1)) $false
        }
    }

    for ($i = 0; $i -lt $roots.Count; $i++) {
        Walk $roots[$i] "" ($i -eq ($roots.Count - 1)) $true
    }
}

function Get-SequenceRows([string]$VaultFolder, [string]$SequenceName, [switch]$IncludeNested) {
    $folderSql = Escape-Sql $VaultFolder
    $nameFilter = ""
    if ($SequenceName) {
        $nameFilter = "AND seq.NAME = '$(Escape-Sql $SequenceName)'"
    }
    $folderExpr = @"
CASE
        WHEN container.PATH IS NULL OR container.PATH = '' THEN folder.NAME
        ELSE container.PATH + '/' + folder.NAME
      END
"@
    $folderMatch = "$folderExpr = '$folderSql'"
    if ($IncludeNested) {
        $likeFolder = Escape-Sql ($VaultFolder.Replace("%", "[%]").Replace("_", "[_]").Replace("[", "[[]"))
        $folderMatch = "($folderExpr = '$folderSql' OR $folderExpr LIKE '$likeFolder/%')"
    }
    $query = @"
SELECT
  CONVERT(varchar(36), seq.VERSION_OBJECT_ID) AS ObjectId,
  seq.NAME AS Name,
  CASE
    WHEN container.PATH IS NULL OR container.PATH = '' THEN folder.NAME
    ELSE container.PATH + '/' + folder.NAME
  END AS FolderPath
FROM CJ_VERSION AS seq
JOIN CJ_VERSION AS folder
  ON folder.VERSION_OBJECT_ID = seq.PARENT_ID
 AND folder.TYPE = $TypeFolder
 AND folder.VERSION_INVALIDATE_TXN_ID = '$LiveVersion'
JOIN CJ_CONTAINER AS container
  ON container.ID = folder.VERSION_OBJECT_ID
WHERE seq.TYPE = $TypeSequence
  AND seq.VERSION_INVALIDATE_TXN_ID = '$LiveVersion'
  AND $folderMatch
  $nameFilter
ORDER BY FolderPath, seq.NAME
"@
    return @(Invoke-ChromeleonQuery $query)
}

function Format-Volume($Value) {
    if ($null -eq $Value -or [string]::IsNullOrWhiteSpace([string]$Value)) {
        return ""
    }
    return ("{0:G}" -f [double]$Value)
}

function Test-SequencePresent([string]$Destination, [string]$SequenceName) {
    $asCmbx = Join-Path $Destination ($SequenceName + ".cmbx")
    return Test-Path -LiteralPath $asCmbx
}

function Initialize-Chromeleon {
    if ($script:ChromeleonReady) { return }
    $common = [Reflection.Assembly]::LoadFrom((Join-Path $ChromeleonBin "Dionex.Chromeleon.Common.dll"))
    [void]$common.GetType("Dionex.Chromeleon.Common.UserManagement.Logon.LogonData").GetMethod("DoOperatingSystemLogon").Invoke($null, @())
    $data = [Reflection.Assembly]::LoadFrom((Join-Path $ChromeleonBin "Dionex.DataAccess.dll"))
    $cache = [Activator]::CreateInstance($data.GetType("Dionex.Chromeleon.Data.ItemCache"))
    $script:ChromeleonScope = [Activator]::CreateInstance($data.GetType("Dionex.Chromeleon.Data.CacheScope"), @($cache))
    $script:ChromeleonReady = $true
}

function Get-SequenceUri([string]$VaultFolder, [string]$SequenceName) {
    $hostName = $env:COMPUTERNAME.ToLowerInvariant()
    $segments = @($hostName, $Database) + ($VaultFolder -split "/") + ($SequenceName + ".seq")
    $escaped = $segments | ForEach-Object { [Uri]::EscapeDataString($_) }
    return [Uri]("chrom://" + ($escaped -join "/"))
}

function Export-Cmbx([string]$VaultFolder, [string]$SequenceName, [string]$Destination, [scriptblock]$OnProgress) {
    Initialize-Chromeleon
    $target = Join-Path $Destination ($SequenceName + ".cmbx")
    $engineAssembly = [Reflection.Assembly]::LoadFrom((Join-Path $ChromeleonBin "Dionex.BackupRestore.Engine.dll"))
    $engine = $engineAssembly.GetType("Dionex.BackupRestore.Engine.Backup").GetMethod("GetBackupEngine").Invoke($null, @($false, [version]"2.0"))
    $uris = New-Object "System.Collections.Generic.List[System.Uri]"
    [void]$uris.Add((Get-SequenceUri $VaultFolder $SequenceName))
    $options = [Dionex.BackupRestore.Engine.BackupOptions]::IncludeAllData
    [ChromeleonBackupCall]::CurrentLabel = "$VaultFolder/$SequenceName"
    [ChromeleonBackupCall]::Start($engine, $uris, $target, $options, [ChromeleonBackupCall]::CurrentLabel)
    if (-not (Test-Path -LiteralPath $target) -or (Get-Item -LiteralPath $target).Length -lt 1000) {
        if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Force }
        throw "Chromeleon did not write a cmbx for $SequenceName."
    }
    if ($OnProgress) { & $OnProgress 100 100 }
}

function Write-SequenceProgress([string]$Label, [int]$Done, [int]$Total, [string]$Status) {
    $width = 20
    $filled = 0
    if ($Total -gt 0) {
        $filled = [Math]::Min($width, [int][Math]::Floor($width * $Done / $Total))
    }
    if ($Status -eq "ok" -or $Status.StartsWith("error")) {
        $filled = $width
    }
    $bar = (("#" * $filled).PadRight($width, "-"))
    $line = "{0} [{1}] {2}" -f $Label, $bar, $Status
    Write-Host ("`r" + $line.PadRight(100)) -NoNewline
    if ($Status -eq "ok" -or $Status.StartsWith("error")) {
        Write-Host ""
    }
}

if ($Tree) {
    $selected = $null
    if ($PSBoundParameters.ContainsKey("Folder")) {
        $selected = Normalize-Folder $Folder
    }
    Write-Tree $selected
}
elseif ($List) {
    if (-not $PSBoundParameters.ContainsKey("Folder")) {
        throw "-List requires -Folder, for example -Folder SEC/2026."
    }
    $vaultFolder = Normalize-Folder $Folder
    foreach ($row in @(Get-SequenceRows $vaultFolder $null)) {
        Write-Output ([string]$row.Name)
    }
}
elseif ($Copy) {
    if (-not $PSBoundParameters.ContainsKey("Folder")) {
        throw "-Copy requires -Folder, for example -Folder SEC/2026."
    }
    if ([string]::IsNullOrWhiteSpace($To)) {
        throw "-Copy requires -To."
    }
    $vaultFolder = Normalize-Folder $Folder
    if (-not (Test-Path $To)) {
        New-Item -ItemType Directory -Path $To | Out-Null
    }
    $rows = @(Get-SequenceRows $vaultFolder $(if ($PSBoundParameters.ContainsKey("Name")) { $Name } else { $null }) -IncludeNested)
    if ($PSBoundParameters.ContainsKey("Name") -and $rows.Count -eq 0) {
        throw "Sequence '$Name' was not found in $vaultFolder."
    }
    $copied = 0
    $failed = 0
    $skipped = 0
    foreach ($row in $rows) {
        $sequenceName = [string]$row.Name
        $sequenceFolder = [string]$row.FolderPath
        $label = "$sequenceFolder/$sequenceName"
        if (Test-SequencePresent $To $sequenceName) {
            Write-Host "$label [--------------------] skip"
            $skipped++
            continue
        }
        $target = Join-Path $To $sequenceName
        try {
            $progressLabel = $label
            Export-Cmbx $sequenceFolder $sequenceName $To {
                param($done, $total)
                Write-SequenceProgress $progressLabel $done $total "$done/$total"
            }
            Write-SequenceProgress $label 1 1 "ok"
            $copied++
        }
        catch {
            $cmbxPath = Join-Path $To ($sequenceName + ".cmbx")
            if (Test-Path -LiteralPath $cmbxPath) {
                Remove-Item -LiteralPath $cmbxPath -Force
            }
            if (Test-Path -LiteralPath $target) {
                Remove-Item -LiteralPath $target -Recurse -Force -ErrorAction SilentlyContinue
            }
            $message = $_.Exception.Message
            Write-SequenceProgress $label 0 1 "error: $message"
            $failed++
        }
    }
    Write-Host "copied $copied, skipped $skipped, errors $failed"
}
