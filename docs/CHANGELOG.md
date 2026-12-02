# Changelog

本プロジェクトの主要な変更履歴を記録します。

## [0.1.0] - 2026-12-02 (Phase 1: 基本録音MVP)

### Added
- `Start.cmd` / `Main.ps1`: Windows PowerShell 5.1 (`-NoProfile -STA`) と `Add-Type` によるインメモリビルド・起動基盤を実装
- `src/NativeWasapi.cs`, `src/DeviceManager.cs`, `src/AudioCapture.cs`: MMDevice / WASAPI Loopback COM Interop による再生デバイス列挙・音声取得・無音時の実時間維持機構を実装
- `src/AudioConverter.cs`, `src/AudioRecorder.cs`: 入力レベル計測、16-bit PCM WAV 保存、定期ヘッダフラッシュ、RIFF サイズ上限保護を実装
- `src/ITranscriber.cs`, `src/NullTranscriber.cs`, `src/TranscriptStore.cs`, `src/SessionController.cs`: 録音系と認識系を分離したデュアルキュー・セッション管理基盤を実装
- `src/MainWindow.cs`, `src/Settings.cs`, `src/Diagnostics.cs`: 高DPI対応 Windows Forms GUI、カスタム入力レベルメーター、設定保存、診断ログを実装
- `tests/Test-Phase1.ps1` / `docs/Phase1_Verification_Report.md`: Phase 1 自動受入試験スイート（T01〜T05, T07, T08, T12, GUIスモーク）および検証結果レポートを追加
- 開発仕様書 `docs/SoundRecorder_Development_Specification.md`、`AGENTS.md`、`docs/Phase0_Environment_Report.md` を整備
