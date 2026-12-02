[CmdletBinding()]
param(
    [switch]$LoadOnly
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

# 1. Environment & Security Policy Guard (Never bypass or alter system settings)
if ($PSVersionTable.PSVersion.Major -lt 5) {
    throw "Windows PowerShell 5.1 以降が必要です (現在: $($PSVersionTable.PSVersion))。"
}

$langMode = [string]$ExecutionContext.SessionState.LanguageMode
if ($langMode -ne "FullLanguage") {
    $msg = "現在のPowerShell環境は制限付き言語モード ($langMode) のため、Add-Type による起動時コンパイルを実行できません。組織の管理者ポリシーをご確認ください。"
    Write-Error $msg
    exit 2
}

if (-not $LoadOnly) {
    $apt = [System.Threading.Thread]::CurrentThread.GetApartmentState()
    if ($apt -ne [System.Threading.ApartmentState]::STA) {
        $msg = "GUIの実行には STA モードが必要です。powershell.exe -NoProfile -STA -File Main.ps1 (または Start.cmd) から起動してください。"
        Write-Error $msg
        exit 3
    }
}

$AppRoot = $PSScriptRoot
if ([string]::IsNullOrEmpty($AppRoot)) {
    $AppRoot = (Get-Location).Path
}

# 2. Compile C# modules in-memory via standard .NET Framework Add-Type (No EXE/DLL left in repo)
if (-not ("TTRec.AppBootstrap" -as [type])) {
    $srcDir = Join-Path $AppRoot "src"
    if (-not (Test-Path -LiteralPath $srcDir)) {
        throw "ソースフォルダーが見つかりません: $srcDir"
    }

    $csFiles = @(Get-ChildItem -LiteralPath $srcDir -Filter "*.cs" -File | Sort-Object Name)
    if ($csFiles.Count -eq 0) {
        throw "src フォルダー内に C# ソースファイルが見つかりません。"
    }

    $pluginDir = Join-Path $AppRoot "plugins"
    if (Test-Path -LiteralPath $pluginDir) {
        $pluginCs = @(Get-ChildItem -LiteralPath $pluginDir -Filter "*.cs" -File -Recurse | Sort-Object FullName)
        if ($pluginCs.Count -gt 0) {
            $csFiles += $pluginCs
        }
    }

    Add-Type -AssemblyName System.Speech -ErrorAction Stop
    $speechAssemblyPath = [System.Speech.Recognition.SpeechRecognitionEngine].Assembly.Location

    $sourcePaths = [string[]]($csFiles | ForEach-Object { $_.FullName })
    $referencedAssemblies = @(
        "System.dll",
        "System.Core.dll",
        "System.Drawing.dll",
        "System.Windows.Forms.dll",
        $speechAssemblyPath
    )

    try {
        Add-Type -Path $sourcePaths -ReferencedAssemblies $referencedAssemblies -ErrorAction Stop
    }
    catch {
        Write-Host "=== C# 起動時コンパイルエラー ===" -ForegroundColor Red
        Write-Host $_.Exception.Message -ForegroundColor Red
        if ($_.Exception.LoaderExceptions) {
            foreach ($le in $_.Exception.LoaderExceptions) {
                Write-Host $le.Message -ForegroundColor Yellow
            }
        }
        throw
    }
}

if ($LoadOnly) {
    return
}

# 3. Run Windows Forms GUI
try {
    [TTRec.AppBootstrap]::Run($AppRoot)
}
catch {
    $errText = $_.Exception.ToString()
    Write-Host "=== 実行時エラー ===" -ForegroundColor Red
    Write-Host $errText -ForegroundColor Red
    try {
        Add-Type -AssemblyName System.Windows.Forms
        [System.Windows.Forms.MessageBox]::Show(
            "アプリの起動または実行中にエラーが発生しました。`r`n`r`n" + $_.Exception.Message,
            "TTRec 起動エラー",
            [System.Windows.Forms.MessageBoxButtons]::OK,
            [System.Windows.Forms.MessageBoxIcon]::Error) | Out-Null
    }
    catch {
    }
    exit 1
}
