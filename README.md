# TTRec (PC Sound Recorder & Transcriber)

Windows PC上で再生される音声を、通常のイヤホン・スピーカー出力のまま **WASAPI Loopback** で録音（WAV保存）し、並行してリアルタイム文字起こし（TXT / JSONL保存）を行うデスクトップGUIアプリケーションです。

## 特徴・設計方針

- **追加開発ツール不要**: Windows 10 / 11 標準搭載の **Windows PowerShell 5.1** と **.NET Framework (`Add-Type` / C# 5.0)** のみで起動時にビルド・実行します。
- **ソース配布クリーン構成**: コンパイル済みの `EXE` / `DLL` をリポジトリや基本配布物に含めません。管理者権限やシステム設定の永続変更も不要です。
- **録音と文字起こしの分離**: 認識処理の遅延・エラー・言語パック未導入時でも、音声ファイルの記録（WAV保存）を妨げない独立キュー設計を採用しています。
- **完全オフラインリアルタイム文字起こし**: Windows 標準音声認識（`System.Speech`）により、外部通信なしで PC 再生音声を逐次テキスト化し、タイムスタンプ付き `.txt` および `.jsonl` として保存します。

詳細な要件・設計は [docs/SoundRecorder_Development_Specification.md](docs/SoundRecorder_Development_Specification.md) を参照してください。

## 起動と使い方

1. リポジトリ直下の **`Start.cmd`** をダブルクリックして起動します。
2. 設定を確認します：
   - **出力デバイス**: 録音したい再生デバイス（イヤホン・スピーカー等、または既定の出力デバイス）を選択
   - **保存先**: 既定は `Documents\TTRec\Recordings`
   - **認識エンジン**: `Windows 標準音声認識 (System.Speech)` または `なし（録音専用）`
   - **言語**: `日本語 (ja-JP)` / `英語 (en-US)`（※Windows側に音声認識機能が未導入の言語には `[未導入]` と表示されます）
3. **「● 録音開始」** をクリックすると、録音とリアルタイム文字起こしが開始されます。
4. **「■ 停止・保存」** をクリックすると WAV ヘッダおよび認識結果の残処理が確定され、**「保存先を開く」** から以下の出力ファイルを確認できます：
   - `yyyyMMdd_HHmmss.wav` : 録音音声（16-bit PCM WAV）
   - `yyyyMMdd_HHmmss.txt` : 時刻付き確定文字起こしテキスト（UTF-8）
   - `yyyyMMdd_HHmmss.jsonl` : セグメント時刻・信頼度付き構造化ログ（UTF-8）

## 自動テストの実行方法

```powershell
# Phase 1 基本録音・エンコーディング・反復耐久テスト
& "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -STA -File ".\tests\Test-Phase1.ps1"

# Phase 2 リアルタイム音声認識・E2E Loopback・フォールバックテスト
& "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -STA -File ".\tests\Test-Phase2.ps1"
```

## ディレクトリ構成

```text
TTRec/
├── AGENTS.md                  # 開発規約・AIエージェント遵守事項（C# 5互換・文字コード規約等）
├── README.md                  # 本ファイル
├── Start.cmd                  # 起動用バッチスクリプト（ASCII + CRLF）
├── Main.ps1                   # 環境検査・Add-Typeコンパイル・GUI起動スクリプト
├── src/                       # 本体C#モジュールソース（WASAPI取得・WAV保存・セッション制御・WinForms GUI）
├── plugins/
│   ├── WindowsSpeech/         # Windows標準音声認識モジュール（WindowsSpeechTranscriber.cs）
│   └── Whisper/               # 将来のローカル Whisper 連携アダプター用（Phase 4）
├── tests/
│   ├── Test-Phase1.ps1        # Phase 1 自動受入試験スクリプト
│   └── Test-Phase2.ps1        # Phase 2 自動受入試験スクリプト
└── docs/
    ├── SoundRecorder_Development_Specification.md  # 開発仕様書
    ├── Phase0_Environment_Report.md                # Phase 0 実機環境確認レポート
    ├── Phase1_Verification_Report.md               # Phase 1 実装・受入試験レポート
    ├── Phase2_Verification_Report.md               # Phase 2 実装・受入試験レポート
    └── CHANGELOG.md                                # 変更履歴
```

## 開発ロードマップと進捗

- [x] **Phase 0**: 開発環境確認・技術検証（[Phase0_Environment_Report.md](docs/Phase0_Environment_Report.md)）
- [x] **Phase 1**: 基本録音MVP（[Phase1_Verification_Report.md](docs/Phase1_Verification_Report.md)）
- [x] **Phase 2**: リアルタイム文字起こし・初期製品完成目標（[Phase2_Verification_Report.md](docs/Phase2_Verification_Report.md)）
- [ ] **Phase 3**: 堅牢化・録音機能拡張（長時間自動分割、一時停止、デバイス切替自動追従、マイク別トラック等）
- [ ] **Phase 4**: ローカル Whisper 対応（`whisper.cpp` 外部プロセス連携アダプター）
- [ ] **Phase 5**: 高度機能（翻訳、専門用語辞書、SRT字幕、要約・議事録、外部連携等）

## 注意事項

- 録音にあたっては、対象音声の著作権、会議参加者の同意、所属組織のセキュリティ・コンプライアンス規定を必ず確認・遵守してください。
- 録音データ、文字起こしテキスト、モデルファイル、APIキー、ローカル設定・診断ログは `.gitignore` により Git 管理対象外としています。
