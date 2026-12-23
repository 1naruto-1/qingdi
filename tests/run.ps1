$ErrorActionPreference='Stop'
$project=Split-Path -Parent $PSScriptRoot
$path=Join-Path $project ("build\test-"+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $path -Force|Out-Null
Push-Location $path
try{
    $env:QD_TEST_PASS=[guid]::NewGuid().ToString('N')
    $files=@("$project\phone\src\Wire.java","$PSScriptRoot\Peer.java","$PSScriptRoot\PeerDial.java")
    javac --release 11 -encoding UTF-8 -d . $files
    if($LASTEXITCODE){throw 'Java failed'}
    keytool -genkeypair -alias test -dname CN=localhost -keystore mock.p12 -keyalg RSA -validity 1 -storepass:env QD_TEST_PASS
    if($LASTEXITCODE){throw 'Test certificate unavailable'}
    dotnet build "$PSScriptRoot\Check.csproj" --source . -p:NuGetAudit=false -v quiet
    if($LASTEXITCODE){throw 'Test build failed'}
    $info=[Diagnostics.ProcessStartInfo]::new("java","-cp . local.qingdi.app.Peer")
    $info.WorkingDirectory=$path
    $info.UseShellExecute=$false
    $p=[Diagnostics.Process]::Start($info)
    for($i=0;$i -lt 60 -and !(Test-Path port);$i++){Start-Sleep -Milliseconds 100}
    dotnet "$PSScriptRoot\bin\Debug\net10.0-windows\Check.dll"
    if($LASTEXITCODE){throw "Client test exited $LASTEXITCODE"}
    if(!$p.WaitForExit(5000)){throw "Peer timeout"}
    if($p.ExitCode -ne 0){throw "Peer exited $($p.ExitCode)"}
    if(!(Test-Path done)){throw "Peer did not finish"}
    if(!(Test-Path done-dial)){throw "PeerDial did not complete"}
    Remove-Item -Force -ErrorAction SilentlyContinue done-dial
    "PASS Java TLS peer confirmed complete"
}finally{
    if($p -and !$p.HasExited){$p.Kill();$p.WaitForExit()}
    Remove-Item Env:QD_TEST_PASS -ErrorAction SilentlyContinue
    Pop-Location
    Start-Sleep -Milliseconds 300;Remove-Item -Recurse -Force -LiteralPath $path -ErrorAction SilentlyContinue
}
