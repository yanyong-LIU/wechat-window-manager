# 编译脚本：用 .NET Framework 自带的 csc 编译成单文件 exe
# 用法：在项目根目录执行 .\build.ps1

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$csc = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"

if (-not (Test-Path $csc)) {
    throw "找不到 csc.exe，请确认已安装 .NET Framework 4.x"
}

# 覆盖前先关掉正在运行的实例，否则文件被占用
Get-Process "微信窗口管家" -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 500

& $csc /nologo /platform:x64 /target:winexe `
    /win32icon:"$root\src\app.ico" `
    /win32manifest:"$root\src\app.manifest" `
    /out:"$root\微信窗口管家.exe" `
    /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll `
    "$root\src\App.cs"

if ($LASTEXITCODE -eq 0) {
    $size = [math]::Round((Get-Item "$root\微信窗口管家.exe").Length / 1KB)
    Write-Host "编译成功：$root\微信窗口管家.exe（${size} KB）"
} else {
    throw "编译失败，退出码 $LASTEXITCODE"
}
