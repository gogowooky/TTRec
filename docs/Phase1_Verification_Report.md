# Phase 1 基本録音MVP 実装・受入試験レポート

- 実施日: 2026-12-02
- 対象フェーズ: Phase 1（基本録音MVP + `ITranscriber` 交換インターフェース基盤）
- 検証スクリプト: `tests/Test-Phase1.ps1`

## 1. 実装したファイル構成

- 起動・ブートストラップ
  - `Start.cmd`: Windows PowerShell 5.1 (`-NoProfile -STA`) による起動バッチ（永続ポリシー変更なし）
  - `Main.ps1`: 言語モード・STA検査、`src/*.cs`（および将来の `plugins/*/*.cs`）のインメモリ `Add-Type` コンパイル、GUI起動
- 本体 C# ソース（すべて C# 5.0 互換構文）
  - `src/NativeWasapi.cs`: Core Audio / MMDevice / WASAPI (`IMMDeviceEnumerator`, `IAudioClient`, `IAudioCaptureClient`, `IAudioRenderClient`, `IPropertyStore`) COM Interop 定義
  - `src/AudioTypes.cs`: `AudioFormatInfo`, `AudioChunk`, `AudioDeviceInfo`
  - `src/DeviceManager.cs`: 再生エンドポイント列挙（日本語フレンドリー名取得・既定デバイス解決）
  - `src/AudioCapture.cs`: WASAPI Loopback 共有モード取得、無音時クロック維持用 Silent Render Keep-Alive + タイマー補完フォールバック、`Prepare` / `BeginStreaming` 2段階開始
  - `src/AudioConverter.cs`: ピーク/RMSレベル算出、Float32/PCM → 16-bit PCM 変換、認識用 16kHz モノラル 16-bit PCM ダウンサンプル変換
  - `src/AudioRecorder.cs`: 独立ワーカースレッドによる RIFF WAVE (16-bit PCM) 保存、定期ヘッダサイズ確定フラッシュ、RIFF 4GB 上限保護（約3.9GB安全停止）
  - `src/ITranscriber.cs`: 認識エンジン共通契約（`ITranscriber`, `TranscriptResult`, `TranscriberConfig`, 各種イベント引数）
  - `src/NullTranscriber.cs`: 録音専用モード実装およびテスト・拡張用 `CallbackTranscriber`
  - `src/TranscriptStore.cs`: UTF-8 TXT 逐次保存・セグメント重複防止基盤
  - `src/SessionController.cs`: 録音キューと認識キューの完全分離、セッション開始・停止・ドレイン制御、異常時データ保護
  - `src/Settings.cs`: ローカル JSON 設定永続化（`settings.user.json`）
  - `src/Diagnostics.cs`: 音声内容・秘密情報を含まない運用診断ログ出力（`logs/`）
  - `src/MainWindow.cs`: 高DPI対応 Windows Forms GUI、カスタム描画入力レベルメーター、UIスレッドマーシャリング・60ms間引き更新

## 2. 受入試験の実施結果（実機検証）

`powershell.exe -NoProfile -STA -File .\tests\Test-Phase1.ps1` を実機で実行し、全項目合格を確認。

| 試験ID | 検証項目 | 実測結果 | 判定 |
|---|---|---|---|
| **T01** | 標準環境でのコンパイル・起動 | 追加ツール・管理者権限・ポリシー変更なしで `Add-Type` コンパイル・ロード成功 | PASS |
| **T12** | EXE / DLL バイナリ非混入 | ワークスペース内の `.exe` / `.dll` ファイル数 = `0`（インメモリコンパイル動作） | PASS |
| **F02** | 再生デバイスの列挙 | 既定エントリ＋アクティブ出力デバイス（スピーカー、Bluetoothヘッドホン、Voicemeeter等 計5項目）を日本語名で正常取得 | PASS |
| **T02 / T03** | 通常再生維持・WAV品質・標準再生互換 | 再生トーン（理論ピーク `819`）を Loopback 録音し、保存 WAV 内で `MaxSample = 819` を確認。RIFFヘッダサイズ完全一致、標準 `System.Media.SoundPlayer` でのロード成功 | PASS |
| **T04** | 無音区間および再生再開時の時間整合性 | 1.50秒の完全無音録音で WAV 長 `1.49〜1.50秒` を記録。無音→再生→無音→再生再開（約1.8秒）でも欠落・時間圧縮なし | PASS |
| **T05** | 開始・停止 10回連続反復 | 10回連続で開始・停止・WAV確定保存が成功（10ファイル生成、GC後マネージドメモリ増減 `+0.02 MB`、フリーズ・リーク兆候なし） | PASS |
| **T07** | 認識エンジン障害時の録音継続 | 認識ワーカー上で例外を発生させても `RecordingState` は `Recording` を維持し、認識エラー状態を明示した上で WAV 保存が正常完了 | PASS |
| **T08** | 認識器なし（録音専用モード） | `NullTranscriber` により認識器に依存せず録音・WAV保存が完了 | PASS |
| **GUI** | `MainWindow` 描画・イベント処理 | ウィンドウ生成、タイマー更新、終了処理が例外なく完了 | PASS |

## 3. 既知の制約・未検証事項（次フェーズ以降の確認対象）

1. **リアルタイム文字起こし本体（Phase 2 実装対象）**
   - Phase 1 時点では GUI の認識エンジン選択肢は「なし（録音専用）」のみ登録されている。Phase 2 で `plugins/WindowsSpeech/WindowsSpeechTranscriber.cs` を追加登録し、T06（日英テスト音声の逐次認識・TXT反映）を検証する。
2. **長時間連続録音（T09：60分連続試験）**
   - 短時間および反復試験（T04/T05）は完了しているが、実運用相当の 60分連続録音は未実施。
3. **特殊な出力環境での手動確認事項**
   - 排他モード（WASAPI Exclusive）を使用中のアプリがある場合のエラー表示確認、DRM保護コンテンツ再生時の挙動、録音中の Bluetooth イヤホン物理切断時（`AUDCLNT_E_DEVICE_INVALIDATED` ハンドリング実装済み）の実機抜き差し挙動は利用環境での確認対象とする。
