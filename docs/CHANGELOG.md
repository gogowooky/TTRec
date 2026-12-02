# Changelog

本プロジェクトの主要な変更履歴を記録します。

## [0.2.0] - 2026-12-02 (Phase 2: リアルタイム文字起こし・初期製品完成)

### Added
- `plugins/WindowsSpeech/WindowsSpeechTranscriber.cs`: `.NET Framework` 標準 `System.Speech.Recognition` を用いたオフライン逐次音声認識モジュール（SAPI互換ライブPCMストリーム、暫定・確定イベント発行、終了時ドレイン制御、導入済み認識器の実体検査）を実装
- `src/TranscriptStore.cs`: UTF-8 `.txt` に加え、セグメント時刻・信頼度・エンジン情報を含む `.jsonl` の同時逐次出力を追加
- `tests/Test-Phase2.ps1` / `docs/Phase2_Verification_Report.md`: ライブPCMストリーム認識、WASAPI Loopback 録音＋認識並列 E2E 試験、未導入言語フォールバック試験を追加

### Changed
- `Main.ps1` / `src/SessionController.cs` / `src/MainWindow.cs` / `src/Settings.cs`: 録音コア（`AudioCapture` / `AudioRecorder`）を変更せず `WindowsSpeech` エンジンを標準登録し、言語導入状態の自動表示とリアルタイム文字起こし表示を統合

### Fixed
- `Start.cmd` を純粋 ASCII + CRLF に統一し、全 `.ps1` / `.cs` ファイルを UTF-8（BOM付き）+ CRLF に統一（`cmd.exe` および PowerShell 5.1 での文字化け・オフセットずれ防止）

## [0.1.0] - 2026-12-02 (Phase 1: 基本録音MVP)

### Added
- `Start.cmd` / `Main.ps1`: Windows PowerShell 5.1 (`-NoProfile -STA`) と `Add-Type` によるインメモリビルド・起動基盤を実装
- `src/NativeWasapi.cs`, `src/DeviceManager.cs`, `src/AudioCapture.cs`: MMDevice / WASAPI Loopback COM Interop による再生デバイス列挙・音声取得・無音時の実時間維持機構を実装
- `src/AudioConverter.cs`, `src/AudioRecorder.cs`: 入力レベル計測、16-bit PCM WAV 保存、定期ヘッダフラッシュ、RIFF サイズ上限保護を実装
- `src/ITranscriber.cs`, `src/NullTranscriber.cs`, `src/TranscriptStore.cs`, `src/SessionController.cs`: 録音系と認識系を分離したデュアルキュー・セッション管理基盤を実装
- `src/MainWindow.cs`, `src/Settings.cs`, `src/Diagnostics.cs`: 高DPI対応 Windows Forms GUI、カスタム入力レベルメーター、設定保存、診断ログを実装
- `tests/Test-Phase1.ps1` / `docs/Phase1_Verification_Report.md`: Phase 1 自動受入試験スイートおよび検証結果レポートを追加
- 開発仕様書 `docs/SoundRecorder_Development_Specification.md`、`AGENTS.md`、`docs/Phase0_Environment_Report.md` を整備
