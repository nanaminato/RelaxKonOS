<div align="center">

# RelaxKonOS

**あなたのサーバーを、ひとつのデスクトップに · クラウドネイティブ・デスクトップ環境**

[![Avalonia](https://img.shields.io/badge/Avalonia-12.1.4-blue)](https://avaloniaui.net/)
[![dotnet](https://img.shields.io/badge/.NET-10.0-purple)](https://dotnet.microsoft.com/)
[![ASP.NET Core](https://img.shields.io/badge/ASP.NET%20Core-10.0-green)](https://dotnet.microsoft.com/)
[![License: 0BSD](https://img.shields.io/badge/License-0BSD-blue)](./LICENSE)

[中文](./README.md) · [English](./README.en.md)

ウェブサイト <https://relaxkon.com> · ドキュメント <https://relaxkon.com/docs> · ダウンロード <https://relaxkon.com/downloads> · リポジトリ <https://github.com/nanaminato/RelaxKonOS>

</div>

---

## ✨ プロジェクト紹介

**RelaxKonOS** は、クロスプラットフォームのクラウドネイティブなデスクトップ環境です。サーバーをそのまま一台のデスクトップとして扱います。デスクトップクライアント（Avalonia）と Android クライアント（Kotlin + Compose）が画面を端末上で描画し、サーバー（ASP.NET Core、Linux / Windows で稼働）がアカウント・ストレージ・同期・リモート実行を提供します。両者が交換するのはシステムやアプリの状態と利用者の操作で、画面のピクセルは転送しません。

### 何のためにあるのか

- **接続より長く生きるワークロード** — ターミナルセッション、保護されたプロセス、リモートサービスはサーバー上で動き続けるため、回線が切れてもセッションが失われません。
- **複数デバイスで1つのワークスペース** — ワークステーション、ノートPC、サーバーコンソール、スマートフォンが見るのは、それぞれのローカル状態ではなく同じ Workspace です。
- **サーバー運用を1つのクライアントに集約** — Docker、ファイアウォール、証明書、Webサーバー、Git、FRPトンネル、プロキシ管理が同じシェルに入り、ホストOSのアカウントと権限をそのまま使います。
- **拡張できるアプリケーション** — インターフェースを1つ実装するだけで、内蔵アプリと同じウィンドウ管理・ライフサイクル・ケイパビリティAPIが得られます。

### 対象となるユーザー

| あなたは | 推奨する始め方 |
| --- | --- |
| Windows 10/11 の個人ユーザー | クライアントのログイン画面で**この PC を管理**を選び、**個人モード**でサーバーを導入します。現在のアカウントが RelaxKonOS の管理者になり、本機を認可したうえで他のデバイスとペアリングできます。詳しくは[個人PC向けガイド](./deployment/WindowsPersonalComputer.md)（中国語）を参照してください |
| 個人ユーザー / セルフホスト志向の方 | 既存の一般 Linux アカウントで**ユーザーモード**のサーバーを導入（**sudo 不要**）。クライアントは手元の PC で動かします |
| 運用担当 / システム管理者 | **システムモード**で Server、Guardian Agent、特権ヘルパーをシステムサービスとして登録し、マルチユーザーの本番環境を構築 |
| Android スマートフォン / タブレットのユーザー | [Android クライアント](https://relaxkon.com/docs/ja-JP/latest/getting-started/android)を導入し、既存のサーバーに接続してファイル、転送、Docker、サイト、トンネルを操作します。詳細は [Android ドキュメント](./Client/RelaxKonOS.Client.Android/docs/README.md) を参照してください |
| アプリケーション開発者 | **開発者モード**と `DevCli` で独自アプリを `.roapp` としてパッケージし、同じデスクトップに組み込みます |
| まず試したいだけ | [ダウンロードページ](https://relaxkon.com/downloads)から公開済みのクライアント／サーバー ZIP を取得するか、[ソースから実行](#ソースから実行開発者) |

> どれを選ぶか迷ったら、まず[「実行モードの選択」](#実行モードの選択)をお読みください。4つの方式は役割が異なります。一般ユーザーは管理者向け・開発者向けの手順を流用しないでください。

### 主な特徴

- 🖥️ **デスクトップとモバイルの2クライアント** — デスクトップは Avalonia ベースで Windows 11 スタイルの画面、モバイルは Kotlin + Jetpack Compose のネイティブ実装で、スマートフォンとタブレットに合わせてレイアウトを切り替えます
- 🌐 **クラウドネイティブアーキテクチャ** — Client/Server分離。サーバーは Linux、Windows 10/11、Windows Server で稼働し、クライアントと同じ個人PCに同居できます
- 🔐 **ホストOSアイデンティティ統合** — ホストシステムのユーザーと権限体系を活用（Windows LogonUser / Linux PAM）
- 🪟 **ウィンドウとアプリケーションモデル** — ウィンドウの完全なライフサイクル（作成、移動、リサイズ、最小化/最大化、Z-Order、モーダルダイアログ）。アプリは `IRemoteApplication` 経由で同じ管理を利用します
- 🔌 **SignalRリアルタイムチャネル** — ターミナル PTY、ガーディアンログ、パフォーマンス指標を購読中にプッシュし、構成の変化も即座に反映します
- 🛠️ **ホスト運用スイート** — Docker と Compose、プロセスガーディアン、UFW ファイアウォール、ACME 証明書、Nginx サイト、Git、FRP トンネル、Mihomo／Squid／sing-box プロキシ、SMB ファイルサービス
- 🧱 **設定と環境設定のセンター** — schema 制約の desired/applied レジストリ、Workspace 設定の同期、ミラーソース管理、ユーザー／アプリ単位で隔離されたプライベート KV
- 🌍 **多言語と拡張性** — 中国語・英語・日本語の言語パックを内蔵。`DevCli` が `.roapp` のパッケージ化、インストール、監視リロードを担当します

---

## 🏗️ アーキテクチャ概要

```
Client（デスクトップ Avalonia · Android Kotlin/Compose）
  ├─ 公式アプリ            Applications/*（30 アプリプロジェクト）· Client シェルと共通UI
  ├─ ランタイム / SDK      IRemoteApplication · AppContext · ケイパビリティとプライベート KV
  ├─ ウィンドウ管理        RemoteWindow · ライフサイクル · Z-Order · モーダルダイアログ
  └─ Protocol（DTO）       ルート · Hub 契約 · 各ドメインモジュールの Contracts
        │  HTTP REST + SignalR（状態と操作を転送し、画面ピクセルは送らない）
        ▼
Server（ASP.NET Core · Linux / Windows）
  ├─ Core ホスト           Auth · Workspace · Session · Device · Storage · Files · Registry
  ├─ プロセス内公式モジュール ServerModules/*（Docker · Firewall · Git · Proxy · WebServer · Terminal …）
  ├─ 独立モジュールホスト   RelaxKonOS.ServerModuleHost（v2 隔離モジュール + 特権 Broker）
  ├─ ステートレスとネイティブ ObservationScope · 条件付き書き込み · 独立復旧ログ · 5軸アンインストール
  └─ 永続化                業務DB EF Core + SQLite · HostGlobal マイグレーション
        │
        ▼
Guardian Agent / Privileged Helper（独立プロセス · ネイティブサービス · 制限付き特権操作）
```

---

## 🛠️ 技術スタック

| コンポーネント | 技術 | バージョン |
|---------------|------|-----------|
| デスクトップUI | [Avalonia UI](https://avaloniaui.net/) | 12.1.4 |
| デスクトップMVVM | CommunityToolkit.Mvvm | 8.4.2 |
| モバイルクライアント | Kotlin + Jetpack Compose (Material 3) | compileSdk 36 · minSdk 29 |
| フレームワーク | .NET | 10.0 |
| サーバー | ASP.NET Core | 10.0 |
| リアルタイム通信 | SignalR | 10.0 |
| 認証 | JWT Bearer | — |
| パーシステンス | EF Core + SQLite | 10.0 |
| ターミナルコントロール | RoyalTerminal (Avalonia + PTY) | 0.6.3 |
| ブラウザ | Avalonia.Controls.WebView | 12.1.0 |
| ファイルマネージャUI | Jaya File Manager (BSD-3ライセンス) | — |
| ビデオ再生 | LibVLCSharp.Avalonia | 3.10.1 |

---

## 📁 プロジェクト構造

```
RelaxKonOS/
├── Client/
│   ├── RelaxKonOS.Client/          # デスクトップシェル、共通サービス、言語リソースと主要ビュー
│   ├── RelaxKonOS.Client.Desktop/  # デスクトップのエントリーポイント（WinExe / クロスプラットフォーム起動）
│   └── RelaxKonOS.Client.Android/  # Androidクライアント（Kotlin + Compose、独自の docs/ を含む）
├── Applications/                   # 30 の公式デスクトップアプリプロジェクト（Explorer · Terminal · Docker · Databases · Proxy · WebServers · Tailscale · Settings 等）
├── Framework/
│   ├── RelaxKonOS.Core/            # プラットフォーム非依存プリミティブ（幾何、ウィンドウ、アプリモデル）
│   ├── RelaxKonOS.UI/              # Avalonia共有テーマとスタイル
│   ├── RelaxKonOS.UI.SshFiles/     # SSHファイル管理の共有UIコンポーネント
│   ├── RelaxKonOS.Shell/           # デスクトップシェルの組み立て
│   ├── RelaxKonOS.WindowManager/   # ウィンドウマネージャ + RemoteWindowコントロール
│   ├── RelaxKonOS.App.SDK/         # アプリ開発API（AppContext / IRemoteApplication）
│   ├── RelaxKonOS.Settings.Contracts/ # 設定センターの共有契約
│   └── RelaxKonOS.Runtime/         # アプリランタイム（ApplicationManager）
├── Shared/
│   ├── RelaxKonOS.Protocol/        # コア通信契約（DTO / ルート / Hubインターフェース）
│   ├── RelaxKonOS.ServerModule.*.Contracts/ # 各サーバードメインモジュールの共有契約
│   ├── RelaxKonOS.ModuleHost.*/    # 独立 ModuleHost のプロトコルと SDK
│   ├── RelaxKonOS.ManagedRuntimes/ # 管理ランタイムのモデルとコミット証跡
│   └── RelaxKonOS.Deployment/      # デプロイ・パッケージング・共通ユーティリティ契約
├── RelaxKonOS.Server/              # サーバー Core ホスト（ASP.NET Core）
├── ServerModules/                  # サーバー機能モジュール（Docker · Firewall · Database · Proxy · WebServer · Terminal · CloudStorage 等）
├── RelaxKonOS.ServerModuleHost/    # v2 独立サーバーモジュールホストプロセス
├── RelaxKonOS.Guardian.Agent/      # プロセスガーディアン独立プロセス（ネイティブサービス管理）
├── RelaxKonOS.PrivilegedHelper/    # クロスプラットフォーム特権操作ヘルパー（Windowsサービス / Linuxデーモン）
├── Tests/                          # 分野別の単体テスト、サーバー総合検証、デプロイ受け入れスクリプト
├── Tools/                          # DevCli、verify.ps1、多言語検証、アイコンスライスなどのスクリプト
├── examples/                       # サンプルアプリ（VideoPlayer / ServerMonitor / HelpCenter）
├── deployment/                     # デプロイエンジン、導入/削除スクリプトとクライアント配布ドキュメント
├── docs/                           # 詳細設計ドキュメント（docs/README.md を参照）
├── Directory.Packages.props        # 中央パッケージ管理
└── RelaxKonOS.sln                  # ソリューションファイル
```

---

## 🧩 内蔵アプリケーション

ステータス凡例：✅ **利用可能**（日常的に使える）· 🧪 **MVP**（主要な流れは動作し、境界と受け入れは継続中）· 🚧 **進行中**（カバー範囲が未完成）。

| アプリケーション | 説明 | ステータス |
|-----------------|------|-----------|
| **Welcome** | ウェルカムオンボーディングページ、RuntimeとWindowManagerの検証 | ✅ 利用可能 |
| **Notepad** | テキストファイル編集（UTF-8/GBK/Shift-JIS などのマルチエンコーディング） | ✅ 利用可能 |
| **Code Editor** | コードファイル編集（シンタックスハイライト、マルチエンコーディング対応） | ✅ 利用可能 |
| **Image Viewer** | 画像ファイル閲覧（ズームとスクロール） | ✅ 利用可能 |
| **Settings** | 設定センター（8カテゴリ：システム/アカウントセキュリティ/ネットワーク/個人設定/アプリ/時刻と言語/アクセシビリティ/開発者。全ページ検索つき） | ✅ 利用可能 |
| **Server Center** | サーバーセンター：SSHとホスト鍵の確認、事前チェック、インストール、更新、修復、ロールバック、アンインストール | ✅ 利用可能 |
| **Component Center** | ホストコンポーネントの依存関係、インストール状態、バージョンと配布元を確認。対応済みコンポーネントのインストール、更新、削除と操作復旧を集約 | 🚧 コンポーネント別に対応中 |
| **Tailscale** | リモートホストのアカウント・端末詳細、自動更新される接続状態、ブラウザー認証、すべての優先設定（DNS・ルート・受信接続・出口ノード・無人実行・自動更新）、接続・切断、ログアウトと操作復旧。インストール管理はコンポーネントセンターに集約 | 🧪 MVP（Linux 実機検証あり、Windows 実機検証は未完了） |
| **Terminal** | リモートターミナル（SignalR + PTY永続セッション、VTエンジンは Auto/Managed/Native から選択） | ✅ 利用可能 |
| **Explorer** | ホスト OS の権限でリモートファイルを管理します。クラウドストレージモジュールが有効でアクセス権がある場合、デスクトップ版でクラウドストレージの参照、ファイルとフォルダーの転送、操作センターでの進捗確認ができます。[Explorer ガイド](./docs/applications/RelaxKonOS.Explorer.md) | ✅ 利用可能 |
| **SSH Files** | 独立した SSH/SFTP 接続でリモートファイルを直接参照・転送 | ✅ 利用可能 |
| **サーバーモジュール** | デスクトップ版のコンポーネントセンターにあるモジュールストアで、接続先サーバーが受け入れるリリースを検索し、インストール計画を確認して実行できます。[サーバーモジュールのライフサイクル](./Client/RelaxKonOS.Client/Apps/ComponentCenter/ServerModules.Lifecycle.md) | サーバーの構成による |
| **Browser** | 内蔵ブラウザ（ブックマーク/履歴、ホームページ & リンク開く位置の永続化） | ✅ 利用可能 |
| **Port Forwarding** | ローカルSSH loopbackトンネル管理（Clientのみ、Serverと同期しない） | ✅ 利用可能 |
| **Task Manager** | リモートタスクマネージャ（パフォーマンスページ: 購読中のみ SignalR 1Hzプッシュ + 60s履歴; プロセスページ: オンデマンド低頻度サンプリング） | ✅ 利用可能 |
| **Docker Manager** | リモートDocker Engine管理（コンテナ/イメージ/Stack/ネットワーク/ボリューム + Composeオーケストレーション） | ✅ 利用可能 |
| **Database Manager** | PostgreSQL / MySQL ネイティブインスタンス観測、認可カタログ参照、バックアップ演習、メジャーアップグレードとオフライン暗号化移行 | 🧪 MVP |
| **App Installer** | アプリパッケージ（`.roapp`）のインストールと管理 | ✅ 利用可能 |
| **Firewall** | Linux UFW および Windows ファイアウォールの状態、デフォルトポリシーと審査付きルール管理 | ✅ 利用可能 |
| **Process Guardian** | 保護ワークロード、IPC、永続化; SignalR `/hubs/guardian-logs` ログブロードキャスト | 🚧 進行中 |
| **Application Deployments** | コンテナアプリのデプロイ：ウィザード、定義編集、ログ、バージョンとロールバック、テンプレート | 🧪 MVP |
| **Registry** | 設定レジストリ（キー/値ブラウズ、desired/applied状態機械、サーバー側永続化） | 🧪 MVP |
| **Certificate Manager** | ACME証明書申請、更新、Kestrelデプロイ、失効 & 削除、自己署名証明書 | 🧪 MVP |
| **Web Server Manager** | Nginxインスタンス/サイト/設定スナップショット/操作ログ + 監査（ホストレベル HostGlobal永続化） | 🧪 MVP |
| **Git Client** | リモートGitリポジトリ登録、ブランチ、コミット、プル衝突解決、プッシュ、履歴ログ | 🧪 MVP |
| **Tunnel Manager** | FRP NATトラバーサル（Server Profile/Definition/Secrets/Audit、サーバー側永続化） | 🧪 MVP |
| **Proxy Manager** | プロキシマネージャー（Mihomoランタイムのインストール/起動/停止/アップグレード、TUNモード、サブスクリプションとプロファイル、システムプロキシ、トラフィック/接続モニタリング、ネットワークセーフティと緊急復旧） | 🧪 MVP |
| **Squid Gateway** | Squid HTTPプロキシゲートウェイ（APTインストール、リスナーとACL、HTTP parent、検証付き公開、サービス制御） | 🧪 MVP |
| **Proxy Server** | 内蔵プロキシサーバー（sing-boxランタイム、インバウンドと資格情報、接続エクスポートとサブスクリプション、公開とロールバック） | 🧪 MVP |
| **File Services (SMB)** | SMBファイルサービス（インストール、共有、権限と資格情報、結果の確認） | 🧪 MVP |
| **Event Alerts** | イベントとアラートのセンター：サーバー側のイベント台帳とアラート投影、デスクトップは概要とアラート一覧を表示 | 🚧 進行中 |
| **Text Encoding Dialog** | テキストエンコーディングダイアログ（Notepad / Code Editor 共通、独立アプリではない） | ✅ 利用可能 |

---

## 🚀 クイックスタート

### 実行モードの選択

サーバーにはインストール時に選ぶ3つの実行モードがあり、開発者向けのモードが別にあります。選び方を誤ると権限不足になるか、逆に権限が過剰になります。

| モード | 向いている場面 | 必要な権限 | サービスの形態 |
| --- | --- | --- | --- |
| **個人モード** | 自分専用の Windows 10/11 PC | インストールと保守のときだけ UAC | 現在のユーザーのサインインで起動し、サインアウトで停止。SSH 不要 |
| **システムモード** | マルチユーザーホスト、Windows Server | root／sudo または昇格済み管理者 | Server、Guardian Agent、特権ヘルパーをシステムサービスとして登録 |
| **ユーザーモード** | 既存の一般 Linux アカウントを変えたくない場合 | 一般アカウント、**sudo 不要** | ユーザー単位のプロセス。既定はループバックのみ待ち受け、SSH トンネルも可 |
| **開発者モード** | 独自の `.roapp` アプリを書く場合 | サインイン中のセッションに従う | サーバーのインストールは伴わない。下の「開発と拡張」を参照 |

### サーバーのインストール

1. [ダウンロード](https://relaxkon.com/downloads)から対応するクライアントを取得し、**サーバーセンター**を開きます。Windows 10/11 の本機なら、ログイン画面で**この PC を管理**を選ぶこともできます。
2. 対象の SSH アドレス、ポート、アカウントを追加し、ホスト鍵を確認して事前チェックを実行します。
3. 公式安定版、ローカル ZIP、サーバー上の ZIP、カスタム HTTPS ダウンロードを選びます。システムモードとユーザーモードは対象 OS・アーキテクチャの `*-server.zip` を共用し、インストール時にモードを選択します。
4. システムモードまたはユーザーモードを選びます（Windows 10/11 の本機では個人モードも選べます）。システムモードは root／sudo または昇格済み管理者が必要で、Linux ユーザーモードは通常のアカウントで sudo 不要です。
5. ポート、プログラムとデータのディレクトリ、ネットワーク、TLS、ファイルアクセスを設定します。Linux システムモードでは管理者と root の範囲、Docker の許可、対応一覧外のシステムを設定できます。ユーザーモードはデータ、設定、状態、キャッシュのルートを設定できます。
6. 確認して実行し、最終結果と正常性チェックを待ってログインに戻ります。

### 更新と保守

インストール後の保守はすべて**サーバーセンター**から行います。クライアントとサーバーは別々に更新され、クライアントを更新してもサーバーは更新されません。

| 目的 | 選ぶ操作 | 注意点 |
| --- | --- | --- |
| 新しいサーバーパッケージに移行 | 更新／アップグレード | 元のディレクトリと設定を引き継ぎ、通常の更新では TLS の同一性を保ちます |
| 現在のインストールやコンポーネントを修復 | 修復 | 新しいバージョンの選択とは異なります。通常の修復はデータと既存の証明書を保持します |
| 記録された直前のバージョンに戻す | ロールバック | 復元するのはプログラムのみで、データやデータベース構造は戻しません |
| サーバーを削除 | アンインストール（既定でデータを保持） | 管理データの完全削除には別途の確認が必要です |

保守の前にバックアップを取り、使える SSH または本機の管理経路を確保してください。サービスの再起動中にクライアントが切断されても操作の失敗とは限りません。再接続して結果、バージョン、正常性を確認します。詳しい手順は[インストール](https://relaxkon.com/docs/ja-JP/latest/getting-started/installation)、[更新・アンインストール・保守](https://relaxkon.com/docs/ja-JP/latest/apps/server-maintenance)、[ユーザーモード](https://relaxkon.com/docs/ja-JP/latest/getting-started/user-mode)を参照してください。

保守担当者向けのデプロイエンジン、引数の対応、パッケージ作成、手動診断は [`deployment/README.md`](./deployment/README.md)、クライアント配布は [`deployment/ClientDistribution.md`](./deployment/ClientDistribution.md) を参照してください。

### ソースから実行（開発者）

#### 前提条件

- **.NET 10 SDK**（10.0.100 以降の 10.x 安定版。[global.json](./global.json) を参照）
- **OS**: Windows 10/11、Windows Server 2016+、Ubuntu 20.04+
- （任意）Visual Studio 2022+ または JetBrains Rider

リポジトリのルートで `pwsh -File Tools/verify.ps1 -BuildSolution` を実行すると、ソリューションをビルドして既定のテストスイートを実行できます。`pwsh -File Tools/verify.ps1 -List` でスイートの一覧を表示できます。

#### 1. リポジトリのクローン

```bash
git clone https://github.com/nanaminato/RelaxKonOS.git
cd RelaxKonOS
```

#### 2. サーバーの起動

```bash
cd RelaxKonOS.Server

# 開発モードで実行（デフォルト: http://localhost:5000）
dotnet run
```

> ⚠️ **本番環境**: `appsettings.json` の `Jwt:Secret` を少なくとも32文字のランダム文字列に変更してください。

#### 3. クライアントの起動

```bash
cd Client/RelaxKonOS.Client.Desktop
dotnet run
```

クライアントにログインダイアログが表示されます。ホストシステムのユーザー名とパスワードを入力してログインしてください。

---

## 🔗 公式リンク

| 用途 | アドレス |
| --- | --- |
| 製品ウェブサイト | <https://relaxkon.com> |
| ドキュメント | <https://relaxkon.com/docs> |
| ダウンロード（安定版インストーラーとチェックサム） | <https://relaxkon.com/downloads> |
| リリースノート | <https://relaxkon.com/releases> |
| ソースリポジトリ | <https://github.com/nanaminato/RelaxKonOS> |
| 不具合報告 / Issue | <https://github.com/nanaminato/RelaxKonOS/issues> |

---

## 📖 ドキュメント

完全なコードマップと分野別の設計ドキュメントは [**docs/README.md**](./docs/README.md) をご覧ください。主な入口は以下の通りです：

| トピック | 入口 |
|---------|------|
| ドキュメント総索引・残課題 | [docs/README.md](./docs/README.md) · [TODO と現在のギャップ](./TODO.md) |
| アーキテクチャ・プロトコル・サーバーモジュール | [アーキテクチャ設計](./docs/architecture/RelaxKonOS.Architecture.md) · [REST / SignalR 契約](./docs/architecture/RelaxKonOS.Protocol.md) · [サーバーモジュール配布とライフサイクル](./docs/architecture/RelaxKonOS.ServerModuleDistribution.Design.md) |
| ステートレス化・管理ランタイム・セキュリティ | [内蔵アプリ無状態化と独立稼働仕様](./docs/platform/RelaxKonOS.StatelessApplications.Design.md) · [管理ランタイム設計](./docs/platform/RelaxKonOS.ManagedRuntimes.Design.md) · [セキュリティ](./docs/platform/RelaxKonOS.Security.md) |
| デスクトップ体験 | [デスクトップドキュメント](./docs/desktop/README.md) · [設定センター](./docs/desktop/RelaxKonOS.Settings.md) · [多言語対応](./docs/desktop/RelaxKonOS.Localization.md) |
| モバイルクライアント（Android） | [Android ドキュメント](./Client/RelaxKonOS.Client.Android/docs/README.md) · [サポート範囲](./Client/RelaxKonOS.Client.Android/docs/design/SupportScope.md) · [ビルドとリリース](./Client/RelaxKonOS.Client.Android/docs/development/android-release.md) |
| デプロイ・配布・開発 | [デプロイガイド](./deployment/README.md) · [開発ガイド](./docs/development/RelaxKonOS.Develop.md) · [開発者モードと `.roapp`](./docs/development/RelaxKonOS.DeveloperMode.md) |

---

## 🔧 開発と拡張

RelaxKonOSでは、`DevCli`ツール経由でRelaxKonOS Shellにインストールできるカスタムアプリケーションパッケージ（`.roapp`）の構築がサポートされています。

### サンプルアプリのビルド、インストール、監視

```bash
# 開発トークンを設定（パラメータで渡すことも可能）
export RELAXKONOS_DEV_TOKEN="<pairing-token>"

# アプリごとの PowerShell スクリプトを使わずにパッケージ化してインストール
dotnet run --project Tools/RelaxKonOS.DevCli -- pack ./examples/VideoPlayer --runtime win-x64 --configuration Release --install

# ソース変更を監視し、自動的に再パッケージ化して更新
dotnet run --project Tools/RelaxKonOS.DevCli -- watch ./examples/VideoPlayer --runtime win-x64 --configuration Debug
```

`pack` はアプリケーションの `artifacts/` ディレクトリに `.roapp` を生成します。純粋なマネージドアプリケーションでは `--runtime` を省略できます。サードパーティ向けのパッケージコマンドは [Developer Mode](./docs/development/RelaxKonOS.DeveloperMode.md) を参照してください。

Windows PowerShell では `$env:RELAXKONOS_DEV_TOKEN = "<pairing-token>"` でトークンを設定します。残りの `dotnet` コマンドは同じです。

### アプリ開発モデル

```csharp
// IRemoteApplicationインターフェースを実装するか、RemoteApplicationBaseを継承
public class MyApp : RemoteApplicationBase
{
    public override string Id => "com.example.myapp";
    public override string DisplayName => "My Application";

    public override void Activate(AppContext context)
    {
        // ウィンドウを作成
        context.ShowWindow("My Window", contentFactory: () => new MyView());
    }
}
```

---

## 🌍 多言語

RelaxKonOSには3つの言語のサポートが内蔵されています：

| 言語 | コード | 言語パックのパス |
|------|--------|----------------|
| 🇨🇳 簡体字中国語 | `zh-CN` | `Client/RelaxKonOS.Client/Localization/zh-CN/` |
| 🇺🇸 英語 | `en-US` | `Client/RelaxKonOS.Client/Localization/en-US/` |
| 🇯🇵 日本語 | `ja-JP` | `Client/RelaxKonOS.Client/Localization/ja-JP/` |

言語パックはJSONキー値構造を使用しています。言語切り替え後、UIはリアルタイムで更新されます。

---

## ⚠️ 第三者通知

このプロジェクトには以下の第三者リソースが使用されています：

- **Jaya File Manager**（BSD 3-Clause License）— ファイルマネージャUI構造をJayaから移植。詳細は [THIRD_PARTY_NOTICES.md](./THIRD_PARTY_NOTICES.md) をご覧ください。
- NuGetパッケージのライセンス情報については、各パッケージのページを参照してください。

---

## 📄 ライセンス

RelaxKonOS 独自のコードとドキュメントには **Zero-Clause BSD (0BSD)** が適用されます。商用を含むあらゆる目的で、有償・無償を問わず使用、複製、変更、配布できます。

詳細は [`LICENSE`](./LICENSE) ファイルを参照してください。第三者コンポーネントのライセンスについては [`THIRD_PARTY_NOTICES.md`](./THIRD_PARTY_NOTICES.md) を参照してください。

---

## 🤝 コントリビューション

ソースコード、Issue、Pull Request はすべて同じリポジトリにあります: <https://github.com/nanaminato/RelaxKonOS>。コントリビューションを歓迎します！以下の手順でお願いします：

1. このリポジトリをフォーク
2. 機能ブランチを作成（`git checkout -b feature/amazing-feature`）
3. 変更をコミット（`git commit -m 'Add: amazing feature'`）
4. ブランチにプッシュ（`git push origin feature/amazing-feature`）
5. Pull Requestを作成

---

<div align="center">

**RelaxKonOS** — デスクトップをデバイスの壁を越えて。状態が体験を定義する。

</div>
