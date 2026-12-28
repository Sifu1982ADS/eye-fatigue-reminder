# 重新编译 EyeFatigueReminder.exe（使用 Windows 自带 .NET Framework 编译器，无需安装 SDK）
$ErrorActionPreference = 'Stop'
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path $csc)) { $csc = 'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe' }
if (!(Test-Path $csc)) { throw '未找到 csc.exe（.NET Framework 4.x）' }

$src = Join-Path $dir 'EyeFatigueReminder.cs'
$exe = Join-Path $dir 'EyeFatigueReminder.exe'
$ico = Join-Path $dir 'EyeFatigueReminder.ico'
$docs = Join-Path $dir 'docs'
if (!(Test-Path $docs)) { New-Item -ItemType Directory -Path $docs | Out-Null }
$preview = Join-Path $docs 'preview.png'

# 1) 先不带图标编译（用于生成图标与预览图）
& $csc /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 /out:$exe /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll $src
if ($LASTEXITCODE -ne 0) { throw '编译失败（第一遍）' }

# 2) 用程序自身渲染图标和预览图（winexe 需等待退出）
$p = Start-Process -FilePath $exe -ArgumentList '--icon', "`"$ico`"" -PassThru -Wait
$p = Start-Process -FilePath $exe -ArgumentList '--preview', "`"$preview`"" -PassThru -Wait

# 3) 带图标正式编译
& $csc /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 /win32icon:$ico /out:$exe /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll $src
if ($LASTEXITCODE -ne 0) { throw '编译失败（第二遍）' }

Write-Output "编译完成：$exe"