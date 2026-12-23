$ErrorActionPreference='Stop'
$project=Split-Path -Parent $PSScriptRoot
$path=Join-Path $project ("build\test-"+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $path -Force|Out-Null
Push-Location $path
try{
    $env:QD_TEST_PASS=[guid]::NewGuid().ToString('N')
    $src="$project\phone\src"
    javac --release 11 -encoding UTF-8 -d . "$src\Wire.java" "$src\Tls.java" "$src\Session.java" "$PSScriptRoot\Peer.java"
    if($LASTEXITCODE){throw 'Java failed'}
    keytool -genkeypair -alias test -dname CN=localhost -keystore mock.p12 -keyalg RSA -validity 1 -storepass:env QD_TEST_PASS
    if($LASTEXITCODE){throw 'Test certificate unavailable'}
    dotnet build "$PSScriptRoot\Check.csproj" --source . -p:NuGetAudit=false -v quiet
    if($LASTEXITCODE){throw 'Test build failed'}
    $info=[Diagnostics.ProcessStartInfo]::new("java","-cp . local.qingdi.app.Peer")
    $info.WorkingDirectory=$path
    $info.UseShellExecute=$false
    $p=[Diagnostics.Process]::Start($info)
    for($i=0;$i -lt 100 -and !(Test-Path port);$i++){Start-Sleep -Milliseconds 100}
    dotnet "$PSScriptRoot\bin\Debug\net10.0-windows\Check.dll"
    if($LASTEXITCODE){throw "Check exited $LASTEXITCODE"}
}finally{
    if($p -and !$p.HasExited){$p.Kill();$p.WaitForExit()}
    Remove-Item Env:QD_TEST_PASS -ErrorAction SilentlyContinue
    Pop-Location
    Start-Sleep -Milliseconds 300;Remove-Item -Recurse -Force -LiteralPath $path -ErrorAction SilentlyContinue
}
