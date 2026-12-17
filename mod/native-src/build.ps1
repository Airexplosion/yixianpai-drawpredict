param([string]$YxSdkDir, [string]$YxRefs, [string]$PatchExe)
$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Platform -ne 'Win32NT') { throw 'Build on Windows x64.' }
$mod = Split-Path -Parent $PSScriptRoot
$root = Split-Path -Parent $mod
$installer = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $installer -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vs) { throw 'Install the Visual Studio x64 C++ build tools first.' }
$vc = Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat'
$cache = $env:NUGET_PACKAGES
if (!$cache) { $cache = Join-Path $HOME '.nuget\packages' }
$wv = Join-Path $cache 'microsoft.web.webview2\1.0.2903.40\build\native'
$tmp = New-Item -ItemType Directory -Path (Join-Path $env:TEMP ([guid]::NewGuid()))
$oldOS = $env:OS
try {
    if (!$env:OS) { $env:OS = 'Windows_NT' }
    if (!(Test-Path -LiteralPath "$wv\x64\WebView2LoaderStatic.lib")) {
        $project = '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net9.0</TargetFramework></PropertyGroup>' +
            '<ItemGroup><PackageReference Include="Microsoft.Web.WebView2" Version="1.0.2903.40" /></ItemGroup></Project>'
        Set-Content -LiteralPath "$tmp\restore.csproj" -Value $project -Encoding UTF8
        & dotnet restore "$tmp\restore.csproj" --packages $cache
        if ($LASTEXITCODE) { throw 'WebView2 restore failed.' }
    }
    $common = 'cl /nologo /W4 /WX /utf-8 /O1 /MT /LD '
    $launcher = $common + '"' + $PSScriptRoot + '\overlay.c" /link shell32.lib ole32.lib uuid.lib /OUT:YxDrawOverlay.dll'
    $browser = $common + '/std:c++17 /EHsc /I"' + $wv + '\include" "' + $PSScriptRoot +
        '\webview.cpp" /link "' + $wv + '\x64\WebView2LoaderStatic.lib" user32.lib ole32.lib shlwapi.lib version.lib advapi32.lib /OUT:YxWebView.dll'
    Push-Location -LiteralPath $tmp.FullName
    try {
        & cmd.exe /d /c ('call "' + $vc + '" >nul && ' + $launcher + ' && ' + $browser)
        if ($LASTEXITCODE) { throw "MSVC exit $LASTEXITCODE" }
    } finally { Pop-Location }
    & dotnet publish "$PSScriptRoot\OverlayHost\OverlayHost.csproj" -c Release -r win-x64 -o "$tmp\publish"
    if ($LASTEXITCODE) { throw 'NativeAOT publish failed.' }
    foreach ($dir in 'native','assets','data') {
        New-Item -Path "$mod\$dir" -ItemType Directory -Force | Out-Null
    }
    Copy-Item -LiteralPath "$tmp\YxDrawOverlay.dll","$tmp\YxWebView.dll","$tmp\publish\YxDrawOverlayHost.exe" -Destination "$mod\native" -Force
    Copy-Item -LiteralPath "$root\web\overlay.html" -Destination "$mod\assets\overlay.html" -Force
    Copy-Item -LiteralPath "$root\data\card_pool.json" -Destination "$mod\data\card_pool.json" -Force
    Copy-Item -LiteralPath "$root\data\card_id_map.json" -Destination "$mod\data\card_id_map.json" -Force
    Get-ChildItem -LiteralPath "$mod\native" | Select-Object Name,Length
    if ($PatchExe -or $YxSdkDir -or $YxRefs) {
        $options = @()
        if ($YxSdkDir) { $options += "-p:YxSdkDir=$YxSdkDir" }
        if ($YxRefs) { $options += "-p:YxRefs=$YxRefs" }
        & dotnet build "$mod\DrawPredict.csproj" -t:Rebuild -c Release @options
        if ($LASTEXITCODE) { throw 'Plugin build failed.' }
        if ($PatchExe) {
            & $PatchExe check "$mod\plugins\DrawPredict.dll" --manifest "$mod\manifest.json"
            if ($LASTEXITCODE) { throw 'Plugin check failed.' }
            # pack recursively includes native, data and assets. Never ship a local profile.
            $allow = @('plugins\DrawPredict.dll','native\YxDrawOverlay.dll','native\YxWebView.dll',
                       'native\YxDrawOverlayHost.exe','assets\overlay.html','data\card_pool.json','data\card_id_map.json')
            foreach ($tree in 'plugins','native','data','assets') {
                foreach ($file in Get-ChildItem -LiteralPath "$mod\$tree" -Recurse -File -Force) {
                    if ($tree -eq 'plugins' -and $file.Extension -ne '.dll') { continue }
                    $relative = $file.FullName.Substring($mod.Length+1)
                    if ($relative -notin $allow) { throw "Unexpected package file: $relative" }
                }
            }
            & $PatchExe pack $mod
            if ($LASTEXITCODE) { throw 'Pack failed.' }
        }
    }
} finally {
    $env:OS = $oldOS
    if ($tmp.Parent.FullName -eq (Get-Item $env:TEMP).FullName) {
        Remove-Item -LiteralPath $tmp.FullName -Recurse -Force
    }
}
