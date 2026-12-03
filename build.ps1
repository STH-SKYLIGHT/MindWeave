param([switch]$Package)
$ErrorActionPreference = 'Stop'
Push-Location $PSScriptRoot
try {
    dotnet restore Application/MindWeave.csproj -r win-x64 -p:SelfContained=true -p:PublishSingleFile=true
    if ($LASTEXITCODE -ne 0) { throw 'Restore failed.' }
    dotnet publish Application/MindWeave.csproj -c Release -r win-x64 --self-contained true --no-restore -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=false -p:IncludeAllContentForSelfExtract=false -p:DebugType=None -p:DebugSymbols=false -p:PublishDir='../Build/'
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }
    New-Item -ItemType Directory -Path 'Build/Licenses' -Force | Out-Null
    Copy-Item -LiteralPath 'Licenses/Microsoft.NET.txt','Licenses/Microsoft.NET-third-party.txt','Licenses/Microsoft.WindowsDesktop.txt' -Destination 'Build/Licenses'
    if ($Package) {
        python Tools/package.py
        if ($LASTEXITCODE -ne 0) { throw 'Packaging failed.' }
    }
} finally { Pop-Location }
