# Phase 0 開発環境確認・技術検証レポート

- 実施日: 2026-12-02
- 対象ワークスペース: `c:\Users\gogow\Documents\TTRec`
- 検証方針: システム設定・レジストリ・実行ポリシー等を一切変更せず、読み取りとインメモリ検証のみを実施。

## 1. 実機環境の確認結果

| 確認項目 | 実測結果 | 判定 |
|---|---|---|
| OS | Microsoft Windows 11 Home (Version 10.0.26200 / Build 26200, 64-bit) | OK |
| CPU | 12th Gen Intel(R) Core(TM) i7-1260P (x64, 16論理プロセッサ) | OK |
| GPU | Intel(R) Iris(R) Xe Graphics (Driver 32.0.101.7088) | OK（Phase 4参考） |
| PowerShell 5.1 | `5.1.26100.9818` (`64BitProcess: True`, `-STA` 起動で `ApartmentState: STA`) | OK |
| LanguageMode | `FullLanguage`（Constrained Language Mode 制限なし） | OK |
| ExecutionPolicy | `CurrentUser: RemoteSigned`（MachinePolicy / UserPolicy / LocalMachine は `Undefined`） | OK（ローカル `.ps1` を永続変更・Bypassなしで起動可能） |
| .NET CLR | `4.0.30319.42000` (.NET Framework 4.8.x) | OK |
| `Add-Type` / WinForms | `System.Windows.Forms` ロードおよびインメモリ C# コンパイル成功 | OK |
| WASAPI / MMDevice COM | `IMMDeviceEnumerator` / `IMMDevice` / `IAudioClient` の C# COM interop 成功。アクティブ再生エンドポイント 4件検出 | OK |
| 既定出力 MixFormat | `WAVE_FORMAT_EXTENSIBLE` (`0xFFFE`), 2ch, 48,000 Hz, 32-bit, ExtraSize=22 | OK（32-bit Float 対応必須を確認） |
| `System.Speech` 認識器 | 日本語 `MS-1041-80-DESK` (`ja-JP`) および英語 `MS-1033-80-DESK` (`en-US`) 導入済み | OK（Phase 2 対応可能） |

## 2. 実装上の技術的リスクと設計上の対策

1. **`Add-Type` の C# 5.0 言語仕様制約**
   - **リスク**: PowerShell 5.1 の `Add-Type` は .NET Framework 標準の `csc.exe`（C# 5.0）を呼び出すため、`$"..."`、`?.`、`nameof`、`out int x` 等の C# 6+ 構文を書くと起動時コンパイルに失敗する。
   - **対策**: `AGENTS.md` に禁止構文と代替構文を明記し、全 `.cs` ファイルを C# 5.0 純粋構文で統一する。
2. **WASAPI Loopback の無音区間（再生停止中）の挙動**
   - **リスク**: WASAPI Loopback は、再生エンドポイントに音声ストリームが流れていない間、`IAudioCaptureClient.GetNextPacketSize` が `0` を返し続けパケットが到着しないことがある。そのまま書き込むと「無音時間がスキップされて録音時間が実時間より短くなる」現象が起きる。また `AUDCLNT_BUFFERFLAGS_SILENT` フラグ付きパケットが来る場合もある。
   - **対策**:
     - `AUDCLNT_BUFFERFLAGS_SILENT` 時はゼロ埋めデータを生成して書き込む。
     - パケット未到着が一定時間（例: 20〜50ms）続いた場合も、経過時間またはタイマー駆動で無音PCMフレームを補完するか、ダミー無音レンダー（またはクロックベースの無音パディング）方式を採用して実時間との整合性（受入試験 T04）を確保する。
3. **`WAVEFORMATEXTENSIBLE` (48kHz / 32-bit IEEE Float / 2ch) の扱い**
   - **リスク**: 実機の既定 MixFormat が `0xFFFE` (`WAVEFORMATEXTENSIBLE`, SubFormat = IEEE Float) であるため、単純な 16-bit PCM 前提の WAV ヘッダでは再生できないプレイヤーがある。
   - **対策**:
     - `WAVEFORMATEXTENSIBLE` の `SubFormat` GUID（`KSDATAFORMAT_SUBTYPE_IEEE_FLOAT` / `KSDATAFORMAT_SUBTYPE_PCM`）を正確に解析する。
     - WAV 保存時は互換性の高い標準 16-bit PCM（または IEEE Float WAV + `fact` チャンク、あるいは設定可能な保存形式。標準プレイヤー互換性とファイルサイズ面では 48kHz / 2ch / 16-bit PCM 変換保存、または原形式 `WAVEFORMATEXTENSIBLE` 準拠ヘッダ出力）を検証して確実に標準プレイヤーで再生可能にする（受入試験 T03）。
     - 認識キュー側（`AudioConverter`）では 48kHz/2ch/Float32 → 16kHz/1ch/PCM16 へ確実に変換する。
4. **`System.Speech` へのライブ AudioStream 供給時のブロッキングと終了処理（Phase 2 向け）**
   - **リスク**: `SpeechRecognitionEngine.SetInputToAudioStream` に渡すカスタム `Stream` の `Read()` は認識スレッドから同期呼び出しされる。停止時に `Read()` がブロックしたままだとデッドロックや終了遅延が起きる。
   - **対策**: リングバッファ／ブロッキングキューを用いた専用 `SpeechAudioStream` を実装し、停止シグナル時に即座に `0`（EOF）を返して `RecognizeAsyncCancel()` / `RecognizeAsyncStop()` を安全に完了させる。
5. **RIFF/WAV 4GB 上限と異常終了時のヘッダ未確定**
   - **リスク**: 停止時にのみデータサイズを書く実装だと、異常終了時に 0 バイト扱いの壊れた WAV になる。
   - **対策**: 定期的（例: 数秒ごと）にファイル先頭の RIFF / data チャンクサイズを更新してフラッシュし、上限到達前に安全停止またはファイル分割を行える設計とする。

## 3. 未確定事項・確認事項（Phase 1 着手前）

1. **アプリ表示名・既定保存先フォルダ名**
   - リポジトリ名 `TTRec` に合わせて `Documents\TTRec\Recordings`（ウィンドウタイトル `TTRec - PC Sound Recorder & Transcriber`）とするか、仕様書仮称の `Documents\SoundRecorder\Recordings` とするか。
2. **WAV保存のデフォルトサンプル形式**
   - 標準プレイヤーや外部ツールでの互換性・容量バランスに優れる「エンドポイントのサンプルレート・チャンネル数を維持した 16-bit PCM WAV（例: 48kHz / 2ch / 16-bit）」を既定とするか、「32-bit IEEE Float 原形式のまま」を既定とするか（内部では両方対応可能）。
3. **Start.cmd の起動オプション**
   - 現環境では `CurrentUser: RemoteSigned` のため `-ExecutionPolicy Bypass` なしで `Start.cmd` から直接起動可能。別PCへZIP配布した際（Zone.Identifier 付与時）に備えて、通常の `Start.cmd`（ポリシー変更なし）を基本とし、失敗時に案内メッセージを出す方針でよいか。
