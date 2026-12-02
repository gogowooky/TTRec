# Phase 1 Automated Acceptance & Integration Tests
# Run with: "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -STA -File ".\tests\Test-Phase1.ps1"

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$RepoRoot = Split-Path -Parent $PSScriptRoot
$MainPs1 = Join-Path $RepoRoot "Main.ps1"

$passCount = 0
$failCount = 0

function Assert-True {
    param(
        [bool]$Condition,
        [string]$TestName,
        [string]$Detail = ""
    )
    if ($Condition) {
        $script:passCount++
        Write-Host ("[PASS] " + $TestName + ($(if ($Detail) { " - " + $Detail } else { "" }))) -ForegroundColor Green
    }
    else {
        $script:failCount++
        Write-Host ("[FAIL] " + $TestName + ($(if ($Detail) { " - " + $Detail } else { "" }))) -ForegroundColor Red
    }
}

function New-GentleSineWavStream {
    param(
        [int]$SampleRate = 48000,
        [int]$DurationMs = 250,
        [double]$FrequencyHz = 440.0,
        [double]$Amplitude = 0.025
    )
    $numSamples = [int](($SampleRate * $DurationMs) / 1000)
    $dataBytes = $numSamples * 2
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter($ms)

    # RIFF header (Mono 16-bit PCM)
    $bw.Write([System.Text.Encoding]::ASCII.GetBytes("RIFF"))
    $bw.Write([uint32](36 + $dataBytes))
    $bw.Write([System.Text.Encoding]::ASCII.GetBytes("WAVE"))
    $bw.Write([System.Text.Encoding]::ASCII.GetBytes("fmt "))
    $bw.Write([uint32]16)
    $bw.Write([uint16]1)
    $bw.Write([uint16]1)
    $bw.Write([uint32]$SampleRate)
    $bw.Write([uint32]($SampleRate * 2))
    $bw.Write([uint16]2)
    $bw.Write([uint16]16)
    $bw.Write([System.Text.Encoding]::ASCII.GetBytes("data"))
    $bw.Write([uint32]$dataBytes)

    $fadeSamples = [Math]::Max(1, [int]($numSamples * 0.15))
    for ($i = 0; $i -lt $numSamples; $i++) {
        $env = 1.0
        if ($i -lt $fadeSamples) {
            $env = [double]$i / [double]$fadeSamples
        }
        elseif ($i -gt ($numSamples - $fadeSamples)) {
            $env = [double]($numSamples - $i) / [double]$fadeSamples
        }
        $angle = 2.0 * [Math]::PI * $FrequencyHz * ([double]$i / [double]$SampleRate)
        $val = [int][Math]::Round([Math]::Sin($angle) * $Amplitude * $env * 32767.0)
        $bw.Write([int16]$val)
    }
    $bw.Flush()
    $ms.Position = 0
    return $ms
}

function Read-WavMetadata {
    param([string]$Path)
    $fs = [System.IO.File]::OpenRead($Path)
    $br = New-Object System.IO.BinaryReader($fs)
    try {
        $riff = [System.Text.Encoding]::ASCII.GetString($br.ReadBytes(4))
        $riffSize = $br.ReadUInt32()
        $wave = [System.Text.Encoding]::ASCII.GetString($br.ReadBytes(4))
        $fmt = [System.Text.Encoding]::ASCII.GetString($br.ReadBytes(4))
        $fmtSize = $br.ReadUInt32()
        $formatTag = $br.ReadUInt16()
        $channels = $br.ReadUInt16()
        $sampleRate = $br.ReadUInt32()
        $avgBytes = $br.ReadUInt32()
        $blockAlign = $br.ReadUInt16()
        $bits = $br.ReadUInt16()
        $dataId = [System.Text.Encoding]::ASCII.GetString($br.ReadBytes(4))
        $dataSize = $br.ReadUInt32()

        # Measure max sample amplitude in data
        $maxAbsSample = 0
        $samplesToScan = [int]([Math]::Min([long]($dataSize / 2), 480000L))
        for ($i = 0; $i -lt $samplesToScan; $i++) {
            if ($fs.Position + 2 -gt $fs.Length) { break }
            $s = [int]$br.ReadInt16()
            $abs = [Math]::Abs($s)
            if ($abs -gt $maxAbsSample) { $maxAbsSample = $abs }
        }

        $durationSec = if ($avgBytes -gt 0) { [double]$dataSize / [double]$avgBytes } else { 0.0 }
        return [PSCustomObject]@{
            FileLength   = $fs.Length
            Riff         = $riff
            RiffSize     = $riffSize
            Wave         = $wave
            Fmt          = $fmt
            FmtSize      = $fmtSize
            FormatTag    = $formatTag
            Channels     = $channels
            SampleRate   = $sampleRate
            AvgBytes     = $avgBytes
            BlockAlign   = $blockAlign
            Bits         = $bits
            DataId       = $dataId
            DataSize     = $dataSize
            DurationSec  = $durationSec
            MaxAbsSample = $maxAbsSample
        }
    }
    finally {
        $br.Close()
        $fs.Dispose()
    }
}

