[CmdletBinding()]
param(
    [switch]$SkipTests,
    [switch]$NoZip
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$dist = Join-Path $root 'dist'
$publishDir = Join-Path $dist '.publish'
$packageDir = Join-Path $dist 'Ryadom'
$project = Join-Path $root 'src\Ryadom.App\Ryadom.App.csproj'
$castProject = Join-Path $root 'src\Ryadom.Cast\Ryadom.Cast.csproj'
$smbProject = Join-Path $root 'src\Ryadom.Smb\Ryadom.Smb.csproj'
$tests = Join-Path $root 'tests\Ryadom.IntegrationTests\Ryadom.IntegrationTests.csproj'
$packaging = Join-Path $root 'packaging'

Push-Location $root
try {
    if (-not $SkipTests) {
        Write-Host '== Integration tests ==' -ForegroundColor Cyan
        & dotnet run --project $tests -c Release --nologo
        if ($LASTEXITCODE -ne 0) {
            throw 'Integration tests failed.'
        }
    }

    Write-Host '== Publishing Ryadom.exe (win-x64, self-contained, single file) ==' -ForegroundColor Cyan
    if (Test-Path -LiteralPath $publishDir) { Remove-Item -LiteralPath $publishDir -Recurse -Force }
    if (Test-Path -LiteralPath $packageDir) { Remove-Item -LiteralPath $packageDir -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $publishDir, $packageDir | Out-Null

    & dotnet publish $project -c Release -r win-x64 --self-contained true --nologo -v minimal `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -p:DebugType=None `
        -p:DebugSymbols=false `
        -o $publishDir
    if ($LASTEXITCODE -ne 0) {
        throw 'dotnet publish failed.'
    }

    Write-Host '== Building cast module ==' -ForegroundColor Cyan
    & dotnet build $castProject -c Release --nologo -v minimal
    if ($LASTEXITCODE -ne 0) {
        throw 'Cast module build failed.'
    }

    $castDll = Join-Path $root 'src\Ryadom.Cast\bin\Release\net8.0-windows\Ryadom.Cast.dll'
    if (-not (Test-Path -LiteralPath $castDll)) {
        throw 'Cast module output did not contain Ryadom.Cast.dll.'
    }

    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $castZip = Join-Path $dist 'Ryadom-Cast.zip'
    if (Test-Path -LiteralPath $castZip) { Remove-Item -LiteralPath $castZip -Force }
    $castArchive = [IO.Compression.ZipFile]::Open($castZip, [IO.Compression.ZipArchiveMode]::Create)
    try {
        $castDirectory = Split-Path -Parent $castDll
        $castFiles = Get-ChildItem -LiteralPath $castDirectory -Filter '*.dll' |
            Where-Object { $_.Name -ne 'Ryadom.Core.dll' }
        foreach ($castFile in $castFiles) {
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $castArchive,
                $castFile.FullName,
                $castFile.Name,
                [IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
    }
    finally {
        $castArchive.Dispose()
    }

    Write-Host '== Building SMB module ==' -ForegroundColor Cyan
    & dotnet build $smbProject -c Release --nologo -v minimal
    if ($LASTEXITCODE -ne 0) {
        throw 'SMB module build failed.'
    }

    $smbDll = Join-Path $root 'src\Ryadom.Smb\bin\Release\net8.0-windows\Ryadom.Smb.dll'
    if (-not (Test-Path -LiteralPath $smbDll)) {
        throw 'SMB module output did not contain Ryadom.Smb.dll.'
    }

    $smbZip = Join-Path $dist 'Ryadom-Smb.zip'
    if (Test-Path -LiteralPath $smbZip) { Remove-Item -LiteralPath $smbZip -Force }
    $smbArchive = [IO.Compression.ZipFile]::Open($smbZip, [IO.Compression.ZipArchiveMode]::Create)
    try {
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
            $smbArchive,
            $smbDll,
            'Ryadom.Smb.dll',
            [IO.Compression.CompressionLevel]::Optimal) | Out-Null
    }
    finally {
        $smbArchive.Dispose()
    }

    $publishedExe = Join-Path $publishDir 'Ryadom.exe'
    if (-not (Test-Path -LiteralPath $publishedExe)) {
        throw 'Publish output did not contain Ryadom.exe.'
    }

    Copy-Item -LiteralPath $publishedExe -Destination (Join-Path $dist 'Ryadom.exe') -Force
    Copy-Item -LiteralPath $publishedExe -Destination (Join-Path $packageDir 'Ryadom.exe') -Force
    Copy-Item -LiteralPath (Join-Path $packaging 'Allow-Firewall.cmd') -Destination $packageDir -Force
    Copy-Item -LiteralPath (Join-Path $packaging 'Allow-Firewall.ps1') -Destination $packageDir -Force

    # Give both quick-start guides a UTF-8 BOM so they open correctly in older Notepad.
    $readmeText = [IO.File]::ReadAllText((Join-Path $packaging 'README.txt'), [Text.Encoding]::UTF8)
    [IO.File]::WriteAllText((Join-Path $packageDir 'README.txt'), $readmeText, (New-Object Text.UTF8Encoding($true)))
    $readmeEnText = [IO.File]::ReadAllText((Join-Path $packaging 'README.en.txt'), [Text.Encoding]::UTF8)
    [IO.File]::WriteAllText((Join-Path $packageDir 'README.en.txt'), $readmeEnText, (New-Object Text.UTF8Encoding($true)))

    if (-not $NoZip) {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = Join-Path $dist 'Ryadom-1.7-win-x64.zip'
        if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
        [IO.Compression.ZipFile]::CreateFromDirectory(
            $packageDir,
            $zip,
            [IO.Compression.CompressionLevel]::Optimal,
            $true)
    }

    $sizeMb = [math]::Round((Get-Item -LiteralPath $publishedExe).Length / 1MB, 1)
    Remove-Item -LiteralPath $publishDir -Recurse -Force
    Write-Host "Ready: dist\Ryadom.exe ($sizeMb MB), dist\Ryadom\, dist\Ryadom-1.7-win-x64.zip, dist\Ryadom-Cast.zip, dist\Ryadom-Smb.zip" -ForegroundColor Green
}
finally {
    Pop-Location
}
