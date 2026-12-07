# Scriptora Pony Alpha 发布手册

## 首次启用

1. 在 GitHub 打开 Settings → Developer settings → Personal access tokens → Fine-grained tokens，创建一个只选择 **DimoYuudachi/Scriptora-Pony-Releases** 的令牌。Repository permissions 只给 **Contents: Read and write**。给令牌设置到期时间。
2. 到 **私有源码仓库 Scriptora-Pony** 的 Settings → Secrets and variables → Actions → Secrets → New repository secret，添加 **RELEASES_REPO_TOKEN**。将上一步的令牌值直接粘到 GitHub。也可以在已经登录 GitHub CLI 的终端执行：

   ```powershell
   gh secret set RELEASES_REPO_TOKEN --repo DimoYuudachi/Scriptora-Pony
   ```

3. 在同一页的 Variables 中添加 **ENABLE_RELEASE_AUTOMATION**，值设为 **true**。可以在两个令牌和仓库设置都准备好后再打开此开关。
4. Release Please 默认使用自动生成的 GITHUB_TOKEN。到私有仓库 Settings → Actions → General → Workflow permissions，开启 **Allow GitHub Actions to create and approve pull requests** 后保存。GitHub 不会为 GITHUB_TOKEN 自动创建的 PR 触发另一次 CI。即使没有 PR CI，合并后的 main 仍必须通过完整验证后才能创建私有 Tag 或发布安装包。
5. 如果需要自动创建的 Release PR 也触发 CI，或者仓库不允许 GITHUB_TOKEN 创建 PR，另外创建一个仅限 **私有源码仓库** 的 fine-grained token，授予 **Contents、Pull requests、Issues: Read and write**，将它保存为私有仓库 Secret **RELEASE_PLEASE_TOKEN**。公开发布令牌只用于公开仓库。
6. 进入私有仓库 Actions → **CI and alpha release** → Run workflow，选择 **main**，首次运行将 retry_tag 留空。检查 Release Please 的 PR，确认版本及 CHANGELOG 后合并。

## 日常发布

- 使用 Conventional Commits，例如 `fix: handle invalid connection profile` 或 `feat: add a document template`。Release Please 管理 Alpha SemVer、`version.txt`、程序集的 `Brand.props`、manifest、CHANGELOG 及私有 Tag。首次引导目标为 `0.1.0-alpha`，之后按提交推进。
- PR 和 main 每次运行都会审计 NuGet、编译 Release、执行 .NET 和 WPF 测试、生成 Windows x64 自包含安装包、验证校验值，并在临时安装目录验证 Velopack 全量更新保留用户数据。任意步骤失败都会阻断后续发布。
- Release Please 合并后，当前工作流校验被标记的源码提交与测试通过的提交一致。公开仓库先生成 Draft，只上传免安装 ZIP、完整更新包、Alpha feed、SHA-256 和第三方声明。通过资产清单验证后才公开为 Pre-release。公开 Tag 指向公开仓库的文档提交。
- 如果私有 Tag 已生成，公开发布因凭据或网络失败，在 Actions 手动运行 **main** 并填写对应的 `retry_tag`，例如 `v0.1.0-alpha`。重试会重新检出该私有 Tag 并执行完整测试，公开已发布版本不会被覆盖。公开 Draft 可以重试上传。
- 当前产物没有 Authenticode 签名。Windows 可能显示未知发布者或 SmartScreen 提示。只有另行提供可信签名配置后才可对发行版签名。

## 本地验证

如需提供源码 ZIP，从已审查的提交打包，避免将工作目录中的本地数据、Git 元数据和缓存带入压缩包。

```powershell
git archive --format=zip --output=artifacts/source.zip HEAD
```

从私有仓库根目录使用 PowerShell 7：

```powershell
dotnet restore OjtAssistant.slnx
dotnet build OjtAssistant.slnx -c Release --no-restore
dotnet test OjtAssistant.Tests -c Release --no-build --no-restore
./tools/RunDesktopChecks.ps1 -Configuration Release
./tools/New-ReleasePackage.ps1 -OutputDirectory artifacts/local-alpha
```

最终公开文件位于 `artifacts/local-alpha/release`。许可证声明来自已解析的 NuGet 包、Windows 运行时包及资产许可证。安装升级测试仅在一次性 GitHub 托管 Windows runner 上运行。

安装版会使用公开仓库的 Alpha feed。更新在后台下载，由 Velopack 在下次启动时应用。连接配置、外观和用户记忆继续使用原有的 `%LocalAppData%\OjtAssistant`，应用安装与替换位于独立目录。

用户下载免安装 ZIP，解压后打开内层 Scriptora Pony 文件夹中的 Scriptora Pony.exe，便携版需手动下载新版。设置和记忆仍保存在原有本地目录。ZIP 中的程序未签名，Windows 仍可能显示 SmartScreen 提示。
