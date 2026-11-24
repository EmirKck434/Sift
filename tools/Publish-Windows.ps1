#Requires -Version 5.1
[CmdletBinding()]
param(
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9._-]{0,48}$')]
    [string]$BuildId = ((Get-Date -Format 'yyyyMMdd-HHmmss') + '-' + [Guid]::NewGuid().ToString('N').Substring(0,8))
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Assert-NoLinks([string]$Path) {
    for ($item = [IO.Path]::GetFullPath($Path); $item; $item = [IO.Path]::GetDirectoryName($item)) {
        if (Test-Path -LiteralPath $item) {
            if ((Get-Item -LiteralPath $item -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "Linked output path refused: $item"
            }
        }
    }
}

function Write-NewText([string]$Path, [string]$Text) {
    $stream = [IO.FileStream]::new($Path, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try {
        $bytes = [Text.UTF8Encoding]::new($false).GetBytes($Text)
        $stream.Write($bytes, 0, $bytes.Length)
        $stream.Flush($true)
    } finally { $stream.Dispose() }
}

function Get-TreeFiles([string]$Root) {
    # Walk explicitly so links are rejected before entering a directory.
    foreach ($item in Get-ChildItem -LiteralPath $Root -Force) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Linked input refused: $($item.FullName)" }
        if ($item.PSIsContainer) { Get-TreeFiles $item.FullName } else { $item }
    }
}

function Get-RelativeName([string]$Root, [string]$File) {
    $prefix = [IO.Path]::GetFullPath($Root).TrimEnd('\') + '\'
    $full = [IO.Path]::GetFullPath($File)
    if (-not $full.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { throw "Path escaped package root: $File" }
    return $full.Substring($prefix.Length).Replace('\','/')
}

function Assert-PackageName([string]$Name) {
    if ($Name -match '(^|/)(bin|obj|\.vs|Runner)(/|$)|Sift\.Tests|\.Runner|\.(pdb|tmp|log|cs|csproj|ps1|user|suo|lock)$') {
        throw "Unexpected package input: $Name"
    }
    # These are generated deployment manifests, not user settings or history.
    if ($Name.EndsWith('.json', [StringComparison]::OrdinalIgnoreCase) -and
        $Name -cnotin @('Sift.deps.json','Sift.runtimeconfig.json')) { throw "Unexpected JSON in package: $Name" }
}

function Get-ExeIconCount([string]$Path) {
    # Read PE resource tables without loading or executing the application.
    $bytes = [IO.File]::ReadAllBytes($Path)
    $pe = [BitConverter]::ToInt32($bytes, 0x3c)
    if ([BitConverter]::ToUInt32($bytes, $pe) -ne 0x4550) { throw 'Invalid PE signature' }
    $machine = [BitConverter]::ToUInt16($bytes, $pe + 4)
    if ($machine -ne 0x8664) { throw 'The apphost is not Windows x64' }
    $sections = [BitConverter]::ToUInt16($bytes, $pe + 6)
    $optional = $pe + 24
    $optionalLength = [BitConverter]::ToUInt16($bytes, $pe + 20)
    if ([BitConverter]::ToUInt16($bytes, $optional) -ne 0x20b) { throw 'Expected PE32+ apphost' }
    $resourceRva = [BitConverter]::ToUInt32($bytes, $optional + 112 + 16)
    $resourceOffset = $null
    for ($i = 0; $i -lt $sections; $i++) {
        $section = $optional + $optionalLength + 40 * $i
        $rva = [BitConverter]::ToUInt32($bytes, $section + 12)
        $size = [Math]::Max([BitConverter]::ToUInt32($bytes, $section + 8), [BitConverter]::ToUInt32($bytes, $section + 16))
        if ($resourceRva -ge $rva -and $resourceRva -lt $rva + $size) {
            $resourceOffset = [int]([BitConverter]::ToUInt32($bytes, $section + 20) + $resourceRva - $rva)
            break
        }
    }
    if ($null -eq $resourceOffset) { throw 'PE resource directory missing' }
    $count = [BitConverter]::ToUInt16($bytes, $resourceOffset + 12) + [BitConverter]::ToUInt16($bytes, $resourceOffset + 14)
    $iconCount = 0; $groups = 0
    for ($i = 0; $i -lt $count; $i++) {
        $entry = $resourceOffset + 16 + 8 * $i
        $type = [BitConverter]::ToUInt32($bytes, $entry)
        if ($type -in @(3,14)) {
            $child = [BitConverter]::ToUInt32($bytes, $entry + 4)
            if (($child -band 0x80000000L) -eq 0) { throw 'Invalid icon resource directory' }
            $offset = $resourceOffset + [int]($child -band 0x7fffffff)
            $items = [BitConverter]::ToUInt16($bytes, $offset + 12) + [BitConverter]::ToUInt16($bytes, $offset + 14)
            if ($type -eq 3) { $iconCount = $items } else { $groups = $items }
        }
    }
    if ($iconCount -lt 9 -or $groups -lt 1) { throw 'Expected multi-size application icon resources missing' }
    return $iconCount
}

$repo = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$project = Join-Path $repo 'Sift\Sift.csproj'
[xml]$xml = [IO.File]::ReadAllText($project)
$version = [string]$xml.Project.PropertyGroup.Version
$fileVersion = [string]$xml.Project.PropertyGroup.FileVersion
if ($version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$') { throw 'Invalid project version' }
$packageName = "Sift-$version-win-x64"
$run = Join-Path $repo "artifacts\windows\$packageName-$BuildId"
if (-not $run.StartsWith($repo + '\', [StringComparison]::OrdinalIgnoreCase)) { throw 'Output is outside repository' }
Assert-NoLinks $run
if (Test-Path -LiteralPath $run) { throw "Output already exists; nothing was deleted or replaced: $run" }

Push-Location $repo
try {
    $commit = [string](& git rev-parse HEAD)
    if ($LASTEXITCODE -ne 0 -or $commit -notmatch '^[a-f0-9]{40}$') { throw 'Cannot determine Git commit' }
    $gitState = @(& git status --porcelain --untracked-files=normal)
    if ($LASTEXITCODE -ne 0) { throw 'Cannot read Git status' }
    $dirty = $gitState.Count -gt 0
    $information = "$version+$commit"
    if ($dirty) { $information += '.dirty' }
    $sdk = [string](& dotnet --version)
    if ($LASTEXITCODE -ne 0) { throw 'Cannot read .NET SDK version' }
    $installedRuntimes = @(& dotnet --list-runtimes)
    if ($LASTEXITCODE -ne 0) { throw 'Cannot read installed runtimes' }
    [IO.Directory]::CreateDirectory($run) | Out-Null
    Write-NewText (Join-Path $run 'build-inputs.txt') ("SDK: $sdk`r`nCommit: $commit`r`nSourceDirty: $dirty`r`nInformationalVersion: $information`r`nInstalled runtimes (not the bundled runtime):`r`n" + ($installedRuntimes -join "`r`n"))

    $published = Join-Path $run 'publish'
    $build = Join-Path $run 'build'
    $argsList = @('publish', $project, '--configuration', 'Release', '--runtime', 'win-x64', '--self-contained', 'true',
        '--artifacts-path', $build, '--output', $published, '--nologo', '-nodeReuse:false',
        '-p:UseAppHost=true', '-p:PublishSingleFile=false', '-p:PublishTrimmed=false', '-p:PublishAot=false', '-p:PublishReadyToRun=false',
        '-p:BuildProjectReferences=false', '-p:TreatWarningsAsErrors=true',
        "-p:Version=$version", "-p:InformationalVersion=$information", '-p:IncludeSourceRevisionInInformationalVersion=false')
    Write-Host "Publishing only $project"
    Write-Host "SDK $sdk; commit $commit; modified sources: $dirty"
    # Unique --artifacts-path isolates ALL bin/obj outputs. No Debug/old Release inputs are copied.
    & dotnet @argsList 2>&1 | Tee-Object -FilePath (Join-Path $run 'publish.log') | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Publish failed; partial output retained at $run" }
    $warnings = @(Select-String -LiteralPath (Join-Path $run 'publish.log') -Pattern '\bwarning\s+[A-Z]+\d+\b|\buyar[\u0131i]\s+[A-Z]+\d+\b')
    if ($warnings.Count -gt 0) { throw 'Publish reported warnings; package was not created' }

    $required = @('Sift.exe','Sift.dll','Sift.deps.json','Sift.runtimeconfig.json','coreclr.dll','hostfxr.dll','hostpolicy.dll',
        'System.Private.CoreLib.dll','System.Windows.Forms.dll','System.Drawing.Common.dll')
    foreach ($name in $required) {
        if (-not (Test-Path -LiteralPath (Join-Path $published $name) -PathType Leaf)) { throw "Missing deployment file: $name" }
    }
    $config = Get-Content -Encoding UTF8 -LiteralPath (Join-Path $published 'Sift.runtimeconfig.json') -Raw | ConvertFrom-Json
    $frameworks = @($config.runtimeOptions.includedFrameworks)
    if (@($frameworks | Where-Object { $_.name -eq 'Microsoft.NETCore.App' }).Count -ne 1 -or
        @($frameworks | Where-Object { $_.name -eq 'Microsoft.WindowsDesktop.App' }).Count -ne 1 -or
        @($frameworks | Where-Object { $_.version -notmatch '^10\.' }).Count -gt 0) { throw 'Invalid self-contained runtime configuration' }
    $deps = Get-Content -Encoding UTF8 -LiteralPath (Join-Path $published 'Sift.deps.json') -Raw | ConvertFrom-Json
    if (-not $deps.runtimeTarget.name.EndsWith('/win-x64')) { throw 'Incorrect deployment runtime target' }

    $exe = Join-Path $published 'Sift.exe'; $dll = Join-Path $published 'Sift.dll'
    $metadata = [Diagnostics.FileVersionInfo]::GetVersionInfo($dll)
    $exeMetadata = [Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
    $assemblyVersion = [Reflection.AssemblyName]::GetAssemblyName($dll).Version.ToString()
    if ($assemblyVersion -ne '0.1.0.0' -or $metadata.FileVersion -ne $fileVersion -or $metadata.ProductVersion -cne $information -or
        $exeMetadata.FileVersion -ne $metadata.FileVersion -or $exeMetadata.ProductVersion -cne $information) { throw 'Version metadata mismatch' }
    $icons = Get-ExeIconCount $exe
    $iconBytes = [IO.File]::ReadAllBytes((Join-Path $repo 'Sift\Resources\Sift.ico'))
    if (-not [BitConverter]::ToString([IO.File]::ReadAllBytes($dll)).Contains([BitConverter]::ToString($iconBytes))) {
        throw 'Embedded tray icon bytes missing from Sift.dll'
    }

    # No signing is performed by this script. Future signing must happen HERE, before
    # staging, file hashes, ZIP creation and ZIP checksum. Never sign an already-hashed ZIP payload.
    $signature = (Get-AuthenticodeSignature -LiteralPath $exe).Status.ToString()
    $stage = Join-Path $run "package\$packageName"
    [IO.Directory]::CreateDirectory($stage) | Out-Null
    $symbols = @()
    foreach ($file in Get-TreeFiles $published) {
        $name = Get-RelativeName $published $file.FullName
        if ($file.Extension -ieq '.pdb') { $symbols += $name; continue }
        Assert-PackageName $name
        $destination = Join-Path $stage $name.Replace('/','\')
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination)) | Out-Null
        [IO.File]::Copy($file.FullName, $destination, $false)
    }
    $note = @'
Sift for Windows x64

Extract the ENTIRE ZIP to a short path on a local fixed NTFS drive, then open Sift.exe.
No .NET SDK or Desktop Runtime installation is required. Do not run inside the ZIP.
Keep all files together. Do not copy just Sift.exe.

Settings, rules and history use %LocalAppData%\Sift. This package does not contain your data.
Auto Organize is OFF at each launch. Enable it only after reviewing the folder and rules.
For first tests use a separate Windows test account/VM and new harmless files only.
Do not run this release in your real profile merely to test it.

To update, select Exit Sift and wait for all operations to finish. Extract the new version
into a NEW directory. Keep AppData. If Sift moves, review and explicitly save its Windows
startup preference from the new path. No startup entry is created by extracting this ZIP.

This package may be unsigned. SmartScreen/antivirus approval is NOT guaranteed.
Do not disable protection or restore quarantined files to run it. Verify the ZIP checksum
against the separately supplied .sha256 file using Get-FileHash -Algorithm SHA256.

Moves/Undo require verified paths on the same local fixed NTFS volume. Network/removable
paths, reparse points and ambiguous paths are rejected. Original folders must exist for Undo.
Portable describes the application files; AppData is not carried between computers.
See the release documentation for supported Windows versions and remaining validation.
'@
    Write-NewText (Join-Path $stage 'README.txt') ($note + "`r`nVersion: $information`r`n")
    $inventory = @(foreach ($file in Get-TreeFiles $stage) {
        $name = Get-RelativeName $stage $file.FullName
        Assert-PackageName $name
        [pscustomobject]@{ Path = $name; Length = $file.Length; Sha256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash }
    })
    $expected = @{}
    foreach ($item in $inventory) { $expected["$packageName/$($item.Path)"] = $item }

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = Join-Path $run "$packageName.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [IO.Compression.CompressionLevel]::Optimal, $true)
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        $seen = @{}
        foreach ($entry in $archive.Entries) {
            $name = $entry.FullName.Replace('\','/')
            if ($name.EndsWith('/')) { continue }
            if (-not $expected.ContainsKey($name) -or $seen.ContainsKey($name)) { throw "Unexpected/duplicate ZIP entry: $name" }
            $seen[$name] = $true
            $stream = $entry.Open(); $sha = [Security.Cryptography.SHA256]::Create()
            try { $hash = [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-','') }
            finally { $sha.Dispose(); $stream.Dispose() }
            if ($hash -cne $expected[$name].Sha256 -or $entry.Length -ne $expected[$name].Length) { throw "ZIP payload mismatch: $name" }
        }
        if ($seen.Count -ne $expected.Count) { throw 'ZIP is missing files' }
    } finally { $archive.Dispose() }
    $zipHash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
    Write-NewText ($zip + '.sha256') ($zipHash + '  ' + [IO.Path]::GetFileName($zip) + "`r`n")
    if ((Get-Content -LiteralPath ($zip + '.sha256') -Raw).Split(' ')[0] -cne (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash) {
        throw 'ZIP checksum verification failed'
    }
    # Optional manual entry point: no automatic app launch and no writable host mapping.
    # Opening this file requires Windows Sandbox to already be available on the host.
    $sandboxInput = Join-Path $run 'sandbox-input'
    [IO.Directory]::CreateDirectory($sandboxInput) | Out-Null
    [IO.File]::Copy($zip, (Join-Path $sandboxInput ([IO.Path]::GetFileName($zip))), $false)
    [IO.File]::Copy(($zip + '.sha256'), (Join-Path $sandboxInput ([IO.Path]::GetFileName($zip) + '.sha256')), $false)
    if ((Get-FileHash -LiteralPath (Join-Path $sandboxInput ([IO.Path]::GetFileName($zip))) -Algorithm SHA256).Hash -cne $zipHash) {
        throw 'Sandbox ZIP copy verification failed'
    }
    $mapped = [Security.SecurityElement]::Escape($sandboxInput)
    $sandbox = @"
<?xml version="1.0" encoding="utf-8"?>
<Configuration>
  <Networking>Disable</Networking>
  <ClipboardRedirection>Disable</ClipboardRedirection>
  <MappedFolders>
    <MappedFolder>
      <HostFolder>$mapped</HostFolder>
      <SandboxFolder>C:\SiftRelease</SandboxFolder>
      <ReadOnly>true</ReadOnly>
    </MappedFolder>
  </MappedFolders>
</Configuration>
"@
    Write-NewText (Join-Path $run 'Sift-Release-Test.wsb') $sandbox
    $report = [ordered]@{
        Version = $version; InformationalVersion = $information; AssemblyVersion = $assemblyVersion; FileVersion = $metadata.FileVersion
        Sdk = $sdk; GitCommit = $commit; SourceDirty = $dirty; BundledFrameworks = $frameworks
        RuntimeIdentifier = 'win-x64'; SelfContained = $true; SingleFile = $false; Trimming = $false; Aot = $false; ReadyToRun = $false
        ApplicationIconImages = $icons; EmbeddedTrayIcon = $true; AuthenticodeStatus = $signature
        PublishDirectory = $published; Zip = $zip; ZipSha256 = $zipHash; ZipBytes = (Get-Item -LiteralPath $zip).Length
        PayloadBytes = ($inventory | Measure-Object Length -Sum).Sum; FileCount = $inventory.Count; ExcludedSymbols = $symbols
        PublishWarnings = 0; ZipEntriesVerified = $true; RuntimeExecution = 'UNVERIFIED - application not launched'
        Files = $inventory
    }
    Write-NewText (Join-Path $run 'release-report.json') ($report | ConvertTo-Json -Depth 8)
    Write-Host "PASS: package and every ZIP entry verified. Runtime execution remains UNVERIFIED."
    Write-Host "ZIP: $zip"
    Write-Host "SHA-256: $zipHash"
    Write-Host "Report: $(Join-Path $run 'release-report.json')"
} finally { Pop-Location }