Write-Host "=== Phase 1 Acceptance Test Suite ===" -ForegroundColor Cyan

# ---------------------------------------------------------
# T01 & T12: Standard PS 5.1 Load, Start.cmd (cmd.exe), BOM & No Shipped Binaries
# ---------------------------------------------------------
$startCmdPath = Join-Path $RepoRoot "Start.cmd"
$startCmdBytes = [System.IO.File]::ReadAllBytes($startCmdPath)
$hasNonAscii = ($startCmdBytes | Where-Object { $_ -gt 0x7F } | Measure-Object).Count -gt 0
$startCmdText = [System.Text.Encoding]::ASCII.GetString($startCmdBytes)
$hasBareLf = ($startCmdText -replace "`r`n", "").Contains("`n")
Assert-True ((-not $hasNonAscii) -and (-not $hasBareLf)) "T01a: Start.cmd is pure ASCII with strict CRLF line endings"

cmd.exe /c "`"$startCmdPath`" -LoadOnly"
Assert-True ($LASTEXITCODE -eq 0) "T01b: Start.cmd launches cleanly via cmd.exe" ("ExitCode=" + $LASTEXITCODE)

$csMissingBom = @(Get-ChildItem -LiteralPath (Join-Path $RepoRoot "src") -Filter "*.cs" -File | Where-Object {
    $b = [System.IO.File]::ReadAllBytes($_.FullName)
    -not ($b.Length -ge 3 -and $b[0] -eq 0xEF -and $b[1] -eq 0xBB -and $b[2] -eq 0xBF)
})
Assert-True ($csMissingBom.Count -eq 0) "T01c: All C# source files have UTF-8 BOM for PS 5.1 Add-Type"

& $MainPs1 -LoadOnly
Assert-True ($null -ne ("TTRec.SessionController" -as [type])) "T01d: Compile & load via Add-Type on PS 5.1"

$binaries = @(Get-ChildItem -LiteralPath $RepoRoot -Recurse -File | Where-Object {
    $_.FullName -notlike "*\.git\*" -and ($_.Extension -eq ".exe" -or $_.Extension -eq ".dll")
})
Assert-True ($binaries.Count -eq 0) "T12: Zero .exe/.dll binaries in repository" ("Found=" + $binaries.Count)

# ---------------------------------------------------------
# Unit Tests: AudioConverter & Settings
# ---------------------------------------------------------
$fmtFloat = New-Object TTRec.AudioFormatInfo(48000, 2, 32, 32, 8, 384000, [TTRec.SampleEncoding]::IeeeFloat)
$frames = 4800 # 100 ms
$rawFloat = New-Object byte[]($frames * 8)
for ($f = 0; $f -lt $frames; $f++) {
    $s = [single](0.5 * [Math]::Sin(2.0 * [Math]::PI * 440.0 * $f / 48000.0))
    $b = [BitConverter]::GetBytes($s)
    [Array]::Copy($b, 0, $rawFloat, $f * 8, 4)
    [Array]::Copy($b, 0, $rawFloat, $f * 8 + 4, 4)
}

[single]$peak = 0.0
[single]$rms = 0.0
[TTRec.AudioConverter]::CalculateLevel($rawFloat, $rawFloat.Length, $fmtFloat, $false, [ref]$peak, [ref]$rms)
Assert-True (($peak -gt 0.49) -and ($peak -lt 0.51)) "Unit: AudioConverter Peak level accuracy" ("Peak=" + $peak.ToString("F3"))

$pcm16Stereo = [TTRec.AudioConverter]::ConvertToPcm16PreservingRateAndChannels($rawFloat, $rawFloat.Length, $fmtFloat)
Assert-True ($pcm16Stereo.Length -eq ($frames * 4)) "Unit: Float32 stereo -> PCM16 stereo byte length"

$pcm16Mono16k = [TTRec.AudioConverter]::ConvertToMono16kPcm16($rawFloat, $rawFloat.Length, $fmtFloat)
Assert-True ($pcm16Mono16k.Length -eq (1600 * 2)) "Unit: 48kHz stereo -> 16kHz mono PCM16 resample length" ("Bytes=" + $pcm16Mono16k.Length)

# ---------------------------------------------------------
# Prepare Temporary Output Directory
# ---------------------------------------------------------
$tempTestDir = Join-Path ([System.IO.Path]::GetTempPath()) ("TTRec_Phase1Test_" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $tempTestDir -Force | Out-Null

try {
    $settingsFile = Join-Path $tempTestDir "settings.test.json"
    $s1 = New-Object TTRec.AppSettings
    $s1.OutputDirectory = "C:\Users\Test\Documents\TTRec\日本語フォルダー"
    $s1.SelectedLanguage = "en-US"
    $s1.Save($settingsFile)
    $s2 = [TTRec.AppSettings]::Load($settingsFile)
    Assert-True ($s2.OutputDirectory -eq $s1.OutputDirectory -and $s2.SelectedLanguage -eq "en-US") "Unit: AppSettings JSON round-trip with Japanese path"

    # ---------------------------------------------------------
    # F02: Device Enumeration
    # ---------------------------------------------------------
    $devices = [TTRec.DeviceManager]::GetActiveRenderDevices()
    Assert-True ($devices.Count -ge 1) "F02: Active render devices enumerated" ("Count=" + $devices.Count)

    if ($devices.Count -ge 1) {
        # ---------------------------------------------------------
        # T04 (Part 1) & T08: Pure Silence Recording Time Continuity & NullTranscriber
        # ---------------------------------------------------------
        $ctrl = New-Object TTRec.SessionController
        try {
            $ctrl.StartSession($tempTestDir, "", "None", "ja-JP")
            Start-Sleep -Milliseconds 1500
            $ctrl.StopSession()
            $snap = $ctrl.GetSnapshot()

            $wavMeta = Read-WavMetadata -Path $snap.ActiveWavPath
            Assert-True ($wavMeta.Riff -eq "RIFF" -and $wavMeta.Wave -eq "WAVE" -and $wavMeta.FormatTag -eq 1 -and $wavMeta.Bits -eq 16) "T03: Valid RIFF WAVE PCM16 header"
            Assert-True ($wavMeta.FileLength -eq ($wavMeta.DataSize + 44)) "T03: Exact WAV file length matches header data size" ("File=" + $wavMeta.FileLength)
            Assert-True (($wavMeta.DurationSec -ge 1.25) -and ($wavMeta.DurationSec -le 1.85)) "T04a: Silence duration matches wall-clock time" ("Duration=" + $wavMeta.DurationSec.ToString("F2") + "s")
            Assert-True ([string]::IsNullOrEmpty($snap.ActiveTxtPath)) "T08: Recording-only mode produces WAV without requiring speech recognizer"
        }
        finally {
            $ctrl.Dispose()
        }

        # ---------------------------------------------------------
        # T02, T03 & T04 (Part 2): Silence -> Playback -> Silence -> Playback Resume + Player Load
        # ---------------------------------------------------------
        $ctrl2 = New-Object TTRec.SessionController
        try {
            $ctrl2.StartSession($tempTestDir, "", "None", "ja-JP")
            Start-Sleep -Milliseconds 350

            # Play a very soft 250ms sine tone through default output
            $toneStream1 = New-GentleSineWavStream -DurationMs 250 -Amplitude 0.025
            $player1 = New-Object System.Media.SoundPlayer($toneStream1)
            $player1.PlaySync()
            $player1.Dispose()
            $toneStream1.Dispose()

            # Silence gap
            Start-Sleep -Milliseconds 400

            # Resume playback
            $toneStream2 = New-GentleSineWavStream -DurationMs 250 -Amplitude 0.025
            $player2 = New-Object System.Media.SoundPlayer($toneStream2)
            $player2.PlaySync()
            $player2.Dispose()
            $toneStream2.Dispose()

            Start-Sleep -Milliseconds 300
            $ctrl2.StopSession()
            $snap2 = $ctrl2.GetSnapshot()
            $wavMeta2 = Read-WavMetadata -Path $snap2.ActiveWavPath

            Assert-True (($wavMeta2.DurationSec -ge 1.30) -and ($wavMeta2.DurationSec -le 2.10)) "T04b: Silence + playback + resume duration continuity" ("Duration=" + $wavMeta2.DurationSec.ToString("F2") + "s, MaxSample=" + $wavMeta2.MaxAbsSample)

            # Verify standard .NET SoundPlayer can parse and load the recorded WAV without error
            $verifyPlayer = New-Object System.Media.SoundPlayer($snap2.ActiveWavPath)
            $verifyPlayer.Load()
            $verifyPlayer.Dispose()
            Assert-True $true "T03b: Recorded WAV loads cleanly in standard SoundPlayer"
        }
        finally {
            $ctrl2.Dispose()
        }

        # ---------------------------------------------------------
        # T07: Faulty Transcriber Isolation (Transcriber throws -> Recording continues)
        # ---------------------------------------------------------
        $ctrlFault = New-Object TTRec.SessionController
        try {
            $faultDelegate = [Func[TTRec.AudioChunk, bool]]{
                param($chunk)
                throw (New-Object System.InvalidOperationException("Simulated recognizer crash!"))
            }
            $ctrlFault.RegisterTranscriber("FaultyMock", "Faulty Mock", {
                return New-Object TTRec.CallbackTranscriber("FaultyMock", "Faulty Mock", $faultDelegate)
            }.GetNewClosure())
            $ctrlFault.StartSession($tempTestDir, "", "FaultyMock", "ja-JP")
            Start-Sleep -Milliseconds 800
            $snapDuring = $ctrlFault.GetSnapshot()
            $ctrlFault.StopSession()
            $snapAfter = $ctrlFault.GetSnapshot()
            $wavMetaFault = Read-WavMetadata -Path $snapAfter.ActiveWavPath

            Assert-True ($snapDuring.RecordingState -eq [TTRec.RecordingSessionState]::Recording) "T07a: Recording stays active despite recognizer throwing exceptions"
            Assert-True ($snapDuring.TranscriberState -eq [TTRec.TranscriberState]::Error) "T07b: Recognizer error state explicitly surfaced" ("Status=" + $snapDuring.TranscriberStatusText)
            Assert-True ($wavMetaFault.DurationSec -ge 0.60) "T07c: WAV saved intact despite recognizer failure" ("Duration=" + $wavMetaFault.DurationSec.ToString("F2") + "s")
        }
        finally {
            $ctrlFault.Dispose()
        }

        # ---------------------------------------------------------
        # T05: 10x Repeated Start / Stop Stress Test
        # ---------------------------------------------------------
        $ctrlRepeat = New-Object TTRec.SessionController
        $repeatDir = Join-Path $tempTestDir "Repeat10"
        $allTenOk = $true
        [GC]::Collect()
        $memBefore = [GC]::GetTotalMemory($true)
        try {
            for ($iter = 1; $iter -le 10; $iter++) {
                $ctrlRepeat.StartSession($repeatDir, "", "None", "ja-JP")
                Start-Sleep -Milliseconds 180
                $ctrlRepeat.StopSession()
                $sp = $ctrlRepeat.GetSnapshot()
                if (-not (Test-Path -LiteralPath $sp.ActiveWavPath)) {
                    $allTenOk = $false
                    break
                }
                $m = Read-WavMetadata -Path $sp.ActiveWavPath
                if ($m.Riff -ne "RIFF" -or $m.DataSize -le 0) {
                    $allTenOk = $false
                    break
                }
            }
        }
        catch {
            $allTenOk = $false
            Write-Host ("Repeat error: " + $_.Exception.Message) -ForegroundColor Red
        }
        finally {
            $ctrlRepeat.Dispose()
        }
        [GC]::Collect()
        [GC]::WaitForPendingFinalizers()
        [GC]::Collect()
        $memAfter = [GC]::GetTotalMemory($true)
        $memDeltaMb = ($memAfter - $memBefore) / (1024.0 * 1024.0)
        $wavCount10 = @(Get-ChildItem -LiteralPath $repeatDir -Filter "*.wav" -File).Count
        Assert-True ($allTenOk -and ($wavCount10 -eq 10)) "T05: 10 consecutive start/stop cycles succeeded with 10 unique WAVs" ("WAVs=" + $wavCount10 + ", ManagedMemDelta=" + $memDeltaMb.ToString("F2") + "MB")
    }

    # ---------------------------------------------------------
    # GUI Smoke Test (Non-blocking Show -> Timer Tick -> Close)
    # ---------------------------------------------------------
    $guiCtrl = New-Object TTRec.SessionController
    $guiSettings = New-Object TTRec.AppSettings
    $guiSettings.OutputDirectory = $tempTestDir
    $win = New-Object TTRec.MainWindow($guiCtrl, $guiSettings, (Join-Path $tempTestDir "gui_settings.json"))
    try {
        $win.Show()
        [System.Windows.Forms.Application]::DoEvents()
        Start-Sleep -Milliseconds 120
        [System.Windows.Forms.Application]::DoEvents()
        $titleOk = ($win.Text -eq "TTRec - PC Sound Recorder & Transcriber")
        $win.Close()
        Assert-True $titleOk "GUI: MainWindow instantiates, renders, pumps events, and closes cleanly"
    }
    finally {
        $win.Dispose()
        $guiCtrl.Dispose()
    }
}
finally {
    if (Test-Path -LiteralPath $tempTestDir) {
        Remove-Item -LiteralPath $tempTestDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host ""
Write-Host ("=== Summary: PASS={0}, FAIL={1} ===" -f $passCount, $failCount) -ForegroundColor ($(if ($failCount -eq 0) { "Green" } else { "Red" }))
if ($failCount -gt 0) {
    exit 1
}
exit 0
