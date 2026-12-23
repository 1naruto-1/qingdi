dotnet publish "$PSScriptRoot/desktop/QingDi.csproj" -r win-x64 --self-contained false -c Release -p:PublishSingleFile=true -p:EnableSingleFileAnalyzer=false -p:PublishReadyToRun=false -p:NuGetAudit=false --source "$PSScriptRoot/build/packages" -o "$PSScriptRoot/out/Windows" -v quiet
exit $LASTEXITCODE
