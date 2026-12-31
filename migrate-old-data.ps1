<#
migrate-old-data.ps1 — convert 2.0.0 (and earlier) data\ to the 2.0.1 layout.

Standalone helper, NOT bundled with the app (not part of the build / package / release).

What it does:
  - old single library data\imports\ held manually imported originals AND derived assets
    (mesh-group replacements: "Replace": true; export-time cross-slot copies: "Origin": "auto").
    2.0.1 expects originals in data\imports\ and all derived assets in data\exports\.
  - moves derived asset folders from data\imports\<name>\ to data\exports\<name>\,
    rewrites asset.json to the new schema (Kind = replace / cross-slot, From = source mesh name,
    drops the old Origin / Replace fields),
  - fills in missing Files entries from what is actually on disk (same rule as the app's
    HealTruncatedFiles),
  - backs up data\imports + data\exports into data-backup-<timestamp>.zip before changing anything,
  - prints a summary. Safe to run more than once (idempotent).

What it does NOT do:
  - data\imports\index.json (shared registry) is left as-is,
  - edits.json / npc-edits.json / favorites.json / settings.json / prefs.json / logs are not touched,
  - old saved cross-slot style references (edits.json slot pointing at a mesh from another slot)
    are not converted offline (that needs the RSZ shell builder): after migrating, open 2.0.1 and
    press Save once on the affected style rows — SaveNow converts them automatically.

Usage:
  powershell -NoProfile -ExecutionPolicy Bypass -File .\migrate-old-data.ps1 [data-dir] [-DryRun]
  (or double-click migrate-old-data.cmd / drag a data folder onto it)
#>
[CmdletBinding()]
param(
    [Parameter(Position = 0)]
    [string]$DataDir = "",
    [switch]$DryRun
)

$ErrorActionPreference = 'Stop'

function Resolve-DataDir([string]$given) {
    $cands = New-Object System.Collections.Generic.List[string]
    if ($given) {
        $cands.Add($given)
        $cands.Add((Join-Path $given 'data'))
    } else {
        $cands.Add((Join-Path (Get-Location).Path 'data'))
        if ($PSScriptRoot) { $cands.Add((Join-Path $PSScriptRoot 'data')) }
    }
    foreach ($c in $cands) {
        if (-not $c) { continue }
        if (-not (Test-Path -LiteralPath $c -PathType Container)) { continue }
        $imp = Join-Path $c 'imports'
        $exp = Join-Path $c 'exports'
        if ((Test-Path -LiteralPath $imp -PathType Container) -or (Test-Path -LiteralPath $exp -PathType Container)) {
            return (Resolve-Path -LiteralPath $c).Path
        }
    }
    return $null
}

function Has-Prop($obj, [string]$name) {
    return ($null -ne $obj.PSObject.Properties[$name])
}

function Get-Prop($obj, [string]$name) {
    if ($null -ne $obj.PSObject.Properties[$name]) { return $obj.PSObject.Properties[$name].Value }
    return $null
}

function Set-Prop($obj, [string]$name, $value) {
    if ($null -ne $obj.PSObject.Properties[$name]) { $obj.PSObject.Properties[$name].Value = $value }
    else { $obj | Add-Member -NotePropertyName $name -NotePropertyValue $value }
}

function Remove-Prop($obj, [string]$name) {
    if ($null -ne $obj.PSObject.Properties[$name]) { $obj.PSObject.Properties.Remove($name) }
}

function Read-Manifest([string]$path) {
    $raw = [System.IO.File]::ReadAllText($path, [System.Text.Encoding]::UTF8)
    return ($raw | ConvertFrom-Json)
}

function Write-Manifest([string]$path, $obj) {
    $text = ConvertTo-Json -InputObject $obj -Depth 20
    $enc = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText($path, $text + "`r`n", $enc)
}

