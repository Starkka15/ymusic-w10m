<#
  Builds YMusic for Windows 10 Mobile (ARM) and packs it as YMusic_ARM.appx next to the solution:

    1. YMusicV4's engine bundles (engine.js, player.js), copied from a YMusicV4 checkout that has
       built them (in it: gradlew :engine-js:closureJs :engine-js:closurePlayerJs);
    2. ymqjs.dll, YMusicV4's QuickJS with its pipe transport, with clang-cl (tools\build-native.sh);
    3. the app with MSBuild and .NET Native, which also packs it;
    4. the signature, with a self-signed certificate (CN=Starkka15, the package's Publisher)
       that is made on first use and kept out of the repository.

    .\tools\build.ps1                         # everything
    .\tools\build.ps1 -SkipNative             # reuse the DLL from the last build
    .\tools\build.ps1 -Upstream D:\YMusicV4   # another checkout
#>
param(
    [string]$Upstream = $(if ($env:YMUSIC_V4_DIR) { $env:YMUSIC_V4_DIR } else { 'H:\YMusicV4-src' }),
    [switch]$SkipNative,
    [string]$Bash = $(if ($env:YMW_BASH) { $env:YMW_BASH } elseif (Test-Path 'G:\Git\bin\bash.exe') { 'G:\Git\bin\bash.exe' } else { 'C:\Program Files\Git\bin\bash.exe' })
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$kits = "${env:ProgramFiles(x86)}\Windows Kits\10"
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vs = & $vswhere -latest -products * -property installationPath
if (-not $vs) { throw 'Visual Studio was not found.' }

$dist = "$Upstream\engine-js\build\dist"
foreach ($bundle in 'engine.js', 'player.js') {
    if (-not (Test-Path "$dist\$bundle")) { throw "$dist\$bundle is missing: build the bundles in the YMusicV4 checkout first." }
}
New-Item "$root\build\engine" -ItemType Directory -Force | Out-Null
Copy-Item "$dist\engine.js", "$dist\player.js" "$root\build\engine" -Force

if (-not $SkipNative) {
    $env:YMUSIC_V4_DIR = $Upstream -replace '\\', '/'
    # The script reports progress on stderr, which must not stop this one.
    $ErrorActionPreference = 'Continue'
    & $Bash "$root\tools\build-native.sh" arm 2>&1 | ForEach-Object { "$_" }
    $nativeExit = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    if ($nativeExit -ne 0) { throw 'The native build failed.' }
}
if (-not (Test-Path "$root\build\native\arm\ymqjs.dll")) { throw 'build\native\arm\ymqjs.dll is missing.' }
if (-not (Test-Path "$root\src\YMusic.W10M\Assets\StoreLogo.png")) { & "$PSScriptRoot\make-assets.ps1" }

# The phone refuses a changed package under an unchanged version: every build gets the next revision.
$manifestPath = "$root\src\YMusic.W10M\Package.appxmanifest"
$manifestText = [IO.File]::ReadAllText($manifestPath)
$versionMatch = [regex]::Match($manifestText, '(<Identity[^>]*Version="\d+\.\d+\.\d+\.)(\d+)"')
if (-not $versionMatch.Success) { throw 'Package.appxmanifest has no four-part Identity version.' }
$revision = [int]$versionMatch.Groups[2].Value + 1
$manifestText = $manifestText.Remove($versionMatch.Index, $versionMatch.Length).Insert($versionMatch.Index, $versionMatch.Groups[1].Value + $revision + '"')
[IO.File]::WriteAllText($manifestPath, $manifestText, (New-Object Text.UTF8Encoding $false))

$msbuild = "$vs\MSBuild\Current\Bin\MSBuild.exe"
& $msbuild "$root\YMusic.W10M.sln" /restore /nologo /v:minimal /nr:false /p:Configuration=Release /p:Platform=ARM `
    /p:AppxBundle=Never /p:AppxPackageSigningEnabled=false
if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }

# MSBuild's package is unsigned; sign a copy next to the solution, with the framework
# packages the phone needs beside it (Dependencies\arm is where the deploy script looks).
$built = Get-ChildItem "$root\src\YMusic.W10M\AppPackages" -Recurse -Filter 'YMusic.W10M_*_ARM.appx' |
    Sort-Object LastWriteTime | Select-Object -Last 1
if (-not $built) { throw 'MSBuild produced no package.' }

$tools = Get-ChildItem "$kits\bin" -Directory | Where-Object { Test-Path "$($_.FullName)\x64\signtool.exe" } |
    Sort-Object Name | Select-Object -Last 1
$signtool = "$($tools.FullName)\x64\signtool.exe"

$pfx = "$root\src\YMusic.W10M\YMusic_TemporaryKey.pfx"
$pfxPassword = if ($env:YMUSIC_PFX_PASSWORD) { $env:YMUSIC_PFX_PASSWORD } else { 'DevOnly' }
if (-not (Test-Path $pfx)) {
    Write-Host 'Creating a self-signed certificate (CN=Starkka15)...'
    $cert = New-SelfSignedCertificate -Type Custom -Subject 'CN=Starkka15' -KeyUsage DigitalSignature `
        -FriendlyName 'YMusic W10M Dev' -CertStoreLocation 'Cert:\CurrentUser\My' `
        -NotAfter (Get-Date).AddYears(10) `
        -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
    Export-PfxCertificate -Cert $cert -FilePath $pfx `
        -Password (ConvertTo-SecureString -String $pfxPassword -Force -AsPlainText) | Out-Null
}

$appx = "$root\YMusic_ARM.appx"
Copy-Item $built.FullName $appx -Force
$dependencies = "$root\Dependencies\arm"
New-Item $dependencies -ItemType Directory -Force | Out-Null
Copy-Item "$($built.DirectoryName)\Dependencies\ARM\*.appx" $dependencies -Force

& $signtool sign /fd SHA256 /f $pfx /p $pfxPassword $appx | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'SignTool failed.' }
Write-Host "Package: $appx"
