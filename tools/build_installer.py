#!/usr/bin/env python3
"""
build_installer.py - Build a standalone Windows Setup EXE installer for PowerSimBuilder.

Uses Windows built-in `iexpress.exe` wrapping the verified release ZIP archive
(`dist/PowerSimBuilder_v<version>_win-x64.zip`) and a WinForms PowerShell setup wizard
(`install_gui.ps1`, also supporting `-Silent` / `Setup.exe /Q`).

Usage:
    python tools/build_installer.py                         # build Setup EXE from existing release ZIP
    python tools/build_installer.py --build-zip             # run package_release.py first, then build Setup EXE
    python tools/build_installer.py --version 1.16.0        # explicit version override

Output:
    dist/PowerSimBuilder_v<version>_Setup_win-x64.exe (+ .sha256)
"""
from __future__ import annotations

import argparse
import hashlib
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent


INSTALL_GUI_PS1 = r"""param(
    [switch]$Silent,
    [string]$InstallDir = "",
    [switch]$SkipPythonSetup,
    [switch]$SkipShortcuts,
    [switch]$SkipRegistry,
    [switch]$SkipLaunch
)

$ErrorActionPreference = "Stop"
$AppName = "PowerSimBuilder"
$AppVersion = "__VERSION__"
$Publisher = "akashi-hideki"
$PayloadZip = Join-Path $PSScriptRoot "payload.zip"

if (-not (Test-Path $PayloadZip)) {
    throw "Installer payload not found: $PayloadZip"
}

if ([string]::IsNullOrWhiteSpace($InstallDir)) {
    $InstallDir = Join-Path $env:LOCALAPPDATA "Programs\PowerSimBuilder"
}

function Install-PowerSimBuilderCore {
    param(
        [string]$TargetDir,
        [bool]$CreateShortcuts,
        [bool]$RegisterApp,
        [bool]$RunPythonSetup,
        [bool]$LaunchApp,
        [scriptblock]$StatusCallback = $null
    )

    function Report($pct, $msg) {
        if ($StatusCallback) { & $StatusCallback $pct $msg }
    }

    Report 10 "Extracting files..."
    $stageExtract = Join-Path ([System.IO.Path]::GetTempPath()) ("psb_extract_" + [System.Guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory -Path $stageExtract -Force | Out-Null
    try {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        [System.IO.Compression.ZipFile]::ExtractToDirectory($PayloadZip, $stageExtract)

        $innerDir = Get-ChildItem -Path $stageExtract -Directory | Select-Object -First 1
        $sourceRoot = $stageExtract
        if ($innerDir -and (Test-Path (Join-Path $innerDir.FullName "PowerSimBuilder.exe"))) {
            $sourceRoot = $innerDir.FullName
        }

        Report 45 "Copying application to $TargetDir..."
        New-Item -ItemType Directory -Path $TargetDir -Force | Out-Null
        Copy-Item -Path (Join-Path $sourceRoot "*") -Destination $TargetDir -Recurse -Force

        # Write uninstaller script
        $uninstallScript = Join-Path $TargetDir "uninstall.ps1"
        $uninstallBody = @"
param([switch]`$Silent)
`$ErrorActionPreference = "Continue"
`$logPath = Join-Path `$env:TEMP "PowerSimBuilder_uninstall.log"
function Write-UninstLog([string]`$msg) {
    `$line = "[`$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss.fff')] `$msg"
    Add-Content -Path `$logPath -Value `$line -Encoding UTF8 -ErrorAction SilentlyContinue
}
Write-UninstLog "=== Uninstall started (Silent=`$Silent) ==="
Get-Process PowerSimBuilder -ErrorAction SilentlyContinue | ForEach-Object {
    Write-UninstLog "Stopping PowerSimBuilder PID=`$(`$_.Id)"
    Stop-Process -Id `$_.Id -Force -ErrorAction SilentlyContinue
}
Start-Sleep -Milliseconds 300
`$desktopLnk = Join-Path ([Environment]::GetFolderPath("Desktop")) "$AppName.lnk"
if (Test-Path `$desktopLnk) { Remove-Item `$desktopLnk -Force -ErrorAction SilentlyContinue; Write-UninstLog "Removed desktop shortcut: `$desktopLnk" }
`$startMenuDir = Join-Path ([Environment]::GetFolderPath("Programs")) "$AppName"
if (Test-Path `$startMenuDir) { Remove-Item `$startMenuDir -Recurse -Force -ErrorAction SilentlyContinue; Write-UninstLog "Removed start menu dir: `$startMenuDir" }
`$regKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$AppName"
if (Test-Path `$regKey) { Remove-Item -Path `$regKey -Force -ErrorAction SilentlyContinue; Write-UninstLog "Removed registry key: `$regKey" }
if (-not `$Silent) {
    Add-Type -AssemblyName System.Windows.Forms
    [System.Windows.Forms.MessageBox]::Show("$AppName has been uninstalled.`nLog: `$logPath", "$AppName Uninstall", "OK", "Information") | Out-Null
}
`$selfDir = Split-Path -Parent `$MyInvocation.MyCommand.Path
Write-UninstLog "Scheduling self-directory removal: `$selfDir"
`$cmdArgs = '/c ping 127.0.0.1 -n 4 >nul & rmdir /s /q "' + `$selfDir + '" >> "' + `$logPath + '" 2>&1'
Start-Process -FilePath "cmd.exe" -ArgumentList `$cmdArgs -WindowStyle Hidden
"@
        Set-Content -Path $uninstallScript -Value $uninstallBody -Encoding UTF8

        $exePath = Join-Path $TargetDir "PowerSimBuilder.exe"
        if ($CreateShortcuts) {
            Report 70 "Creating Desktop and Start Menu shortcuts..."
            $wsh = New-Object -ComObject WScript.Shell
            $desktop = [Environment]::GetFolderPath("Desktop")
            if ($desktop -and (Test-Path $desktop)) {
                $lnk = $wsh.CreateShortcut((Join-Path $desktop "$AppName.lnk"))
                $lnk.TargetPath = $exePath
                $lnk.WorkingDirectory = $TargetDir
                $lnk.Description = "$AppName v$AppVersion"
                $lnk.Save()
            }
            $programs = [Environment]::GetFolderPath("Programs")
            if ($programs) {
                $menuDir = Join-Path $programs $AppName
                New-Item -ItemType Directory -Path $menuDir -Force | Out-Null
                $lnkStart = $wsh.CreateShortcut((Join-Path $menuDir "$AppName.lnk"))
                $lnkStart.TargetPath = $exePath
                $lnkStart.WorkingDirectory = $TargetDir
                $lnkStart.Description = "$AppName v$AppVersion"
                $lnkStart.Save()

                $lnkUn = $wsh.CreateShortcut((Join-Path $menuDir "Uninstall $AppName.lnk"))
                $lnkUn.TargetPath = "powershell.exe"
                $lnkUn.Arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$uninstallScript`""
                $lnkUn.WorkingDirectory = $TargetDir
                $lnkUn.Save()
            }
        }

        if ($RegisterApp) {
            Report 82 "Registering in Windows Installed Apps..."
            $regPath = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\$AppName"
            New-Item -Path $regPath -Force | Out-Null
            $sizeKb = [int](((Get-ChildItem -Path $TargetDir -Recurse -File | Measure-Object -Property Length -Sum).Sum) / 1024)
            Set-ItemProperty -Path $regPath -Name "DisplayName" -Value "$AppName"
            Set-ItemProperty -Path $regPath -Name "DisplayVersion" -Value "$AppVersion"
            Set-ItemProperty -Path $regPath -Name "Publisher" -Value "$Publisher"
            Set-ItemProperty -Path $regPath -Name "InstallLocation" -Value $TargetDir
            Set-ItemProperty -Path $regPath -Name "DisplayIcon" -Value $exePath
            Set-ItemProperty -Path $regPath -Name "UninstallString" -Value "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$uninstallScript`""
            Set-ItemProperty -Path $regPath -Name "EstimatedSize" -Value $sizeKb -Type DWord
            Set-ItemProperty -Path $regPath -Name "NoModify" -Value 1 -Type DWord
            Set-ItemProperty -Path $regPath -Name "NoRepair" -Value 1 -Type DWord
        }

        $pySetup = Join-Path $TargetDir "setup_python.ps1"
        if ($RunPythonSetup -and (Test-Path $pySetup) -and (Get-Command python -ErrorAction SilentlyContinue)) {
            Report 90 "Installing Python runtime packages (setup_python.ps1)..."
            Start-Process -FilePath "powershell.exe" -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$pySetup`"" -WorkingDirectory $TargetDir -Wait
        }

        Report 100 "Installation completed!"
        if ($LaunchApp -and (Test-Path $exePath)) {
            Start-Process -FilePath $exePath -WorkingDirectory $TargetDir
        }
    }
    finally {
        if (Test-Path $stageExtract) {
            Remove-Item -Path $stageExtract -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}

if ($Silent) {
    Install-PowerSimBuilderCore `
        -TargetDir $InstallDir `
        -CreateShortcuts (-not $SkipShortcuts) `
        -RegisterApp (-not $SkipRegistry) `
        -RunPythonSetup (-not $SkipPythonSetup) `
        -LaunchApp (-not $SkipLaunch)
    exit 0
}

Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
[System.Windows.Forms.Application]::EnableVisualStyles()

$form = New-Object System.Windows.Forms.Form
$form.Text = "$AppName v$AppVersion Setup"
$form.Size = New-Object System.Drawing.Size(560, 420)
$form.StartPosition = "CenterScreen"
$form.FormBorderStyle = "FixedDialog"
$form.MaximizeBox = $false
$form.Font = New-Object System.Drawing.Font("Yu Gothic UI", 9.5)

$banner = New-Object System.Windows.Forms.Panel
$banner.Dock = "Top"
$banner.Height = 64
$banner.BackColor = [System.Drawing.Color]::FromArgb(24, 52, 94)

$lblTitle = New-Object System.Windows.Forms.Label
$lblTitle.Text = "$AppName v$AppVersion Installer (Windows x64)"
$lblTitle.ForeColor = [System.Drawing.Color]::White
$lblTitle.Font = New-Object System.Drawing.Font("Yu Gothic UI", 13, [System.Drawing.FontStyle]::Bold)
$lblTitle.Location = New-Object System.Drawing.Point(16, 12)
$lblTitle.AutoSize = $true

$lblSub = New-Object System.Windows.Forms.Label
$lblSub.Text = "StaTable Co-Simulation Builder, Hierarchical Subsystems & AI Prompt Assistant"
$lblSub.ForeColor = [System.Drawing.Color]::FromArgb(210, 224, 245)
$lblSub.Location = New-Object System.Drawing.Point(18, 40)
$lblSub.AutoSize = $true

$banner.Controls.Add($lblTitle)
$banner.Controls.Add($lblSub)

$lblDest = New-Object System.Windows.Forms.Label
$lblDest.Text = "Install Location:"
$lblDest.Location = New-Object System.Drawing.Point(20, 82)
$lblDest.AutoSize = $true

$txtDest = New-Object System.Windows.Forms.TextBox
$txtDest.Location = New-Object System.Drawing.Point(20, 106)
$txtDest.Size = New-Object System.Drawing.Size(420, 25)
$txtDest.Text = $InstallDir

$btnBrowse = New-Object System.Windows.Forms.Button
$btnBrowse.Text = "Browse..."
$btnBrowse.Location = New-Object System.Drawing.Point(448, 105)
$btnBrowse.Size = New-Object System.Drawing.Size(84, 27)
$btnBrowse.Add_Click({
    $fbd = New-Object System.Windows.Forms.FolderBrowserDialog
    $fbd.SelectedPath = $txtDest.Text
    if ($fbd.ShowDialog($form) -eq [System.Windows.Forms.DialogResult]::OK) {
        $txtDest.Text = $fbd.SelectedPath
    }
})

$chkDesktop = New-Object System.Windows.Forms.CheckBox
$chkDesktop.Text = "Create Desktop & Start Menu shortcuts (recommended)"
$chkDesktop.Location = New-Object System.Drawing.Point(22, 148)
$chkDesktop.AutoSize = $true
$chkDesktop.Checked = $true

$chkRegistry = New-Object System.Windows.Forms.CheckBox
$chkRegistry.Text = "Register in Windows Installed Apps (per-user uninstall entry)"
$chkRegistry.Location = New-Object System.Drawing.Point(22, 176)
$chkRegistry.AutoSize = $true
$chkRegistry.Checked = $true

$hasPython = [bool](Get-Command python -ErrorAction SilentlyContinue)
$chkPySetup = New-Object System.Windows.Forms.CheckBox
$chkPySetup.Text = if ($hasPython) {
    "Run setup_python.ps1 to install python_runtime packages"
} else {
    "Run setup_python.ps1 (python not detected on PATH - install Python 3.10+ later)"
}
$chkPySetup.Location = New-Object System.Drawing.Point(22, 204)
$chkPySetup.AutoSize = $true
$chkPySetup.Checked = $hasPython
$chkPySetup.Enabled = $hasPython

$chkLaunch = New-Object System.Windows.Forms.CheckBox
$chkLaunch.Text = "Launch PowerSimBuilder after installation"
$chkLaunch.Location = New-Object System.Drawing.Point(22, 232)
$chkLaunch.AutoSize = $true
$chkLaunch.Checked = $true

$progress = New-Object System.Windows.Forms.ProgressBar
$progress.Location = New-Object System.Drawing.Point(20, 272)
$progress.Size = New-Object System.Drawing.Size(512, 20)
$progress.Minimum = 0
$progress.Maximum = 100

$lblStatus = New-Object System.Windows.Forms.Label
$lblStatus.Text = "Ready to install PowerSimBuilder v$AppVersion."
$lblStatus.Location = New-Object System.Drawing.Point(20, 298)
$lblStatus.Size = New-Object System.Drawing.Size(512, 22)

$btnInstall = New-Object System.Windows.Forms.Button
$btnInstall.Text = "Install"
$btnInstall.Location = New-Object System.Drawing.Point(344, 336)
$btnInstall.Size = New-Object System.Drawing.Size(92, 30)

$btnCancel = New-Object System.Windows.Forms.Button
$btnCancel.Text = "Cancel"
$btnCancel.Location = New-Object System.Drawing.Point(442, 336)
$btnCancel.Size = New-Object System.Drawing.Size(90, 30)
$btnCancel.Add_Click({ $form.Close() })

$btnInstall.Add_Click({
    $btnInstall.Enabled = $false
    $btnBrowse.Enabled = $false
    $txtDest.Enabled = $false
    try {
        Install-PowerSimBuilderCore `
            -TargetDir $txtDest.Text `
            -CreateShortcuts $chkDesktop.Checked `
            -RegisterApp $chkRegistry.Checked `
            -RunPythonSetup $chkPySetup.Checked `
            -LaunchApp $chkLaunch.Checked `
            -StatusCallback {
                param($pct, $msg)
                $progress.Value = [Math]::Min(100, [Math]::Max(0, [int]$pct))
                $lblStatus.Text = $msg
                [System.Windows.Forms.Application]::DoEvents()
            }
        [System.Windows.Forms.MessageBox]::Show($form, "PowerSimBuilder v$AppVersion installed successfully to:`n$($txtDest.Text)", "$AppName Setup", "OK", "Information") | Out-Null
        $form.Close()
    }
    catch {
        [System.Windows.Forms.MessageBox]::Show($form, "Installation failed:`n$($_.Exception.Message)", "$AppName Setup", "OK", "Error") | Out-Null
        $btnInstall.Enabled = $true
        $btnBrowse.Enabled = $true
        $txtDest.Enabled = $true
    }
})

$form.Controls.AddRange(@($banner, $lblDest, $txtDest, $btnBrowse, $chkDesktop, $chkRegistry, $chkPySetup, $chkLaunch, $progress, $lblStatus, $btnInstall, $btnCancel))
[System.Windows.Forms.Application]::Run($form)
"""


