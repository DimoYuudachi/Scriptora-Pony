# Scriptora Pony

Scriptora Pony は、Excel の内容をもとに文書の下書きを作成する Windows 向け AI アシスタントです。現在の開発バージョンは `Brand.props` で管理しています。

## 開発

Windows と .NET 10 SDK が必要です。

```powershell
dotnet restore OjtAssistant.slnx
dotnet build OjtAssistant.slnx -c Release --no-restore
dotnet test OjtAssistant.Tests -c Release --no-build --no-restore
./tools/RunDesktopChecks.ps1
```

デスクトップの起動プロジェクトは `OjtAssistant.Desktop` です。テスト用 Excel は合成データです。接続情報、作業ファイル、ユーザーの記憶はリポジトリに追加しないでください。

配布と利用時のフィードバックは [Scriptora Pony Releases](https://github.com/DimoYuudachi/Scriptora-Pony-Releases) を利用してください。

## リリース

CI/CD とリポジトリ設定の手順は [リリース手順](docs/releasing.md) を参照してください。
