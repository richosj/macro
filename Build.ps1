$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $compiler)) {
    throw 'The Windows x64 .NET Framework C# compiler is unavailable.'
}
$sources = @('Program.cs', 'Desktop.cs', 'Preview.cs', 'Matcher.cs', 'AdbDevice.cs', 'LdManager.cs', 'Automation.cs', 'Recording.cs', 'RuleEditor.cs', 'Ocr.cs', 'Combat.cs', 'CombatEditor.cs', 'HuntFlow.cs', 'HuntSimulation.cs', 'DailyWork.cs', 'LdSignals.cs', 'LdSignalCycle.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
$output = Join-Path $PSScriptRoot 'ScreenRule.exe'
$manifest = Join-Path $PSScriptRoot 'ScreenRule.manifest'
& $compiler /nologo /target:winexe /platform:x64 /optimize+ /codepage:65001 "/out:$output" "/win32manifest:$manifest" "/win32icon:$PSScriptRoot\ScreenRule.ico" /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Web.Extensions.dll $sources
if ($LASTEXITCODE -ne 0) { throw "Build failed with exit code $LASTEXITCODE." }
