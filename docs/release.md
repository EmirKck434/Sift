# Windows portable release

## Platform and package

Sift's first release target is **Windows 11 x64**, on a Windows version supported
by .NET 10. This beta is not yet certified across Windows versions or DPI settings.
It is a self-contained, folder-based application: installing the .NET SDK or .NET
Desktop Runtime is not required. Windows and its operating-system prerequisites
are still required. ARM64 and 32-bit distributions are not provided in this package.

Extract the **entire ZIP**, then open `Sift.exe`. Do not run it from inside the ZIP
or copy only the EXE. Keep the runtime DLLs, deployment JSON files and application
files together. Use a short path on a **local fixed NTFS drive**. Running from USB,
network paths or unsupported file systems can cause safety checks to reject moves.
The application directory is protected from organization operations; keep test source
and destination folders outside it.

## Data, startup and updates

Application files are portable, but user data is stored per Windows user:

```text
%LocalAppData%\Sift\rules.json
%LocalAppData%\Sift\settings.json
%LocalAppData%\Sift\history.json
```

The EXE directory is not a new data store. These user files are never included in
the ZIP. The generated `Sift.deps.json` and `Sift.runtimeconfig.json` in the package
are runtime manifests, not personal data. Existing Turkish rule names and history
details remain user data and are not translated. JSON schema version fields are
unrelated to the application's release version.

Auto Organize is **off at every launch**, including Windows startup. Select a
folder and explicitly start/confirm a session. Existing files form the initial
inventory and are not automatically moved. Merely extracting the ZIP does not
register Sift with Windows startup.

Before updating, select **Exit Sift** from the tray or Settings and wait for ongoing
file operations and history writes to finish. Extract each new release into a new
directory. Preserve AppData; do not delete history to update. Keep a backup of your
data while Sift is fully closed. This beta does not provide an automatic updater.

Windows startup stores an explicitly approved, quoted absolute path to `Sift.exe`.
Moving or replacing that directory does not automatically repair the startup entry.
Open Sift from its new location and review/save the preference explicitly. Unrelated
startup entries must not be overwritten. Windows startup does not enable monitoring.

Debug and Release normally share the same AppData and same-user single-instance
lock. A second instance requests that the existing window open; it does not create
another watcher. Do not test a release in your everyday profile assuming it has
independent settings. Different versions opened sequentially also share those files.

## Checksums and trust

The ZIP is accompanied by a `.zip.sha256` file. In PowerShell, from the download
directory (adjust the file name if needed):

```powershell
$zip = '.\Sift-0.1.0-beta.1-win-x64.zip'
$expected = (Get-Content -LiteralPath ($zip + '.sha256') -Raw).Split(' ')[0]
$actual = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
if ($actual -ne $expected) { throw 'Checksum mismatch. Do not extract or run this package.' }
```

Compare against a checksum from the trusted release source. A checksum detects a
changed download; it does not prove publisher identity or that a program is harmless.

The initial local beta is **unsigned**. SmartScreen, Smart App Control or antivirus
may warn or block it; approval is not guaranteed. Do not disable security, add an
exception or restore quarantined files to run a test. Stop and investigate a detection.
The earlier Kaspersky test-assembly detection remains unexplained by packaging alone.
Future code signing must occur **before staging, ZIP creation and checksums**. A
signature identifies a publisher but does not guarantee SmartScreen reputation.

## Producing a local package (maintainers)

From the repository root, with a .NET 10 SDK available:

```powershell
& .\tools\Publish-Windows.ps1
```

If local scripts are blocked by your PowerShell policy, do not change the system
policy automatically. After reviewing the script, an explicitly approved process-only
invocation is `powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\tools\Publish-Windows.ps1`.
Organizational policy may still prevent it. This does not alter antivirus settings.

The script publishes only `Sift/Sift.csproj` as Release/win-x64/self-contained.
Single-file, trimming, AOT and ReadyToRun are explicitly disabled. Every invocation
uses a new `artifacts/windows/...` root, including isolated intermediate/build
outputs through `--artifacts-path`. It never deletes or reuses an existing output
root. A supplied `-BuildId` that already exists is rejected. On failure, partial
outputs are retained for diagnosis and must not be distributed.

