# 在 Windows PowerShell 或 PowerShell 7 下构建单文件程序，默认仅输出到 bin。
param([string]$OutDir = (Join-Path $PSScriptRoot 'bin'), [switch]$Test)
$ErrorActionPreference = 'Stop'
$fx = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = if (Test-Path -LiteralPath $vswhere) {
    & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
}
if (!$vs) { throw '请安装 Visual Studio C++ x64 生成工具、Windows SDK 和 .NET Framework 4.8 SDK。' }
$obj = Join-Path $PSScriptRoot 'obj'
[void][IO.Directory]::CreateDirectory($obj)
[void][IO.Directory]::CreateDirectory($OutDir)
$OutDir = (Resolve-Path -LiteralPath $OutDir).Path
$options = @('/nologo','/codepage:65001','/optimize+','/platform:x64','/warnaserror+',
    "/r:$fx\WPF\PresentationCore.dll", "/r:$fx\WPF\PresentationFramework.dll",
    "/r:$fx\WPF\WindowsBase.dll", "/r:$fx\System.Xaml.dll",
    "/resource:$PSScriptRoot\Window.xaml,Window.xaml", "$PSScriptRoot\Queue.cs", "$PSScriptRoot\Printers.cs", "$PSScriptRoot\App.cs")
$managed = Join-Path $obj 'PrintQueueCleaner.Wpf.exe'
& "$fx\csc.exe" /target:winexe "/out:$managed" @options
if ($LASTEXITCODE -ne 0) { throw '程序编译失败' }
$version = [Diagnostics.FileVersionInfo]::GetVersionInfo($managed).FileVersion
@(
    '#define APP_VERSION ' + $version.Replace('.', ',')
    '#define APP_VERSION_TEXT "' + $version + '"'
) | Set-Content -LiteralPath "$obj\Version.h" -Encoding Ascii

Push-Location -LiteralPath $obj
try {
    $compilerOutput = & "$PSScriptRoot\BuildLauncher.cmd" "$vs\Common7\Tools\VsDevCmd.bat" $Test.IsPresent
    if ($LASTEXITCODE -ne 0) { throw '原生启动程序编译失败' }
    Copy-Item -LiteralPath "$obj\PrintQueueCleaner.exe" -Destination $OutDir -Force
} finally {
    Pop-Location
    $compilerOutput
}

if ($Test) {
    foreach ($scenario in 'missing','old','broken','open','failed') {
        $check = Start-Process -FilePath "$obj\LauncherChecks.exe" -ArgumentList $scenario -WindowStyle Hidden -PassThru
        if (!$check.WaitForExit(8000)) {
            $check.Kill()
            throw "启动对话框测试超时 ($scenario)"
        }
        if ($check.ExitCode -ne 0) { throw "启动对话框测试失败 ($scenario)" }
        "PASS launcher: $scenario"
    }
    & "$fx\csc.exe" /target:exe /main:Checks "/out:$OutDir\Checks.exe" @options "$PSScriptRoot\Checks.cs" "$PSScriptRoot\ForceChecks.cs"
    if ($LASTEXITCODE -ne 0) { throw '测试编译失败' }
    & "$OutDir\Checks.exe" $OutDir
    if ($LASTEXITCODE -ne 0) { throw '测试未通过' }
}
