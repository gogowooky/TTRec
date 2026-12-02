# TTRec (PC Sound Recorder & Transcriber)

Windows PC上で再生される音声を、通常のイヤホン・スピーカー出力のまま **WASAPI Loopback** で録音（WAV保存）し、並行してリアルタイム文字起こしを行うデスクトップGUIアプリケーションです。

## 特徴・設計方針

- **追加開発ツール不要**: Windows 10 / 11 標準搭載の **Windows PowerShell 5.1** と **.NET Framework (`Add-Type` / C# 5.0)** のみで起動時にビルド・実行します。
- **ソース配布クリーン構成**: コンパイル済みの `EXE` / `DLL` をリポジトリや基本配布物に含めません。管理者権限やシステム設定の永続変更も不要です。
- **録音と文字起こしの分離**: 認識処理の遅延やエラーが発生しても、音声ファイルの記録（WAV保存）を妨げない独立キュー設計を採用しています。
- **無音区間の実時間維持**: 再生音声が無い時間帯でも実時間どおりの無音フレームを維持し、録音時間のズレを防ぎます。

詳細な要件・設計は [docs/SoundRecorder_Development_Specification.md](docs/SoundRecorder_Development_Specification.md) を参照してください。

## 起動方法

1. リポジトリ直下の **`Start.cmd`** をダブルクリックして起動します（または以下のコマンドを実行します）。
   ```bat
   "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -STA -File ".\Main.ps1"
   ```
2. 出力デバイスと保存先フォルダー（既定: `Documents\TTRec\Recordings`）を確認し、**「● 録音開始」** をクリックします。
3. **「■ 停止・保存」** をクリックすると WAV ヘッダが確定され、**「保存先を開く」** から録音ファイルを確認できます。

## テストの実行方法

```powershell
& "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -STA -File ".\tests\Test-Phase1.ps1"
```

## ディレクトリ構成

```text
TTRec/
├── AGENTS.md                  # 開発規約・AIエージェント遵守事項（C# 5互換ルール等）
├── README.md                  # 本ファイル
├── Start.cmd                  # 起動用バッチスクリプト
├── Main.ps1                   # 環境検査・Add-Typeコンパイル・GUI起動スクリプト
├── src/                       # 本体C#モジュールソース（WASAPI取得・WAV保存・セッション制御・WinForms GUI）
├── plugins/
│   ├── WindowsSpeech/         # Windows標準音声認識モジュール（Phase 2）
│   └── Whisper/               # Whisper連携アダプター（Phase 4）
├── tests/
│   └── Test-Phase1.ps1        # Phase 1 自動受入試験スクリプト
└── docs/
    ├── SoundRecorder_Development_Specification.md  # 開発仕様書
    ├── Phase0_Environment_Report.md                # Phase 0 実機環境確認レポート
    ├── Phase1_Verification_Report.md               # Phase 1 実装・受入試験レポート
    └── CHANGELOG.md                                # 変更履歴
```

## 開発ロードマップと進捗

- [x] **Phase 0**: 開発環境確認・技術検証（[Phase0_Environment_Report.md](docs/Phase0_Environment_Report.md)）
- [x] **Phase 1**: 基本録音MVP（デバイス列挙・選択、WASAPI Loopback録音、WAV保存、Windows Forms GUI / [Phase1_Verification_Report.md](docs/Phase1_Verification_Report.md)）
- [ ] **Phase 2**: リアルタイム文字起こし（`System.Speech` 連携、GUI逐次表示、TXT保存）
- [ ] **Phase 3**: 堅牢化・録音機能拡張（長時間分割、一時停止、デバイス切替対応、マイク別トラック等）
- [ ] **Phase 4**: ローカル Whisper 対応
- [ ] **Phase 5**: 高度機能（翻訳、辞書、字幕、要約・外部連携等）

## 注意事項

- 録音にあたっては、対象音声の著作権、会議参加者の同意、所属組織のセキュリティ・コンプライアンス規定を必ず確認・遵守してください。
- 録音データ、文字起こしテキスト、モデルファイル、APIキー、ローカル設定・診断ログは `.gitignore` により Git 管理対象外としています。