def read_version(repo: Path) -> str:
    vf = repo / "VERSION"
    if vf.is_file():
        return vf.read_text(encoding="utf-8-sig").strip()
    return "0.0.0"


def render_sed(source_dir: Path, target_exe: Path, friendly_name: str, files: list[str]) -> str:
    """Build an ANSI/CRLF Windows IExpress SED directive file."""
    strings_lines = "\r\n".join(f'FILE{i}="{name}"' for i, name in enumerate(files))
    refs_lines = "\r\n".join(f"%FILE{i}%=" for i in range(len(files)))
    src_folder = str(source_dir).rstrip("\\") + "\\"
    return (
        "[Version]\r\n"
        "Class=IEXPRESS\r\n"
        "SEDVersion=3\r\n"
        "[Options]\r\n"
        "PackagePurpose=InstallApp\r\n"
        "ShowInstallProgramWindow=0\r\n"
        "HideExtractAnimation=0\r\n"
        "UseLongFileName=1\r\n"
        "InsideCompressed=0\r\n"
        "CAB_FixedSize=0\r\n"
        "CAB_ResvCodeSigning=0\r\n"
        "RebootMode=N\r\n"
        "InstallPrompt=\r\n"
        "DisplayLicense=\r\n"
        "FinishMessage=\r\n"
        f"TargetName={target_exe}\r\n"
        f"FriendlyName={friendly_name}\r\n"
        "AppLaunched=powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File install_gui.ps1\r\n"
        "PostInstallCmd=<None>\r\n"
        "AdminQuietInstCmd=powershell.exe -NoProfile -ExecutionPolicy Bypass -File install_gui.ps1 -Silent\r\n"
        "UserQuietInstCmd=powershell.exe -NoProfile -ExecutionPolicy Bypass -File install_gui.ps1 -Silent\r\n"
        "SourceFiles=SourceFiles\r\n"
        "[Strings]\r\n"
        f"{strings_lines}\r\n"
        "[SourceFiles]\r\n"
        f"SourceFiles0={src_folder}\r\n"
        "[SourceFiles0]\r\n"
        f"{refs_lines}\r\n"
    )