function Get-DiskFiles([string]$dir) {
    $prefix = $dir.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar
    $list = New-Object System.Collections.Generic.List[string]
    Get-ChildItem -LiteralPath $dir -Recurse -File -Force | ForEach-Object {
        $full = $_.FullName
        if ($full.StartsWith($prefix, [System.StringComparison]::OrdinalIgnoreCase)) {
            $rel = $full.Substring($prefix.Length).Replace('\', '/')
            if ($rel -ne 'asset.json') { $list.Add($rel) }
        }
    }
    $list.Sort([System.StringComparer]::Ordinal)
    return $list
}

function Test-SafeName([string]$name) {
    if ([string]::IsNullOrWhiteSpace($name)) { return $false }
    if ($name.IndexOfAny([System.IO.Path]::GetInvalidFileNameChars()) -ge 0) { return $false }
    if ($name.Contains('/') -or $name.Contains('\') -or $name.Contains('..')) { return $false }
    return ($name -ne '.')
}

# Fill in Files entries for files present on disk but missing from asset.json (app: HealTruncatedFiles).
# Returns $true when the manifest was changed.
function Repair-Files($manifest, [string]$dir) {
    $disk = Get-DiskFiles $dir
    $existing = New-Object System.Collections.Generic.List[string]
    $have = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::Ordinal)
    $cur = Get-Prop $manifest 'Files'
    if ($null -ne $cur) {
        foreach ($f in @($cur)) {
            if ($f -is [string] -and $f.Length -gt 0 -and $have.Add($f)) { $existing.Add($f) }
        }
    }
    $missing = New-Object System.Collections.Generic.List[string]
    foreach ($f in $disk) {
        if (-not $have.Contains($f)) { $missing.Add($f) }
    }
    if ($missing.Count -eq 0) { return $false }
    foreach ($f in $missing) { $existing.Add($f) }
    $arr = New-Object string[] $existing.Count
    $existing.CopyTo($arr)
    Set-Prop $manifest 'Files' $arr
    return $true
}

$data = Resolve-DataDir $DataDir
if (-not $data) {
    Write-Host "ERROR: cannot find a data folder (expected <dir>\imports or <dir>\exports)." -ForegroundColor Red
    Write-Host "Usage: powershell -NoProfile -ExecutionPolicy Bypass -File .\migrate-old-data.ps1 [data-dir] [-DryRun]"
    exit 1
}
$imports = Join-Path $data 'imports'
$exports = Join-Path $data 'exports'

Write-Host "Data folder : $data"
if ($DryRun) { Write-Host "Mode        : DRY RUN (nothing will be changed)" -ForegroundColor Yellow }

$moves = New-Object System.Collections.Generic.List[object]
$heals = New-Object System.Collections.Generic.List[string]
$warnings = New-Object System.Collections.Generic.List[string]

# ---- scan imports ----
if (Test-Path -LiteralPath $imports -PathType Container) {
    foreach ($dir in (Get-ChildItem -LiteralPath $imports -Directory -Force)) {
        if ($dir.Name.StartsWith('.')) { continue }
        $mp = Join-Path $dir.FullName 'asset.json'
        if (-not (Test-Path -LiteralPath $mp -PathType Leaf)) { continue }
        $m = $null
        try { $m = Read-Manifest $mp }
        catch { $warnings.Add("unreadable manifest: $($dir.Name)\asset.json ($($_.Exception.Message))"); continue }
        $name = [string](Get-Prop $m 'Name')
        if ([string]::IsNullOrWhiteSpace($name)) { $name = $dir.Name }
        if ($name -ne $dir.Name) {
            $warnings.Add("folder name != manifest Name: imports\$($dir.Name) (Name=$name) - skipped")
            continue
        }
        $kind = [string](Get-Prop $m 'Kind')
        if ([string]::IsNullOrWhiteSpace($kind)) {
            $origin = [string](Get-Prop $m 'Origin')
            $replace = Get-Prop $m 'Replace'
            if ($origin -eq 'auto') { $kind = 'cross-slot' }
            elseif ($replace -eq $true) { $kind = 'replace' }
        }
        if ($kind -in @('replace', 'edited', 'cross-slot')) {
            $from = [string](Get-Prop $m 'From')
            if ([string]::IsNullOrWhiteSpace($from)) {
                $src = [string](Get-Prop $m 'Source')
                if ($kind -eq 'cross-slot' -and $src) { $from = $src }
                elseif ($kind -in @('replace', 'edited')) { $from = $name }
            }
            if ([string]::IsNullOrWhiteSpace($from)) {
                $warnings.Add("derived asset has no From/Source: imports\$name ($kind) - skipped")
                continue
            }
            $moves.Add([pscustomobject]@{ Dir = $dir; ManifestPath = $mp; Manifest = $m; Name = $name; Kind = $kind; From = $from })
        } else {
            # plain import original: only repair truncated Files
            if (Repair-Files $m $dir.FullName) {
                $heals.Add("imports\$name\asset.json")
                if (-not $DryRun) { Write-Manifest $mp $m }
            }
        }
    }
}

# ---- repair Files on existing exports (idempotent, normally no-op) ----
if (Test-Path -LiteralPath $exports -PathType Container) {
    foreach ($dir in (Get-ChildItem -LiteralPath $exports -Directory -Force)) {
        if ($dir.Name.StartsWith('.')) { continue }
        $mp = Join-Path $dir.FullName 'asset.json'
        if (-not (Test-Path -LiteralPath $mp -PathType Leaf)) { continue }
        $m = $null
        try { $m = Read-Manifest $mp } catch { continue }
        if (Repair-Files $m $dir.FullName) {
            $heals.Add("exports\$($dir.Name)\asset.json")
            if (-not $DryRun) { Write-Manifest $mp $m }
        }
    }
}

$hasWork = ($moves.Count -gt 0) -or ($heals.Count -gt 0)
if (-not $hasWork) {
    Write-Host "Nothing to migrate: no derived assets under imports\, no manifest repairs needed." -ForegroundColor Green
    foreach ($w in $warnings) { Write-Host "  WARN: $w" -ForegroundColor Yellow }
    exit 0
}

# ---- backup (imports + exports only; webview2 cache / logs / rsz_template are not touched) ----
$backupZip = $null
if (-not $DryRun) {
    $parent = Split-Path -Parent $data
    if (-not $parent) { $parent = $data }
    $backupZip = Join-Path $parent ("data-backup-" + (Get-Date -Format 'yyyyMMdd-HHmmss') + ".zip")
    $paths = New-Object System.Collections.Generic.List[string]
    if (Test-Path -LiteralPath $imports -PathType Container) { $paths.Add($imports) }
    if (Test-Path -LiteralPath $exports -PathType Container) { $paths.Add($exports) }
    try {
        Compress-Archive -Path $paths.ToArray() -DestinationPath $backupZip -CompressionLevel Optimal -Force
    } catch {
        Write-Host "ERROR: backup failed ($($_.Exception.Message)); aborting, nothing changed." -ForegroundColor Red
        exit 1
    }
    Write-Host "Backup      : $backupZip"
}

# ---- apply moves ----
$movedByKind = @{ 'replace' = 0; 'edited' = 0; 'cross-slot' = 0 }
$conflicts = 0
if ($moves.Count -gt 0 -and -not $DryRun) {
    if (-not (Test-Path -LiteralPath $exports -PathType Container)) {
        New-Item -ItemType Directory -Path $exports -Force | Out-Null
    }
}
foreach ($mv in $moves) {
    $dest = Join-Path $exports $mv.Name
    $m = $mv.Manifest
    Remove-Prop $m 'Origin'
    Remove-Prop $m 'Replace'
    Set-Prop $m 'Kind' $mv.Kind
    Set-Prop $m 'From' $mv.From
    [void](Repair-Files $m $mv.Dir.FullName)
    $exists = Test-Path -LiteralPath $dest
    if ($DryRun) {
        if ($exists) { Write-Host ("  WOULD KEEP exports\{0} and move imports\{0} to backup (conflict)" -f $mv.Name) -ForegroundColor Yellow; $conflicts++ }
        else { Write-Host ("  WOULD MOVE imports\{0} -> exports\{0}  [{1}]  From={2}" -f $mv.Name, $mv.Kind, $mv.From); $movedByKind[$mv.Kind] = $movedByKind[$mv.Kind] + 1 }
        continue
    }
    if ($exists) {
        # keep the exports copy; move the stale imports folder out of the scan roots
        $conflictRoot = Join-Path $data ("backups\migrate-conflicts-" + (Get-Date -Format 'yyyyMMdd-HHmmss'))
        New-Item -ItemType Directory -Path $conflictRoot -Force | Out-Null
        Write-Manifest $mv.ManifestPath $m
        Move-Item -LiteralPath $mv.Dir.FullName -Destination (Join-Path $conflictRoot $mv.Name)
        $warnings.Add("conflict: exports\$($mv.Name) already exists; kept it and moved imports copy to $conflictRoot")
        $conflicts++
        Write-Host ("  CONFLICT exports\{0} exists -> imports copy backed up, exports kept" -f $mv.Name) -ForegroundColor Yellow
        continue
    }
    Write-Manifest $mv.ManifestPath $m
    Move-Item -LiteralPath $mv.Dir.FullName -Destination $dest
    $movedByKind[$mv.Kind] = $movedByKind[$mv.Kind] + 1
    Write-Host ("  MOVE imports\{0} -> exports\{0}  [{1}]  From={2}" -f $mv.Name, $mv.Kind, $mv.From)
}

Write-Host ""
$movedCount = $movedByKind['replace'] + $movedByKind['edited'] + $movedByKind['cross-slot']
if ($DryRun) {
    Write-Host ("Dry run: would move {0} derived asset(s) (replace={1}, edited={2}, cross-slot={3}), repair {4} manifest(s), conflicts={5}." -f `
        $movedCount, $movedByKind['replace'], $movedByKind['edited'], $movedByKind['cross-slot'], $heals.Count, $conflicts)
    exit 0
}

Write-Host ("Done: moved {0} derived asset(s) (replace={1}, edited={2}, cross-slot={3}), repaired {4} manifest(s), conflicts={5}." -f `
    $movedCount, $movedByKind['replace'], $movedByKind['edited'], $movedByKind['cross-slot'], $heals.Count, $conflicts) -ForegroundColor Green
if ($heals.Count -gt 0) {
    Write-Host "Manifests repaired (Files filled from disk):"
    foreach ($h in $heals) { Write-Host "  $h" }
}
if ($backupZip) { Write-Host "Backup zip  : $backupZip" }
Write-Host ""
Write-Host "Note: old saved cross-slot style references in edits.json are NOT converted offline." -ForegroundColor Yellow
Write-Host "      Open DD2OutfitEditor 2.0.1, open each style that used a cross-slot mesh and press Save once;"
Write-Host "      saving converts them to target-slot assets automatically (keeping the selected material)."
foreach ($w in $warnings) { Write-Host "  WARN: $w" -ForegroundColor Yellow }
