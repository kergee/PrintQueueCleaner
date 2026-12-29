# PrintQueueCleaner · 清理打印队列

打印机报过错，点了“取消”，任务却一直显示“正在删除”？这个 Windows 小工具会检查队列里是否还有**被系统保留的个人打印作业**，列出可处理的记录，等你确认后逐条清理。

**[下载 Windows x64 单文件版](https://github.com/kergee/PrintQueueCleaner/releases/latest/download/PrintQueueCleaner.exe)**　·　[版本说明和校验值](https://github.com/kergee/PrintQueueCleaner/releases/latest)

适用于 64 位 Windows，建议使用 .NET Framework 4.8 或更高版本。下载后直接运行 `PrintQueueCleaner.exe`。无需安装，不常驻，不重启打印服务，也不清空系统的打印缓存目录。

<img src="docs/preview.png" width="592" alt="两台模拟打印机各有一条可清理记录，另有一台无访问权限、一台无需清理">

*界面使用模拟数据。图中两台打印机恰好都有 7 号作业，点“清理此台”只会处理选中的队列。*

## 什么时候用

1. 打开程序，核对打印机、文档名和提交时间。只打开窗口或点“刷新”不会执行清理。
2. 一台有保留记录时，点“清理 X 条”。多台有记录时，选“清理此台”或“全部清理”。“全部”仅包括本次预览列出的作业。
3. 查看复查结果。读不到的队列会单独提示，排除连接或权限问题后可以刷新。

**打印机仍在出纸时，请先在设备面板上取消。** 已经发送到设备的数据可能继续打印。队列记录移除后，原文件仍在，如需重打请重新打开原文件。

## 程序如何决定是否清理

| Windows 返回的作业状态 | 预览行为 |
| --- | --- |
| `0x3000` 已发送且保留 | 列为候选 |
| `0x2080` 已打印且保留 | 列为候选 |
| `0x2004` 正在删除且保留 | 列为候选 |
| `0x2006` 正在删除且保留，另有错误 | 跳过 |
| `0x0004` 仅正在删除 | 跳过 |

候选还须满足以下条件。作业所有者名称与当前用户匹配，作业编号和提交时间有效，驱动没有另报状态文字。排队、暂停、脱机、打印中、仍带错误或其他未识别标记的作业一律跳过。“无需清理”并不保证队列为空，也不代表设备故障已排除。

- [Queue.cs](Queue.cs) 通过 `winspool.drv` 的 `EnumPrintersW` 和 `EnumJobsW` 查询已安装的打印机与用户已连接的共享队列。对 UNC 共享队列，使用 `OpenPrinter2W` 并指定 `PRINTER_OPTION_NO_CACHE`。
- [Printers.cs](Printers.cs) 并行读取各队列。预览时每台最多等待 5 秒，超时的读取不会转为写操作。
- 每次操作前，重新比对队列名、作业编号、提交时间、来源计算机、所有者和文档名。对仍符合条件的作业，调用 `SetJob` 解除保留，等待约 500 毫秒后复查。原作业仍在且状态允许时才请求删除。若又进入“正在删除且保留”，再尝试一次解除保留。最后重新读取队列核实结果。
- [App.cs](App.cs) 和 [Window.xaml](Window.xaml) 负责 WPF 界面。程序不读取文档正文，不保存历史列表。访问共享队列需要连接相应打印服务器并具备权限。

## 自行构建和测试

在 Windows x64 上，从仓库根目录打开 PowerShell，使用 .NET Framework 自带的 C# 编译器构建。

```powershell
.\Build.ps1 -Test
```

生成的程序在 `bin\PrintQueueCleaner.exe`。不带 `-Test` 时只构建应用。[Checks.cs](Checks.cs) 使用模拟打印队列，涵盖状态筛选、同号作业、预览后新增任务、权限不足、读取超时和按钮操作。测试不对真实打印队列执行任何操作。

在 Windows 11 x64 本机验证了启动、读取、刷新和关闭。清理流程使用模拟作业验证，尚未逐一验证各种驱动与共享打印服务器。

## Windows 接口资料

有关状态含义及命令语义，参见 Microsoft Learn 的 [JOB_INFO_1](https://learn.microsoft.com/en-us/windows/win32/printdocs/job-info-1)、[SetJob](https://learn.microsoft.com/en-us/windows/win32/printdocs/setjob)、[EnumPrinters](https://learn.microsoft.com/en-us/windows/win32/printdocs/enumprinters) 和 [OpenPrinter](https://learn.microsoft.com/en-us/windows/win32/printdocs/openprinter)。
