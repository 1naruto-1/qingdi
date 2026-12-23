param([string]$Sdk = $env:ANDROID_SDK_ROOT)
$ErrorActionPreference = "Stop"
if (!$Sdk) { $Sdk = $env:ANDROID_HOME }
if (!$Sdk) { $Sdk = Join-Path $PSScriptRoot "..\apk-reverse-work\tools\android-sdk" }
$Sdk=(Resolve-Path -LiteralPath $Sdk).Path
$tools=Join-Path $Sdk "build-tools\35.0.0"
$jar=Join-Path $Sdk "platforms\android-35\android.jar"
$sign=Join-Path $tools 'lib\apksigner.jar'
$keydir=Join-Path $env:LOCALAPPDATA 'QingDiBuild'
$out=Join-Path $PSScriptRoot "out"
$work=Join-Path $PSScriptRoot "build\android"
if(Test-Path $work){Remove-Item -LiteralPath $work -Recurse -Force}
New-Item -ItemType Directory -Force -Path $work,"$work\obj","$work\dex",$out,$keydir|Out-Null
function Run([string]$cmd, [string[]]$argv) {
    & $cmd @argv
    if ($LASTEXITCODE -ne 0) { throw "$cmd exited $LASTEXITCODE" }
}
$src=@(Get-ChildItem "$PSScriptRoot\phone\src" -Filter *.java -Recurse -File|ForEach-Object FullName)
Run "$tools\aapt2.exe" @("compile","--dir","$PSScriptRoot\phone\res","-o","$work\res.zip")
Run "$tools\aapt2.exe" @("link","-I",$jar,"-o","$work\base.apk","--manifest","$PSScriptRoot\phone\AndroidManifest.xml","--java","$work\gen","-A","$PSScriptRoot\phone\assets","$work\res.zip")
$src+=Join-Path $work "gen\local\qingdi\app\R.java"
Run "javac" (@("--release","11","-encoding","UTF-8","-classpath",$jar,"-d","$work\obj")+$src)
Run "jar" @("cf","$work\code.jar","-C","$work\obj",".")
Run "java" @("-cp","$tools\lib\d8.jar","com.android.tools.r8.D8","--release","--min-api","31","--lib",$jar,"--output","$work\dex","$work\code.jar")
Run "jar" @("uf","$work\base.apk","-C","$work\dex","classes.dex")
Run "$tools\zipalign.exe" @("-f","4","$work\base.apk","$work\aligned.apk")
$key=Join-Path $keydir 'qingdi.p12'
$secret=Join-Path $keydir 'sign.dpapi'
Add-Type -AssemblyName System.Security
if(!(Test-Path $secret)){
    if(Test-Path $key){throw "Signing credential missing; refusing to replace existing key."}
    $buf=New-Object byte[] 32
    [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($buf)
    [IO.File]::WriteAllBytes($secret,[Security.Cryptography.ProtectedData]::Protect($buf,$null,'CurrentUser'))
}
try{
    $env:QINGDI_SIGN=[Convert]::ToBase64String([Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($secret),$null,'CurrentUser'))
    if(!(Test-Path $key)){
        Run "keytool" @("-genkeypair","-storetype","PKCS12","-keystore",$key,"-alias","qingdi","-keyalg","RSA","-keysize","3072","-validity","10000","-dname","CN=QingDi Local Android","-storepass:env","QINGDI_SIGN")
    }
    $apk=Join-Path $out "QingDi.apk"
    Run "java" @("-jar",$sign,"sign","--ks",$key,"--ks-pass","env:QINGDI_SIGN","--v4-signing-enabled","false","--out",$apk,"$work\aligned.apk")
    Run "java" @("-jar",$sign,"verify","--verbose","$apk")
} finally {Remove-Item Env:QINGDI_SIGN -ErrorAction SilentlyContinue}