No Sift.Tests project, test runner or application executable is run by the script.
Restore may download the official .NET runtime packs; no application NuGet dependency
is added. The bundled runtime versions are recorded separately from installed runtimes.
The process is repeatable for recorded SDK/source inputs, but byte-for-byte identical
ZIPs are not promised (timestamps and servicing versions can differ).

The report records the Git commit and whether the source tree was modified. A dirty
build has `.dirty` appended to its informational version; it is not an exact build of
the recorded commit. The commit is included only once. Publish warnings are treated
as failures. All published files except PDB symbols are preserved; PDBs remain in
the publish directory for diagnosis. Unexpected JSON, test artifacts or temporary
files cause packaging to fail rather than silently removing required runtime files.
ZIP entry names, lengths and SHA-256 hashes are verified against the staged payload.

Successful output includes the ZIP, checksum, `release-report.json`, build input/log
files, and an optional `Sift-Release-Test.wsb` **outside the distribution ZIP**.
Read the UTF-8 report with `Get-Content -Encoding UTF8 -Raw` in Windows PowerShell.
There is no automatic signing, tag, GitHub Release, commit or push.

## Isolated manual validation

**Do not run the release EXE in your real user profile merely to test it.**
Use a disposable Windows VM/test profile without real user data. Alternatively, if
Windows Sandbox is already available, open the generated `.wsb` file explicitly.
The script does not enable this Windows feature, request elevation or start it.
The configuration maps only copies of this build's ZIP/checksum **read-only**, disables
network and clipboard sharing, and does not launch Sift automatically. Host AppData
and user documents are not mapped. Windows Sandbox/VM availability is unverified.

Inside the disposable guest only, use PowerShell to extract the mapped package to a
fresh TEMP folder (replace the package name for later releases):

```powershell
$testRoot = Join-Path $env:TEMP ('Sift6A-' + [Guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $testRoot) { throw 'Existing test root refused.' }
New-Item -ItemType Directory -Path $testRoot | Out-Null
$zip = 'C:\SiftRelease\Sift-0.1.0-beta.1-win-x64.zip'
$expected = (Get-Content -LiteralPath ($zip + '.sha256') -Raw).Split(' ')[0]
if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne $expected) { throw 'Checksum mismatch.' }
Expand-Archive -LiteralPath $zip -DestinationPath (Join-Path $testRoot 'App')
New-Item -ItemType Directory -Path (Join-Path $testRoot 'Source'), (Join-Path $testRoot 'Target') | Out-Null
& (Join-Path $testRoot 'App\Sift-0.1.0-beta.1-win-x64\Sift.exe')
```

Guest AppData is separate from host AppData. Repeat extraction to another new guest
TEMP folder for relocation testing. Never map host source/target/user data folders.

Check these in order with newly created harmless files:

1. About Sift shows the correct beta, Windows x64 and source revision. Icons, English
   text, Dark Espresso and DPI layouts remain readable. Auto Organize starts off.
2. Create a PDF rule targeting the test Target folder. Generate a preview, reject
   it with No/Esc/X, then confirm a move. Compare SHA-256 before/after and Undo.
3. Exit and reopen; the guest's rules, settings and history persist; monitoring is off.
4. Start monitoring an empty Source, hide to tray, then create a harmless PDF there.
   Verify the destination bytes/history, tray Open, Pause/Resume and safe Exit.
5. Open a second copy: one existing window is activated and no second watcher starts.
   Debug/Release cross-version activation requires a separately prepared isolated
   environment; do not use your host Debug instance for this check.
6. Test startup ownership/path changes with a fake registration store first. This
   stage does not authorize changing real host Windows startup registrations.

Actual runtime-free Windows execution, Explorer behavior, logoff/shutdown, DPI,
download-origin SmartScreen and antivirus results remain **UNVERIFIED** until tested
in the appropriate environment. Offline Sandbox cannot establish online reputation.

## Safety limits

Safe moves retain the existing same-volume, local fixed NTFS, identity/SHA-256,
no-overwrite and reparse-point checks. Undo requires verified history, unchanged file
contents and an available original parent folder. Moving the app/data between PCs
does not rewrite absolute paths in existing rules/history. No packaging choice removes
file-system race limits or guarantees recovery after forced termination.

Self-contained runtime security fixes require publishing and distributing a new
package. Never mix new application files with an arbitrary older bundled runtime.
