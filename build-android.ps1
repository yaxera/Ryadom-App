param(
    [string]$SdkDirectory = "C:\Android\Sdk",
    [string]$JdkDirectory = "C:\Android\jdk",
    [string]$KeyStore = "",
    [string]$KeyAlias = "ryadom",
    [switch]$SkipSigning
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$project = Join-Path $root "src\Ryadom.Android\Ryadom.Android.csproj"

if (-not (Test-Path -LiteralPath $project)) {
    throw "Android project not found: $project"
}

if (-not (Test-Path -LiteralPath (Join-Path $SdkDirectory "platforms\android-35"))) {
    throw "Android SDK 35 not found at $SdkDirectory. Run: dotnet build $project -t:InstallAndroidDependencies -p:AndroidSdkDirectory=$SdkDirectory -p:JavaSdkDirectory=$JdkDirectory -p:AcceptAndroidSDKLicenses=True"
}

if (-not (Test-Path -LiteralPath (Join-Path $JdkDirectory "bin\java.exe"))) {
    throw "JDK not found at $JdkDirectory"
}

$env:DOTNET_CLI_UI_LANGUAGE = "en"
$env:JAVA_HOME = $JdkDirectory
$env:ANDROID_HOME = $SdkDirectory

$version = ([xml](Get-Content -LiteralPath $project -Raw)).Project.PropertyGroup.ApplicationDisplayVersion |
    Select-Object -First 1
if ([string]::IsNullOrWhiteSpace($version)) {
    $version = "1.5.1"
}

$signing = $false
if (-not $SkipSigning) {
    if ([string]::IsNullOrWhiteSpace($KeyStore)) {
        $KeyStore = Join-Path $env:USERPROFILE ".android\ryadom-release.keystore"
    }

    if (Test-Path -LiteralPath $KeyStore) {
        $password = $env:RYADOM_ANDROID_KEYSTORE_PASSWORD
        if ([string]::IsNullOrWhiteSpace($password)) {
            $passwordFile = Join-Path (Split-Path -Parent $KeyStore) "ryadom-release-password.txt"
            if (Test-Path -LiteralPath $passwordFile) {
                $password = (Get-Content -LiteralPath $passwordFile -Raw).Trim()
            }
        }

        if ([string]::IsNullOrWhiteSpace($password)) {
            throw "Set RYADOM_ANDROID_KEYSTORE_PASSWORD or create $passwordFile for the Android signing key."
        }

        $env:AndroidKeyStore = "true"
        $env:AndroidSigningKeyStore = (Resolve-Path -LiteralPath $KeyStore).Path
        $env:AndroidSigningKeyAlias = $KeyAlias
        $env:AndroidSigningStorePass = $password
        $env:AndroidSigningKeyPass = $password
        $signing = $true
    }
    else {
        Write-Warning "Signing key not found at $KeyStore; building a debug-signed APK instead."
    }
}

$buildArgs = @(
    "build", $project, "-c", "Release", "-t:Rebuild", "--nologo", "-v:minimal",
    "-p:AndroidSdkDirectory=$SdkDirectory",
    "-p:JavaSdkDirectory=$JdkDirectory",
    "-p:AndroidPackageFormat=apk"
)
& dotnet @buildArgs
if ($LASTEXITCODE -ne 0) {
    throw "Android build failed."
}

$apk = Join-Path $root "src\Ryadom.Android\bin\Release\net9.0-android\org.yaxera.ryadom-Signed.apk"
if (-not (Test-Path -LiteralPath $apk)) {
    throw "Signed APK not found: $apk"
}

$dist = Join-Path $root "dist"
New-Item -ItemType Directory -Force -Path $dist | Out-Null
$target = Join-Path $dist "Ryadom-$version-android.apk"
Copy-Item -LiteralPath $apk -Destination $target -Force
$sizeMb = [math]::Round((Get-Item -LiteralPath $target).Length / 1MB, 1)
Write-Host "Ready: $target ($sizeMb MB), signing=$signing" -ForegroundColor Green
