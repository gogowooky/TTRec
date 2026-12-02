# Phase 2 Automated Acceptance & End-to-End Speech Recognition Tests
# Run with: "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -STA -File ".\tests\Test-Phase2.ps1"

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

Write-Host "=== Phase 2 Acceptance Test Suite ===" -ForegroundColor Cyan

# 1. Encoding check across src/ and plugins/
$allCs = @(Get-ChildItem -Path (Join-Path $RepoRoot "src"), (Join-Path $RepoRoot "plugins") -Filter "*.cs" -Recurse -File)
$missingBom = @($allCs | Where-Object {
    $b = [System.IO.File]::ReadAllBytes($_.FullName)
    -not ($b.Length -ge 3 -and $b[0] -eq 0xEF -and $b[1] -eq 0xBB -and $b[2] -eq 0xBF)
})
Assert-True ($missingBom.Count -eq 0) "P2-01: All C# files in src/ and plugins/ have UTF-8 BOM" ("TotalCS=" + $allCs.Count)

# 2. Load application & verify plugin registration without modifying AudioCapture/AudioRecorder
& $MainPs1 -LoadOnly
Add-Type -AssemblyName System.Speech

$ctrlCheck = New-Object TTRec.SessionController
$engines = $ctrlCheck.GetRegisteredTranscribers()
$hasWinSpeech = ($engines | Where-Object { $_.EngineId -eq "WindowsSpeech" } | Measure-Object).Count -eq 1
$hasNone = ($engines | Where-Object { $_.EngineId -eq "None" } | Measure-Object).Count -eq 1
$ctrlCheck.Dispose()
Assert-True ($hasWinSpeech -and $hasNone) "F08: WindowsSpeech and None transcribers registered"

# 3. Language Detection (F07)
$langs = [TTRec.WindowsSpeechTranscriber]::DetectLanguages()
$jaInfo = $langs | Where-Object { $_.CultureCode -eq "ja-JP" } | Select-Object -First 1
$enInfo = $langs | Where-Object { $_.CultureCode -eq "en-US" } | Select-Object -First 1
Assert-True ($null -ne $jaInfo -and $null -ne $enInfo) "F07: Japanese and English language entries detected" ("ja=" + $jaInfo.IsAvailable + ", en=" + $enInfo.IsAvailable)

