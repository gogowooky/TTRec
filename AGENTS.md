# AGENTS.md — 開発規約・AIエージェント遵守事項

本リポジトリの開発・改修を行うAIエージェント（Antigravity / Codex 等）および開発者は、`docs/SoundRecorder_Development_Specification.md` を基準文書とし、以下のルールを厳守すること。

## 1. 絶対遵守事項（ハード制約）

1. **Windows標準機能のみで動作させること**
   - 実行基盤は **Windows PowerShell 5.1 (`powershell.exe -NoProfile -STA`) + 標準 .NET Framework 4.x (`Add-Type`)** とする。
   - Visual Studio、.NET SDK、MSVC、Python、Node.js、NAudio 等の外部ツール・外部ライブラリを基本機能の必須条件にしてはならない。
2. **コンパイル済みバイナリ（EXE / DLL）を配布物・Git管理に含めないこと**
   - 起動時にローカルPC標準の `Add-Type` で C# ソースをコンパイルする構成を維持する。
3. **システム環境の無断・永続変更を禁止する**
   - 管理者権限（UAC昇格）の要求、レジストリの永続変更、`Set-ExecutionPolicy` による `CurrentUser` / `LocalMachine` の永続変更、言語パック等の無断インストールは一切行わない。
   - 実行ポリシー指定が必要な場合も、利用者選択によるプロセス限定（`-ExecutionPolicy Bypass`）に留め、GPO / AppLocker / WDAC / Constrained Language Mode 等の組織制限を回避しない。
4. **録音系と文字起こし系の完全分離**
   - キャプチャスレッド上で重いファイルI/Oや音声認識を行わない。
   - 録音用キューと認識用キューを独立させ、認識エンジンの遅延・例外・未導入時でも録音（WAV保存）が途切れない構造を死守する。
5. **プライバシー・オフライン原則**
   - 基本機能は完全オフラインで動作させる。無断の外部通信・テレメトリ送信を禁止する。
   - 録音データ、文字起こし出力、秘密情報（APIキー等）、音声内容を診断ログやGit履歴に残さない。

## 2. C# 言語仕様の重要な技術制約（C# 5.0 互換）

Windows PowerShell 5.1 の `Add-Type` は標準 .NET Framework 同梱の `csc.exe`（**C# 5.0 コンパイラ**）を使用する。**C# 6.0 以降の構文を使用すると起動時コンパイルエラーになるため絶対に使用しないこと。**

- **使用禁止（C# 6+ 構文）** → **代替手段（C# 5 互換）**
  - 文字列補間 `$"Hello {x}"` → `string.Format("Hello {0}", x)` または文字列連結
  - null条件演算子 `obj?.Prop` / `handler?.Invoke(...)` → 明示的な `if (obj != null)` またはローカル変数コピー後の null チェック
  - `nameof(x)` → 文字列リテラル `"x"`
  - 自動実装プロパティの初期化子 `public int Count { get; set; } = 0;` / getter-only 自動プロパティ `public int Id { get; }` → コンストラクタ内での初期化、`public int Id { get; private set; }`
  - 式形式メンバー `public int Foo() => 1;` → ブロック本体 `public int Foo() { return 1; }`
  - インライン `out` 変数宣言 `int.TryParse(s, out int v)` → 事前宣言 `int v; int.TryParse(s, out v)`
  - `using static` / タプル `(int a, int b)` / パターンマッチング → 従来のクラス・構造体・型キャストを使用

## 2.5 文字コード・改行コードの必須ルール（Windows標準環境対策）

- **`Start.cmd`（`.cmd` / `.bat`）**:
  - **純粋な ASCII 文字のみ + `CRLF` 改行（BOMなし）** で記述すること。`cmd.exe`（CP932環境）で UTF-8 日本語や `LF` 改行が混在すると、行シーク位置ズレ（`%~dp0` の先頭欠け等）や文字化けエラーが発生するため、非ASCII文字を一切含めない。
- **`*.ps1` および `*.cs`（日本語文字列を含む全スクリプト・C#ソース）**:
  - **UTF-8（BOM付き: `EF BB BF`）+ `CRLF` 改行** で保存すること。Windows PowerShell 5.1 および `Add-Type`（`csc.exe`）は BOM なし UTF-8 を Shift-JIS（CP932）として誤読し、日本語UIラベルの文字化けや構文エラーを引き起こすため、新規作成・編集時は必ず UTF-8 BOM + CRLF を維持する。

## 3. ディレクトリ構成と責務

- `Start.cmd` : Windows PowerShell 5.1 (`-NoProfile -STA`) で `Main.ps1` を起動するエントリバッチ
- `Main.ps1` : 環境検査、`src/` 配下の C# ソース読み込み・`Add-Type` コンパイル、GUI起動
- `src/` : 本体 C# ソース（`DeviceManager`, `AudioCapture`, `AudioRecorder`, `AudioConverter`, `SessionController`, `ITranscriber`, `NullTranscriber`, `TranscriptStore`, `MainWindow`, `Settings`, `Diagnostics` 等）
- `plugins/WindowsSpeech/` : `System.Speech.Recognition` によるローカル認識実装
- `plugins/Whisper/` : 将来のローカル Whisper 外部プロセス連携アダプター（Phase 4）
- `tests/` : 標準 PowerShell / C# による単体・結合検証スクリプト
- `docs/` : 開発仕様書、Phase別検証レポート、変更履歴（`CHANGELOG.md`）

## 4. 開発プロセス

- モジュール単位で段階的に実装し（Phase 0 → Phase 1 → Phase 2 ...）、無関係な大規模リファクタリングを避ける。
- 「コンパイル成功」と「実機での録音・再生・認識成功」を混同せず、各 Phase の検証結果・既知の制約・未検証事項を `docs/` に記録する。