def create_setup_exe(zip_path: Path, out_exe: Path, version: str) -> Path:
    """Bundle `zip_path` + `install_gui.ps1` into a standalone Windows SFX Setup EXE via iexpress."""
    if not zip_path.is_file():
        raise FileNotFoundError(f"Release ZIP not found: {zip_path}")
    iexpress = shutil.which("iexpress") or shutil.which("iexpress.exe")
    if not iexpress:
        raise RuntimeError("iexpress.exe was not found on this system.")

    out_exe = out_exe.resolve()
    out_exe.parent.mkdir(parents=True, exist_ok=True)
    out_exe.unlink(missing_ok=True)

    with tempfile.TemporaryDirectory(prefix="psb_inst_") as tmp:
        td = Path(tmp)
        shutil.copy2(zip_path, td / "payload.zip")
        ps1_text = INSTALL_GUI_PS1.replace("__VERSION__", version)
        # UTF-8 with BOM ensures Windows PowerShell 5.1 parses cleanly regardless of locale
        (td / "install_gui.ps1").write_text(ps1_text, encoding="utf-8-sig")

        sed_path = td / "installer.sed"
        sed_text = render_sed(
            source_dir=td,
            target_exe=out_exe,
            friendly_name=f"PowerSimBuilder v{version} Setup",
            files=["install_gui.ps1", "payload.zip"],
        )
        sed_path.write_text(sed_text, encoding="ascii")

        proc = subprocess.run([iexpress, "/N", str(sed_path)], capture_output=True, text=True)
        if proc.returncode != 0 or not out_exe.is_file():
            raise RuntimeError(f"iexpress failed (rc={proc.returncode}): {proc.stdout} {proc.stderr}")

    sha = hashlib.sha256(out_exe.read_bytes()).hexdigest()
    (out_exe.parent / f"{out_exe.name}.sha256").write_text(f"{sha}  {out_exe.name}\n", encoding="utf-8")
    return out_exe


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__)
    ap.add_argument("--repo", default=str(ROOT))
    ap.add_argument("--version", default="")
    ap.add_argument("--zip", default="")
    ap.add_argument("--out", default="")
    ap.add_argument("--build-zip", action="store_true", help="Run tools/package_release.py before creating Setup EXE")
    args = ap.parse_args()

    repo = Path(args.repo).resolve()
    version = args.version.strip() or read_version(repo)

    if args.build_zip:
        subprocess.run([sys.executable, str(repo / "tools" / "package_release.py")], cwd=repo, check=True)

    zip_path = Path(args.zip).resolve() if args.zip else (repo / "dist" / f"PowerSimBuilder_v{version}_win-x64.zip")
    out_exe = Path(args.out).resolve() if args.out else (repo / "dist" / f"PowerSimBuilder_v{version}_Setup_win-x64.exe")

    result = create_setup_exe(zip_path, out_exe, version)
    sha = hashlib.sha256(result.read_bytes()).hexdigest()
    print(f"[OK] {result}  ({result.stat().st_size / 1048576:.1f} MB)")
    print(f"     sha256 {sha}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
