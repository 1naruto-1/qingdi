param([string]$Sdk = $(if ($env:ANDROID_SDK_ROOT) { $env:ANDROID_SDK_ROOT } else { "$PSScriptRoot\..\apk-reverse-work\tools\android-sdk" }))
dotnet publish "$PSScriptRoot/desktop/QingDi.csproj" -r win-x64 --self-contained false -c Release -p:PublishSingleFile=true -p:EnableSingleFileAnalyzer=false -p:PublishReadyToRun=false -p:NuGetAudit=false --source "$PSScriptRoot/build/packages" -o "$PSScriptRoot/out/Windows" -v quiet
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
if (Test-Path "$Sdk\platform-tools\adb.exe") {
    New-Item -ItemType Directory -Force "$PSScriptRoot\out\Windows\adb" | Out-Null
    Copy-Item "$Sdk\platform-tools\adb.exe","$Sdk\platform-tools\AdbWin*.dll" "$PSScriptRoot\out\Windows\adb"
}
