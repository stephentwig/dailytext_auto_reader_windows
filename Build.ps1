param([string]$OutputDirectory = (Join-Path $PSScriptRoot 'build'))
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (-not (Test-Path (Join-Path $framework 'csc.exe'))) {
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319'
}
$speech = Get-ChildItem (Join-Path $env:WINDIR 'Microsoft.NET\assembly\GAC_MSIL\System.Speech') -Filter System.Speech.dll -Recurse |
    Select-Object -First 1 -ExpandProperty FullName
$output = $OutputDirectory
New-Item -ItemType Directory -Force $output | Out-Null
$files = Get-ChildItem (Join-Path $PSScriptRoot 'Source') -Filter *.cs | Select-Object -ExpandProperty FullName
$references = @('System.Windows.Forms', 'System.Drawing', 'System.Net.Http', 'System.Web.Extensions', 'Microsoft.CSharp', 'System.Xaml') |
    ForEach-Object { "/reference:$_.dll" }
$references += @('PresentationCore', 'PresentationFramework', 'WindowsBase') |
    ForEach-Object { "/reference:$framework\WPF\$_.dll" }
$resources = Get-ChildItem (Join-Path $PSScriptRoot 'Source') -Filter *.xaml |
    ForEach-Object { "/resource:$($_.FullName),$($_.Name)" }
$icon = Join-Path $PSScriptRoot 'Assets\DailyReader.ico'
$resources += "/resource:$icon,DailyReader.ico"
$resources += "/resource:$PSScriptRoot\Assets\Sunrise.png,Sunrise.png"
$candidate = Join-Path $output 'Daily Reader.new.exe'
& (Join-Path $framework 'csc.exe') /nologo /warnaserror /optimize+ /target:winexe /utf8output /codepage:65001 "/out:$candidate" "/win32icon:$icon" "/reference:$speech" $references $resources $files
if ($LASTEXITCODE -ne 0) { throw "Compilation failed ($LASTEXITCODE)." }
$release = Join-Path $output 'Daily Reader.exe'
Move-Item -LiteralPath $candidate -Destination $release -Force
Write-Output $release
