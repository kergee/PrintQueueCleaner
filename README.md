# PrintQueueCleaner · 清理打印队列

Windows 打印机报错，点了“取消”却一直卡在“正在删除”？从 v1.1.0 起，可以在 **强制取消** 中勾选自己的异常作业，核对后逐条尝试取消。平常清理已发送或已打印的保留记录，仍可用 **普通清理**。

**[下载 Windows x64 单文件版](https://github.com/kergee/PrintQueueCleaner/releases/latest/download/PrintQueueCleaner.exe)**　·　[版本说明及 SHA-256 校验值](https://github.com/kergee/PrintQueueCleaner/releases/latest)

建议使用配有 .NET Framework 4.8 或更高版本的 64 位 Windows。运行 `PrintQueueCleaner.exe` 即可。无需安装，不常驻，不重启打印服务，不清空系统缓存目录。程序通过 Windows 打印接口访问队列，操作受当前用户权限限制。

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

- [Queue.cs](Queue.cs) 使用 P/Invoke 调用 `winspool.drv`。用 `EnumPrintersW` 发现队列，`EnumJobsW` 读取每条作业。对 UNC 共享队列用 `OpenPrinter2W` 绕过本地缓存。
- [Printers.cs](Printers.cs) 并行读取打印机。预览每台最多等待 5 秒，超时的后台读取不会转为写操作。[App.cs](App.cs) 与 [Window.xaml](Window.xaml) 管理选择和确认，刷新会清空勾选。
- 每次发命令前重新核对队列名、作业编号、提交时间、来源计算机、所有者和文档名。任务已换、已恢复到正常打印或不再符合该模式条件时，停止对它的后续操作。
- 强制取消遇到“正在删除且保留”时，先用 `SetJob` 解除保留（9），等待约 500 毫秒后复查。原作业仍存在且仍符合异常条件，才请求删除（5）。其他异常先请求删除。若复查时仍卡在“正在删除且保留”，符合条件时最多补一轮。最后按队列中的实际记录报告结果。
- 不读取文档正文，不保存打印历史。操作仅针对指定作业，不使用全队列清空命令。

## 构建与验证

在 Windows x64 上从仓库根目录打开 PowerShell，运行以下命令。

```powershell
.\Build.ps1 -Test
```

输出为 `bin\PrintQueueCleaner.exe`。不带 `-Test` 时只构建应用。测试使用内存队列，无需提交打印任务。[ForceChecks.cs](ForceChecks.cs) 包含两组历史状态的模拟，[Checks.cs](Checks.cs) 覆盖普通模式和窗口交互。

| 模拟场景 | 预设队列响应及核验结果 |
| --- | --- |
| HP，7 条 `0x2005` | 7 次解除保留后均离队，没有重复删除 |
| 佳能，1 条 `0x2016` | 解除保留后变为 `0x0016`，重新核对后删除，剩余 0 条 |
| 已恢复、同号替换、拒绝访问、持续卡住 | 停止误操作或报告未完成，未将仍在队列中的任务算作成功 |

本机 Windows 11 x64 已读到 5 个队列并验证模式切换。上述故障响应由测试代码模拟，未在故障实机或远程服务器上复现。

接口说明见 Microsoft Learn 的 [JOB_INFO_1](https://learn.microsoft.com/en-us/windows/win32/printdocs/job-info-1)、[SetJob](https://learn.microsoft.com/en-us/windows/win32/printdocs/setjob)、[EnumPrinters](https://learn.microsoft.com/en-us/windows/win32/printdocs/enumprinters) 和 [OpenPrinter](https://learn.microsoft.com/en-us/windows/win32/printdocs/openprinter)。
