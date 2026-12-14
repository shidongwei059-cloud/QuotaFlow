param([switch]$Test, [string]$OutputDirectory = 'Windows')
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$outDir = Join-Path $PSScriptRoot "..\dist\$OutputDirectory"
New-Item -ItemType Directory -Path $outDir -Force | Out-Null
$refs = @('System.dll','System.Core.dll','System.Drawing.dll','System.Windows.Forms.dll',
    'System.Web.Extensions.dll','System.Xml.dll','System.Xaml.dll','WPF\PresentationCore.dll',
    'WPF\PresentationFramework.dll','WPF\WindowsBase.dll') |
    ForEach-Object { '/reference:' + (Join-Path $framework $_) }
$marks = Get-ChildItem -Path (Join-Path $PSScriptRoot '..\Resources\Marks\*.svg') | ForEach-Object {
    '/resource:' + $_.FullName + ',' + $_.Name
}
$sources = (Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs' -File).FullName
function Build-QuotaFlow([string]$Name, [string]$Target, [string[]]$Files) {
    $path = Join-Path $outDir "$Name.exe"
    & $compiler /nologo /utf8output /codepage:65001 /optimize+ /warnaserror+ /platform:x64 "/target:$Target" "/out:$path" @refs @marks @Files
    if ($LASTEXITCODE -ne 0) { throw 'Compilation failed' }
    Write-Host $path
}
$iconPath = Join-Path ([IO.Path]::GetTempPath()) ("QuotaFlow-" + [guid]::NewGuid() + ".ico")
try {
    & (Join-Path $PSScriptRoot 'icon.ps1') -Path $iconPath
    Build-QuotaFlow 'QuotaFlow' 'winexe' ($sources + @("/win32icon:$iconPath"))
} finally {
    if (Test-Path -LiteralPath $iconPath) { Remove-Item -LiteralPath $iconPath }
}
if ($Test) {
    $tests = Join-Path $PSScriptRoot 'Tests\Checks.cs'
    Build-QuotaFlow 'Checks' 'exe' ($sources + @($tests, '/main:QuotaFlow.Checks'))
    & (Join-Path $outDir 'Checks.exe')
    if ($LASTEXITCODE -ne 0) { throw 'Checks failed' }
}
