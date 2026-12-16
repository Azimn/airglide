$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    dotnet restore Airglide.csproj --source https://api.nuget.org/v3/index.json
    if ($LASTEXITCODE -ne 0) { throw 'Restore failed' }
    dotnet publish Airglide.csproj -c Release --no-restore -o dist
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed' }
    Copy-Item LICENSE, THIRD-PARTY-NOTICES.txt, README.md, Get-Media.ps1 dist -Force
} finally {
    Pop-Location
}
