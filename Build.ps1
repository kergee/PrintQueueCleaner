# 在 Windows PowerShell 或 PowerShell 7 下构建单文件程序，默认仅输出到 bin。
param([string]$OutDir = (Join-Path $PSScriptRoot 'bin'), [switch]$Test)
$ErrorActionPreference = 'Stop'
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
[void][IO.Directory]::CreateDirectory($OutDir)
$OutDir = (Resolve-Path -LiteralPath $OutDir).Path
$options = @('/nologo','/codepage:65001','/optimize+','/platform:x64','/warnaserror+',
    "/r:$fx\WPF\PresentationCore.dll", "/r:$fx\WPF\PresentationFramework.dll",
    "/r:$fx\WPF\WindowsBase.dll", "/r:$fx\System.Xaml.dll",
    "/resource:$PSScriptRoot\Window.xaml,Window.xaml", "$PSScriptRoot\Queue.cs", "$PSScriptRoot\Printers.cs", "$PSScriptRoot\App.cs")
& "$fx\csc.exe" /target:winexe "/out:$OutDir\PrintQueueCleaner.exe" @options
if ($LASTEXITCODE -ne 0) { throw '程序编译失败' }
if ($Test) {
    & "$fx\csc.exe" /target:exe /main:Checks "/out:$OutDir\Checks.exe" @options "$PSScriptRoot\Checks.cs" "$PSScriptRoot\ForceChecks.cs"
    if ($LASTEXITCODE -ne 0) { throw '测试编译失败' }
    & "$OutDir\Checks.exe" $OutDir
    if ($LASTEXITCODE -ne 0) { throw '测试未通过' }
}
