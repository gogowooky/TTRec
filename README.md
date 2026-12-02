# TTRec (PC Sound Recorder & Transcriber)

Windows PC上で再生される音声を、通常のイヤホン・スピーカー出力のまま **WASAPI Loopback** で録音（WAV保存）し、並行してリアルタイム文字起こしを行うデスクトップGUIアプリケーションです。

## 特徴・設計方針

- **追加開発ツール不要**: Windows 10 / 11 標準搭載の **Windows PowerShell 5.1** と **.NET Framework (`Add-Type` / C#)** のみで起動時にビルド・実行します。
- **ソース配布クリーン構成**: コンパイル済みの `EXE` / `DLL` をリポジトリや基本配布物に含めません。管理者権限やシステム設定の永続変更も不要です。
- **録音と文字起こしの分離**: 認識処理の遅延やエラーが発生しても、音声ファイルの記録（WAV保存）を妨げない独立キュー設計を採用します。
- **交換可能な認識エンジン**:
  - 初期対応: Windows 標準音声認識（`System.Speech.Recognition` / オフライン動作）および録音専用モード
  - 将来拡張: ローカル `whisper.cpp` アダプター連携等

詳細な要件・設計は [docs/SoundRecorder_Development_Specification.md](docs/SoundRecorder_Development_Specification.md) を参照してください。

## ディレクトリ構成

```text
TTRec/
├── AGENTS.md                  # 開発規約・AIエージェント遵守事項（C# 5互換ルール等）
├── README.md                  # 本ファイル
├── Start.cmd                  # 起動用バッチ（Phase 1で実装）
├── Main.ps1                   # ブートストラップ・コンパイルスクリプト（Phase 1で実装）
├── src/                       # 本体C#モジュールソース
├── plugins/
│   ├── WindowsSpeech/         # Windows標準音声認識モジュール（Phase 2）
│   └── Whisper/               # Whisper連携アダプター（Phase 4）
├── tests/                     # 標準PowerShell/C#テストスクリプト
└── docs/
    ├── SoundRecorder_Development_Specification.md  # 開発仕様書
    ├── Phase0_Environment_Report.md                # Phase 0 実機環境確認・技術検証レポート
    └── CHANGELOG.md                                # 変更履歴
```

## 開発ロードマップと進捗

- [x] **Phase 0**: 開発環境確認・技術検証（[Phase0_Environment_Report.md](docs/Phase0_Environment_Report.md)）
- [ ] **Phase 1**: 基本録音MVP（デバイス列挙・選択、WASAPI Loopback録音、WAV保存、Windows Forms GUI）
- [ ] **Phase 2**: リアルタイム文字起こし（`System.Speech` 連携、GUI逐次表示、TXT/JSONL保存）
- [ ] **Phase 3**: 堅牢化・録音機能拡張（長時間分割、一時停止、デバイス切替対応、マイク別トラック等）
- [ ] **Phase 4**: ローカル Whisper 対応
- [ ] **Phase 5**: 高度機能（翻訳、辞書、字幕、要約・外部連携等）

## 注意事項

- 録音にあたっては、対象音声の著作権、会議参加者の同意、所属組織のセキュリティ・コンプライアンス規定を必ず確認・遵守してください。
- 録音データ、文字起こしテキスト、モデルファイル、APIキー等は `.gitignore` により Git 管理対象外としています。
