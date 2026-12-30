# PrintQueueCleaner · 清理打印队列

Windows 打印机报错，点了“取消”却一直卡在“正在删除”？在 **强制取消** 中勾选自己的异常任务，核对后尝试取消。已发送或打印完成的任务仍留在队列里，可以用 **普通清理** 移除保留记录。

**[下载 Windows x64 单文件版](https://github.com/kergee/PrintQueueCleaner/releases/latest/download/PrintQueueCleaner.exe)**　·　[使用说明](docs/usage.md)　·　[版本说明及 SHA-256 校验值](https://github.com/kergee/PrintQueueCleaner/releases/latest)

在 64 位 Windows 上双击 `PrintQueueCleaner.exe` 即可。工具本身免安装，不常驻，不重启打印服务，不清空系统缓存目录。操作受当前用户权限限制。

### v1.1.1 新增 .NET Framework 下载引导

如果能直接看到打印队列，就可以开始使用。若提示未检测到可用的 .NET Framework，点 **打开微软下载页**，选择 [下载 .NET Framework 4.8 运行时](https://dotnet.microsoft.com/zh-cn/download/dotnet-framework/net48)。安装完成后重新打开工具。

浏览器无法启动时，可按 Ctrl+C 复制提示，再从中取出网址。点 **退出** 可直接关闭，工具不会自动安装组件。旧版用户关闭程序后，用新版 EXE 替换原文件即可。

## 点了取消，任务还挂在队列里

1. 点击 **强制取消**。程序重新读取已安装和已连接的打印队列，默认不勾选任何任务。
2. 只勾选你确定要放弃的作业，点 **核对所选**。请看清打印机、文档、提交时间和任务编号。点 **返回修改** 可调整选择。
3. 点 **确认强制取消** 后才发送命令。查看逐台复查结果。若报告权限不足或仍在队列中，请检查打印机或联系管理员。

<img src="docs/force.png" width="592" alt="模拟勾选 HP 和佳能的异常任务，状态分别为 0x2005 和 0x2016">

*模拟界面。图中已手动勾选两条任务。任务一旦取消，若需重打，请重新提交原文件。*

**若机器仍在出纸，请在设备面板上取消。** 清除队列无法撤回设备已接收的数据。强制取消不会绕过打印服务器权限，也不能保证中止每个驱动正在处理的作业。

## 两个模式如何判断

| 本人的作业状态示例 | 普通清理 | 强制取消 |
| --- | --- | --- |
| `0x3000` 已发送、保留 | 可清理 | 不列出 |
| `0x2004` 正在删除、保留 | 可清理 | 可勾选 |
| `0x2005` 暂停、正在删除、保留 | 跳过 | 可勾选 |
| `0x2016` 错误、正在删除、打印中、保留 | 跳过 | 可勾选 |
| `0x0002` 错误，未保留 | 跳过 | 可勾选 |
| `0x0010` 仅打印中 | 跳过 | 不列出 |

普通清理只处理已发送、已打印或正在删除且仍被保留的记录。遇到错误、暂停、活动标志或驱动额外报告的状态文字时会跳过。“全部清理”仅作用于当前预览列出的保留记录。

强制取消要求至少有一个明确标志，包括错误、暂停、脱机、缺纸、阻塞、需要人工处理或正在删除。此时“打印中”可能同时存在。只有驱动文字、缺少可识别状态、正在重启或有未知状态位的作业不会列出。两个模式都要求当前用户名匹配、编号与提交时间有效。

<details><summary>查看普通清理的模拟界面</summary>

<img src="docs/preview.png" width="592" alt="普通模式的单台清理和全部清理">

</details>

## 实现细节

- [Launcher.cpp](Launcher.cpp) 在 WPF 启动前检查 [.NET Framework 的 Release 值](https://learn.microsoft.com/zh-cn/dotnet/framework/install/how-to-determine-which-versions-are-installed)。注册表项缺失或数值低于 378389（4.5）时提示安装 4.8。如果无权读取注册表，程序仍会尝试启动。[Framework.cpp](Framework.cpp) 在同一进程运行内嵌的 WPF 程序，无需解压。运行时启动失败时也会显示安装或修复提示。
- [Queue.cs](Queue.cs) 使用 P/Invoke 调用 `winspool.drv`。用 `EnumPrintersW` 发现队列，`EnumJobsW` 读取每条作业。对 UNC 共享队列用 `OpenPrinter2W` 绕过本地缓存。
- [Printers.cs](Printers.cs) 并行读取打印机。预览每台最多等待 5 秒，超时的后台读取不会转为写操作。[App.cs](App.cs) 与 [Window.xaml](Window.xaml) 管理选择和确认，刷新会清空勾选。
- 每次发命令前重新核对队列名、作业编号、提交时间、来源计算机、所有者和文档名。任务已换、已恢复到正常打印或不再符合该模式条件时，停止对它的后续操作。
- 强制取消遇到“正在删除且保留”时，先用 `SetJob` 解除保留（9），等待约 500 毫秒后复查。原作业仍存在且仍符合异常条件，才请求删除（5）。其他异常先请求删除。若复查时仍卡在“正在删除且保留”，符合条件时最多补一轮。最后按队列中的实际记录报告结果。
- 不读取文档正文，不保存打印历史。操作仅针对指定作业，不使用全队列清空命令。

## 构建与验证

构建需要 Windows x64、.NET Framework 4.8、Visual Studio 2022 或其生成工具（MSVC x64、Windows SDK、.NET Framework 4.8 SDK）。从仓库根目录打开 PowerShell，运行以下命令。

```powershell
.\Build.ps1 -Test
```

只需分发 `bin\PrintQueueCleaner.exe`。不带 `-Test` 时只构建应用。[LauncherChecks.cpp](LauncherChecks.cpp) 使用实际下载对话框，模拟框架缺失、版本过低、运行时启动失败、打开下载页和浏览器不可用，不改注册表，不打开浏览器。打印测试使用内存队列，无需提交打印任务。[ForceChecks.cs](ForceChecks.cs) 包含两组历史状态的模拟，[Checks.cs](Checks.cs) 覆盖普通模式和窗口交互。

| 模拟场景 | 预设队列响应及核验结果 |
| --- | --- |
| HP，7 条 `0x2005` | 7 次解除保留后均离队，没有重复删除 |
| 佳能，1 条 `0x2016` | 解除保留后变为 `0x0016`，重新核对后删除，剩余 0 条 |
| 已恢复、同号替换、拒绝访问、持续卡住 | 停止误操作或报告未完成，未将仍在队列中的任务算作成功 |

v1.1.1 通过了 5 项启动检查和 56 项队列与界面检查。在已安装 .NET Framework 4.8.1 的 Windows 11 x64 上，实测读取 5 个队列、切换模式、刷新和退出，打印任务未变。缺少运行时和打印机故障均通过模拟验证，尚未在缺少框架的电脑、故障打印机或远程打印服务器上复测。

接口说明见 Microsoft Learn 的 [JOB_INFO_1](https://learn.microsoft.com/en-us/windows/win32/printdocs/job-info-1)、[SetJob](https://learn.microsoft.com/en-us/windows/win32/printdocs/setjob)、[EnumPrinters](https://learn.microsoft.com/en-us/windows/win32/printdocs/enumprinters) 和 [OpenPrinter](https://learn.microsoft.com/en-us/windows/win32/printdocs/openprinter)。
