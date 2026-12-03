param(
    [Parameter(Mandatory = $true)]
    [ValidateSet('read', 'convert', 'validate', 'review', 'agent')]
    [string]$Operation,
    [string]$InputPath,
    [string]$OutputPath,
    [string]$Task,
    [string[]]$Documents = @(),
    [string]$WorkingDirectory,
    [string]$Provider,
    [string]$Protocol,
    [string]$Endpoint,
    [string]$Model
)
$ErrorActionPreference = 'Stop'
$commandDirectory = Join-Path $PSScriptRoot 'Data\Commands'
[IO.Directory]::CreateDirectory($commandDirectory) | Out-Null
$requestPath = Join-Path $commandDirectory ([Guid]::NewGuid().ToString('N') + '.json')
$resultPath = $requestPath + '.result.json'
$request = @{ Operation = $Operation }
if ($InputPath) { $request.Input = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($InputPath) }
if ($OutputPath) { $request.Output = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputPath) }
if ($Task) { $request.Task = $Task }
if ($WorkingDirectory) { $request.Directory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($WorkingDirectory) }
$request.Documents = @($Documents | ForEach-Object { $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($_) })
if ($Provider) { $request.Provider = $Provider }
if ($Protocol) { $request.Protocol = $Protocol }
if ($Endpoint) { $request.Endpoint = $Endpoint }
if ($Model) { $request.Model = $Model }
try {
    [IO.File]::WriteAllText($requestPath, ($request | ConvertTo-Json -Depth 8), [Text.UTF8Encoding]::new($false))
    $program = Join-Path $PSScriptRoot 'MindWeave.exe'
    $job = Start-Process -FilePath $program -ArgumentList @('--request', ('"' + $requestPath + '"')) -WindowStyle Hidden -Wait -PassThru
    if (-not [IO.File]::Exists($resultPath)) { throw "MindWeave exited with code $($job.ExitCode)." }
    $result = [IO.File]::ReadAllText($resultPath) | ConvertFrom-Json
    if (-not $result.ok) { throw $result.error }
    $result.result | ConvertTo-Json -Depth 100
} finally {
    if ([IO.File]::Exists($requestPath)) { [IO.File]::Delete($requestPath) }
    if ([IO.File]::Exists($resultPath)) { [IO.File]::Delete($resultPath) }
}
