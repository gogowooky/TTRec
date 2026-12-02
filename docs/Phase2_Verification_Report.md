# Phase 2 リアルタイム文字起こし 実装・受入試験レポート

- 実施日: 2026-12-02
- 対象フェーズ: Phase 2（初期製品の完成目標：Windows標準音声認識連携、GUI逐次表示、TXT/JSONL保存）
- 検証スクリプト: `tests/Test-Phase2.ps1` および回帰試験 `tests/Test-Phase1.ps1`

## 1. 実装・変更したファイル構成

- 追加プラグインモジュール
  - `plugins/WindowsSpeech/WindowsSpeechTranscriber.cs`:
    - `SapiLiveAudioStream`: SAPI `SetInputToAudioStream` 互換のブロッキングライブストリーム実装（`Length`, `Position`, `Seek(0, Current)` 対応、COM `ISequentialStream` 要求サイズ充填、上限 640KB バッファ制御、停止時ドレイン・タイムアウト保護）
    - `WindowsSpeechTranscriber`: `ITranscriber` 実装。`DictationGrammar` による連続音声認識、暫定結果（`SpeechHypothesized`）と確定結果（`SpeechRecognized`）の発行、`RecognizedAudio.AudioPosition` からの正確な相対時刻抽出、言語ごとの実体導入判定（`DetectLanguages`）
- 更新モジュール（**録音コアの `AudioCapture.cs` / `AudioRecorder.cs` は一切変更なし**）
  - `src/TranscriptStore.cs`: UTF-8 TXT 保存に加えて、タイムスタンプ・信頼度・セグメントIDを含む JSONL（`.jsonl`）の同時逐次保存と統計集計を実装
  - `src/SessionController.cs`: `WindowsSpeechTranscriber` の標準登録、認識器初期化失敗時（未導入言語選択時等）に空のTXTを作らず録音専用へ自動フォールバックする保護処理を追加
  - `src/MainWindow.cs` / `src/Settings.cs` / `Main.ps1`: `System.Speech` アセンブリ連携、利用可能言語の自動検出表示（未導入言語には `[未導入]` 明示）、暫定・確定テキストのリアルタイム表示、TXT/JSONL ファイル名表示

## 2. 受入試験の実施結果（実機検証）

| 試験ID | 検証項目 | 実測結果 | 判定 |
|---|---|---|---|
| **P2-01** | 全 C# ソース (`src/` + `plugins/`) の UTF-8 BOM 検査 | 全14ファイルで UTF-8 BOM + CRLF を確認 | PASS |
| **F08 / T13** | 録音主要コード無変更での認識器統合 | `AudioCapture` / `AudioRecorder` を変更せず `WindowsSpeech` と `None` の切替動作を確認 | PASS |
| **F07** | 認識器の言語検出・実体導入チェック | `ja-JP`（利用可能: `True`）、`en-US`（トークンのみ・音声認識パック未導入: `False`）を正確に判別 | PASS |
| **F06 / F10** | TXT および JSONL 逐次保存・重複防止 | 確定セグメントが `.txt` / `.jsonl` 両方に UTF-8 出力され、同一 `segmentId` の重複書き込みが抑止されることを確認 | PASS |
| **T06a** | マイク非依存のライブPCMストリーム認識 | 16kHz/1ch/16-bit PCM チャンク供給により、暫定結果（18回）と確定結果（`本日は晴天なり 次回の会議で試験結果を確認します`）を取得 | PASS |
| **T06b / T06c** | WASAPI Loopback + WAV保存 + リアルタイム認識 E2E | PC既定出力で再生した日本語音声を Loopback 取得し、WAV保存と並行してリアルタイム文字起こし・TXT/JSONL保存まで一貫動作することを確認 | PASS |
| **F09 / T08** | 未導入言語指定時の録音継続フォールバック | 未導入カルチャを指定して開始してもクラッシュせず、理由を認識状態に明示したまま WAV 録音が正常完了することを確認 | PASS |

## 3. 既知の制約・利用上の案内

1. **英語（`en-US`）音声認識の利用条件**
   - 検証PCには `MS-1033-80-DESK` のレジストリ定義のみ存在し、Windows のオプション機能「英語 (米国) 音声認識」本体が未導入のため、初期状態では GUI の言語欄に `英語 (en-US) [未導入]` と表示されます。
   - 英語認識を使用する場合は、Windows の「設定 ＞ 時刻と言語 ＞ 言語と地域 ＞ English (United States) の言語のオプション」から音声認識パックを追加すると、アプリ側の変更なしに自動で有効化されます（アプリのポリシーに従い、無断インストールは行いません）。
2. **Windows 標準音声認識（SAPI）の精度特性**
   - 一般的な日本語会話・定型文はオフライン・低負荷で認識可能ですが、専門用語（医学・薬学・固有名詞等）やBGM重畳音声では誤変換が生じる場合があります。より高精度な認識が必要な用途に向けては、Phase 4 でローカル Whisper アダプター（`plugins/Whisper/`）を追加できる構造としています。
