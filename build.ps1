# Builds PixelPlayer.exe with the C# compiler that ships with Windows (.NET Framework 4.8) - nothing to install.
$ErrorActionPreference = "Stop"
$root = $PSScriptRoot
$csc = Join-Path $env:WINDIR "Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$out = Join-Path $root "PixelPlayer.exe"
$ico = Join-Path $root "assets\icon.ico"
$src = Get-ChildItem (Join-Path $root "src") -Filter *.cs | ForEach-Object { $_.FullName }
$common = @("/nologo", "/target:winexe", "/optimize+", "/platform:anycpu", "/nowarn:649",
    "/r:System.dll", "/r:System.Core.dll", "/r:System.Drawing.dll", "/r:System.Windows.Forms.dll", "/r:System.Web.Extensions.dll",
    "/resource:$root\assets\hand_left.png,hand_left.png", "/resource:$root\assets\hand_right.png,hand_right.png")

if (-not (Test-Path $ico)) {
    & $csc @common "/out:$out" $src
    if ($LASTEXITCODE -ne 0) { exit 1 }
    & $out --write-icon $ico
}
& $csc @common "/win32icon:$ico" "/out:$out" $src
if ($LASTEXITCODE -ne 0) { exit 1 }
"{0}  {1:N0} KB" -f $out, ((Get-Item $out).Length / 1KB)