$tempDir = Join-Path ([System.IO.Path]::GetTempPath()) ("TTRec_Phase2Test_" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $tempDir -Force | Out-Null

try {
    # ---------------------------------------------------------
    # 4. TranscriptStore TXT + JSONL + Deduplication Test (F06 / F10)
    # ---------------------------------------------------------
    $storeTxt = Join-Path $tempDir "store_test.txt"
    $store = New-Object TTRec.TranscriptStore
    try {
        $store.Open($storeTxt)
        $r1 = New-Object TTRec.TranscriptResult
        $r1.SessionId = "20261202_225500"
        $r1.StreamId = "loopback"
        $r1.SegmentId = "seg_0001"
        $r1.StartMs = 1250
        $r1.EndMs = 3400
        $r1.Text = "テスト結果を確認します。"
        $r1.IsFinal = $true
        $r1.EngineId = "WindowsSpeech"
        $r1.Language = "ja-JP"
        $r1.Confidence = [single]0.85

        $w1 = $store.AppendFinalResult($r1)
        $wDup = $store.AppendFinalResult($r1)
    }
    finally {
        $store.Dispose()
    }
    $txtLines = @(Get-Content -LiteralPath $storeTxt -Encoding UTF8)
    $jsonlPath = Join-Path $tempDir "store_test.jsonl"
    $jsonlLines = @(Get-Content -LiteralPath $jsonlPath -Encoding UTF8)
    Assert-True ($w1 -and (-not $wDup) -and $txtLines.Count -eq 1 -and $jsonlLines.Count -eq 1) "F06/F10: TranscriptStore writes UTF-8 TXT and JSONL without duplicates"

    # ---------------------------------------------------------
    # 5. Direct Live Stream Speech Recognition Test (T06 - Mic-independent PCM feed)
    # ---------------------------------------------------------
    if ($jaInfo -and $jaInfo.IsAvailable) {
        $synth = New-Object System.Speech.Synthesis.SpeechSynthesizer
        $msSynth = New-Object System.IO.MemoryStream
        try {
            $synth.SelectVoiceByHints(
                [System.Speech.Synthesis.VoiceGender]::NotSet,
                [System.Speech.Synthesis.VoiceAge]::NotSet,
                0,
                (New-Object System.Globalization.CultureInfo("ja-JP")))
            $sapiFmt = New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo(
                16000,
                [System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen,
                [System.Speech.AudioFormat.AudioChannel]::Mono)
            $synth.SetOutputToAudioStream($msSynth, $sapiFmt)
            $synth.Speak("本日は晴天なり。次回の会議で試験結果を確認します。")
            $synth.SetOutputToNull()
            $speechPcm = $msSynth.ToArray()
        }
        finally {
            $msSynth.Dispose()
            $synth.Dispose()
        }

        $transcriber = New-Object TTRec.WindowsSpeechTranscriber
        $directStore = New-Object TTRec.TranscriptStore
        $directTxt = Join-Path $tempDir "direct_ja.txt"
        $directStore.Open($directTxt)
        try {
            $cfg = New-Object TTRec.TranscriberConfig
            $cfg.EngineId = "WindowsSpeech"
            $cfg.Language = "ja-JP"
            $fmt16k = [TTRec.AudioFormatInfo]::CreatePcm16(16000, 1)

            $handler = [System.EventHandler[TTRec.TranscriptReceivedEventArgs]]::CreateDelegate(
                [System.EventHandler[TTRec.TranscriptReceivedEventArgs]],
                $directStore,
                "HandleTranscriptEvent")
            $transcriber.add_TranscriptReceived($handler)

            $transcriber.Initialize($cfg, $fmt16k)
            $transcriber.Start("test_ja_direct")

            # Feed 300ms silence -> speech in 40ms (1280-byte) chunks -> 600ms silence
            $leadSil = New-Object byte[](16000 * 2 * 300 / 1000)
            $null = $transcriber.SubmitAudio((New-Object TTRec.AudioChunk($leadSil, $fmt16k, "loopback", 0, 0, 0, $true)))

            $seq = 1
            for ($off = 0; $off -lt $speechPcm.Length; $off += 1280) {
                $len = [Math]::Min(1280, $speechPcm.Length - $off)
                $slice = New-Object byte[]($len)
                [Buffer]::BlockCopy($speechPcm, $off, $slice, 0, $len)
                $relMs = [long](($off / 2) * 1000 / 16000)
                $null = $transcriber.SubmitAudio((New-Object TTRec.AudioChunk($slice, $fmt16k, "loopback", ($off / 2), $relMs, $seq++, $false)))
                Start-Sleep -Milliseconds 4
            }

            $trailSil = New-Object byte[](16000 * 2 * 600 / 1000)
            $null = $transcriber.SubmitAudio((New-Object TTRec.AudioChunk($trailSil, $fmt16k, "loopback", 0, 3000, $seq, $true)))

            $transcriber.Stop($true, 5000)
        }
        finally {
            $transcriber.Dispose()
            $directStore.Dispose()
        }

        $joinedText = $directStore.AllFinalText
        $hypCount = $directStore.HypothesisCount
        $matchedKeyword = ($joinedText -like "*晴天*") -or ($joinedText -like "*会議*") -or ($joinedText -like "*試験*") -or ($joinedText -like "*確認*")
        Assert-True ($directStore.FinalCount -ge 1 -and $matchedKeyword) "T06a: Direct live PCM stream recognized Japanese speech" ("Finals='" + $joinedText + "', Hypotheses=" + $hypCount)

        # ---------------------------------------------------------
        # 6. Full End-to-End WASAPI Loopback + Parallel WAV + Live Speech Recognition + TXT/JSONL (T02 + T06)
        # ---------------------------------------------------------
        $e2eDir = Join-Path $tempDir "E2E"
        $ctrlE2E = New-Object TTRec.SessionController
        try {
            $ctrlE2E.StartSession($e2eDir, "", "WindowsSpeech", "ja-JP")
            Start-Sleep -Milliseconds 350

            # Play synthesized Japanese phrase at modest volume through default render endpoint
            $msWav = New-Object System.IO.MemoryStream
            $synthPlay = New-Object System.Speech.Synthesis.SpeechSynthesizer
            try {
                $synthPlay.SelectVoiceByHints(
                    [System.Speech.Synthesis.VoiceGender]::NotSet,
                    [System.Speech.Synthesis.VoiceAge]::NotSet,
                    0,
                    (New-Object System.Globalization.CultureInfo("ja-JP")))
                $synthPlay.Volume = 35
                $synthPlay.SetOutputToWaveStream($msWav)
                $synthPlay.Speak("本日は晴天なり。試験結果を確認します。")
                $synthPlay.SetOutputToNull()
                $msWav.Position = 0

                $sp = New-Object System.Media.SoundPlayer($msWav)
                $sp.PlaySync()
                $sp.Dispose()
            }
            finally {
                $synthPlay.Dispose()
                $msWav.Dispose()
            }

            # Allow trailing silence so SAPI finalizes utterance before StopSession drains
            Start-Sleep -Milliseconds 900
            $ctrlE2E.StopSession()
            $snapE2E = $ctrlE2E.GetSnapshot()

            $wavExists = Test-Path -LiteralPath $snapE2E.ActiveWavPath
            $txtExists = Test-Path -LiteralPath $snapE2E.ActiveTxtPath
            $jsonlPathE2E = [System.IO.Path]::ChangeExtension($snapE2E.ActiveTxtPath, ".jsonl")
            $jsonlExists = Test-Path -LiteralPath $jsonlPathE2E
            $txtContent = if ($txtExists) { (Get-Content -LiteralPath $snapE2E.ActiveTxtPath -Encoding UTF8) -join " | " } else { "" }

            Assert-True ($wavExists -and $txtExists -and $jsonlExists) "T06b: Parallel WAV + TXT + JSONL files created in E2E session"
            Assert-True (-not [string]::IsNullOrEmpty($txtContent)) "T06c: WASAPI Loopback audio transcribed live and saved to TXT" ("TXT='" + $txtContent + "'")
        }
        finally {
            $ctrlE2E.Dispose()
        }
    }

    # ---------------------------------------------------------
    # 7. Missing / Unavailable Language Pack Fallback Test (F09 / T07 / T08)
    # ---------------------------------------------------------
    $unavailDir = Join-Path $tempDir "UnavailableLang"
    $ctrlUnavail = New-Object TTRec.SessionController
    try {
        # Request a non-existent culture so recognizer initialization fails deterministically
        $ctrlUnavail.StartSession($unavailDir, "", "WindowsSpeech", "fr-CA")
        Start-Sleep -Milliseconds 600
        $snapMid = $ctrlUnavail.GetSnapshot()
        $ctrlUnavail.StopSession()
        $snapEnd = $ctrlUnavail.GetSnapshot()

        $wavSaved = (Test-Path -LiteralPath $snapEnd.ActiveWavPath) -and ((Get-Item -LiteralPath $snapEnd.ActiveWavPath).Length -gt 44)
        Assert-True ($snapMid.RecordingState -eq [TTRec.RecordingSessionState]::Recording -and $wavSaved) "F09/T08: Missing recognizer language gracefully falls back to recording WAV" ("RecogStatus=" + $snapMid.TranscriberStatusText)
    }
    finally {
        $ctrlUnavail.Dispose()
    }
}
finally {
    if (Test-Path -LiteralPath $tempDir) {
        Remove-Item -LiteralPath $tempDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}

Write-Host ""
Write-Host ("=== Summary: PASS={0}, FAIL={1} ===" -f $passCount, $failCount) -ForegroundColor ($(if ($failCount -eq 0) { "Green" } else { "Red" }))
if ($failCount -gt 0) {
    exit 1
}
exit 0
